package com.webapp.mdmagent

import android.content.Context
import android.location.Location
import android.os.SystemClock
import android.util.Log
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray
import org.json.JSONObject

/** The agent's main loop body: enroll once, then check in, apply policy, run commands, report back. */
object Agent {
    private val lock = Mutex()
    @Volatile var pendingLocation: Location? = null

    /** Listeners (the main screen) notified after each check-in. */
    val listeners = mutableSetOf<() -> Unit>()
    private fun notifyListeners() = listeners.toList().forEach { runCatching { it() } }

    suspend fun enroll(context: Context, serverUrl: String, enrollmentToken: String) {
        val prefs = Prefs(context)
        val body = JSONObject()
            .put("enrollmentToken", enrollmentToken)
            .put("device", Telemetry.deviceInfo(context))
        // Grant permissions first so the serial number and IMEI are readable for the enrollment record.
        if (Dpm.isDeviceOwner(context)) PolicyEnforcer.grantSelfPermissions(context)
        val res = ApiClient(serverUrl.trimEnd('/'), null).post("/api/agent/enroll", body.put("device", Telemetry.deviceInfo(context)))
        prefs.serverUrl = serverUrl
        prefs.enrollmentToken = null
        prefs.deviceToken = res.getString("deviceToken")
        prefs.deviceId = res.getString("deviceId")
        prefs.deviceName = res.optString("deviceName")
        prefs.rejected = false
        prefs.appliedPolicyHash = null
        prefs.appsHash = null
        CommandExecutor.ensureResetPasswordToken(context)
        runCatching { if (Dpm.isDeviceOwner(context)) Heartbeat.schedule(context) }
        notifyListeners()
    }

    /** Returns the delay in seconds until the next check-in. */
    suspend fun checkIn(context: Context): Int {
        lock.withLock { return checkInLocked(context) }
    }

    private suspend fun checkInLocked(context: Context): Int {
        val prefs = Prefs(context)
        // Enrollment handed over by provisioning but not finished yet (e.g. no network during setup).
        if (!prefs.isEnrolled) {
            val url = prefs.serverUrl
            val token = prefs.enrollmentToken
            if (url == null || token == null) return 300
            try { enroll(context, url, token) } catch (e: Exception) {
                prefs.lastError = "Enrollment failed: ${e.message}"
                notifyListeners()
                return 30
            }
        }

        val api = ApiClient(prefs.serverUrl!!, prefs.deviceToken)
        try {
            val res = api.post("/api/agent/checkin", buildCheckIn(context, prefs))
            prefs.pendingResults = emptySet()
            prefs.lastCheckIn = System.currentTimeMillis()
            prefs.lastError = null
            prefs.rejected = false
            res.optString("deviceName").takeIf { it.isNotEmpty() }?.let { prefs.deviceName = it }
            res.optString("organizationName").takeIf { it.isNotEmpty() && it != "null" }?.let { prefs.organizationName = it }
            // Android itself keeps the applied policy across a restart, so changes can wait for the first unlock.
            val unlocked = DirectBoot.isUnlocked(context)
            if (unlocked) {
                Push.configure(context, res.optJSONObject("firebase"))
                applyPolicy(context, api, res.getJSONObject("policy"))
                // Feature 12: keep the phone's address book in sync with the shared work contacts.
                if (Dpm.isDeviceOwner(context))
                    runCatching { Contacts.sync(context, res.optJSONArray("workContacts") ?: JSONArray()) }
            }
            runCommands(context, api, res.optJSONArray("commands") ?: JSONArray())
            if (unlocked && Dpm.isDeviceOwner(context))
                OtaUpdater.maybeUpdate(context, api, prefs.serverUrl!!, res.optJSONObject("agentUpdate"))
        } catch (e: ApiException) {
            if (e.code == 401) prefs.rejected = true
            prefs.lastError = e.message
            Log.w(MdmApp.TAG, "Check-in failed", e)
        } catch (e: Exception) {
            prefs.lastError = e.message ?: e.javaClass.simpleName
            Log.w(MdmApp.TAG, "Check-in failed", e)
        }
        notifyListeners()
        MdmService.updateNotification(context)
        return when {
            prefs.rejected -> 900
            prefs.lostMode -> minOf(prefs.checkInIntervalSeconds, 60)
            else -> prefs.checkInIntervalSeconds
        }
    }

    private suspend fun buildCheckIn(context: Context, prefs: Prefs): JSONObject {
        val json = JSONObject()
        json.put("device", Telemetry.deviceInfo(context))
        Telemetry.fill(context, json)
        json.put("kioskPackage", prefs.kioskActive ?: JSONObject.NULL)
        json.put("appliedPolicyVersion", prefs.appliedPolicyVersion)
        json.put("policyError", prefs.policyError ?: JSONObject.NULL)
        json.put("lostMode", prefs.lostMode)
        prefs.fcmToken?.let { json.put("fcmToken", it) }
        val root = SecurityChecks.rootReason(context)
        json.put("isRooted", root != null)
        json.put("rootReason", root ?: JSONObject.NULL)
        // Right after a restart the SIM is still being read, which would look like a changed SIM.
        if (SystemClock.elapsedRealtime() > 3 * 60_000) SecurityChecks.sim(context)?.let { (info, fingerprint) ->
            json.put("simInfo", info)
            json.put("simFingerprint", fingerprint)
        }

        // App inventory: only when it changed, or every 6 hours.
        // Before the first unlock Android hides part of the apps, which would look like they were removed.
        val unlocked = DirectBoot.isUnlocked(context)
        val apps = if (unlocked) Telemetry.installedApps(context) else JSONArray()
        val hash = Telemetry.sha256(apps.toString())
        if (unlocked && (hash != prefs.appsHash || System.currentTimeMillis() - prefs.appsSentAt > 6 * 3600_000)) {
            json.put("installedApps", apps)
            prefs.appsHash = hash
            prefs.appsSentAt = System.currentTimeMillis()
        }

        // Location: on demand (LOCATE), or periodically if the policy tracks it.
        val policy = prefs.policyJson?.let { JSONObject(it) }
        val tracking = policy?.optBoolean("locationTracking", true) ?: true
        val intervalMs = (policy?.optInt("locationIntervalMinutes", 15) ?: 15) * 60_000L
        // Feature 11: outside the policy's working hours, don't report location periodically (staff privacy).
        val withinHours = WorkingHours.active(policy)
        // In lost mode, report location on every check-in regardless of policy or working hours.
        val due = if (prefs.lostMode) true else tracking && withinHours && System.currentTimeMillis() - prefs.lastLocationAt >= intervalMs
        val loc = pendingLocation ?: if (due) {
            prefs.lastLocationAt = System.currentTimeMillis()
            LocationHelper.current(context)
        } else null
        pendingLocation = null
        loc?.let { json.put("location", LocationHelper.toJson(it)) }

        // App usage (foreground time): sent at most every 15 minutes, covering the last 7 days.
        if (unlocked && System.currentTimeMillis() - prefs.usageSentAt > 15 * 60_000) {
            val usage = UsageStats.collect(context, 7)
            if (usage.length() > 0) {
                json.put("appUsage", usage)
                prefs.usageSentAt = System.currentTimeMillis()
            }
        }

        // Mobile/Wi-Fi data totals (Feature 3): sent at most every 30 minutes, covering the last 7 days.
        if (unlocked && System.currentTimeMillis() - prefs.dataUsageSentAt > 30 * 60_000) {
            val data = DataUsage.collect(context, 7)
            if (data.length() > 0) {
                json.put("dataUsage", data)
                prefs.dataUsageSentAt = System.currentTimeMillis()
            }
        }

        if (prefs.pendingResults.isNotEmpty())
            json.put("results", JSONArray(prefs.pendingResults.map { JSONObject(it) }))
        return json
    }

    private suspend fun applyPolicy(context: Context, api: ApiClient, policy: JSONObject) {
        val prefs = Prefs(context)
        if (!Dpm.isDeviceOwner(context)) {
            prefs.policyError = "Agent is not device owner; policies cannot be enforced."
            return
        }
        val settings = policy.getJSONObject("settings")
        val version = policy.optInt("version")
        prefs.checkInIntervalSeconds = settings.optInt("checkInIntervalSeconds", 60).coerceIn(15, 3600)
        val hash = Telemetry.sha256(settings.toString())
        val stale = System.currentTimeMillis() - prefs.policyAppliedAt > 30 * 60_000
        val errors = mutableListOf<String>()
        if (hash != prefs.appliedPolicyHash || stale) {
            prefs.policyJson = settings.toString()
            errors += PolicyEnforcer.apply(context, settings)
            prefs.appliedPolicyHash = hash
            prefs.policyAppliedAt = System.currentTimeMillis()
        } else {
            prefs.policyError?.let { prev -> errors += prev.split("\n").filter { !it.startsWith("Required app") } }
        }
        errors += PolicyEnforcer.installRequiredApps(context, api, policy.optJSONArray("requiredApps") ?: JSONArray())
        prefs.appliedPolicyVersion = version
        prefs.policyError = errors.takeIf { it.isNotEmpty() }?.joinToString("\n")
    }

    private suspend fun runCommands(context: Context, api: ApiClient, commands: JSONArray) {
        if (commands.length() == 0) return
        val prefs = Prefs(context)
        val executor = CommandExecutor(context, api)
        val results = JSONArray()
        val afterActions = mutableListOf<suspend () -> Unit>()
        var needsResync = false
        for (i in 0 until commands.length()) {
            val c = commands.getJSONObject(i)
            val id = c.getLong("id")
            val type = c.getString("type")
            // No result is reported, so the server sends it again; it runs once the phone is unlocked.
            if (type !in DirectBoot.COMMANDS && !DirectBoot.isUnlocked(context)) continue
            if (id.toString() in prefs.executedCommands) {
                results.put(JSONObject().put("id", id).put("status", "Succeeded").put("message", "Already done"))
                continue
            }
            val payload = (c.optJSONObject("payload") ?: JSONObject()).put("_cmdId", id)
            val outcome = if (Dpm.isDeviceOwner(context)) executor.execute(type, payload)
                else CommandOutcome(false, "Agent is not device owner")
            prefs.executedCommands = prefs.executedCommands + id.toString()
            results.put(JSONObject().put("id", id).put("status", if (outcome.ok) "Succeeded" else "Failed").put("message", outcome.message))
            outcome.after?.let { afterActions += it }
            if (type == "LOCATE" || type.endsWith("_APP") || type.startsWith("KIOSK") || type.startsWith("LOST_MODE")) needsResync = true
        }
        if (results.length() == 0) return
        // Store results first, so they survive if sending fails or the device reboots.
        prefs.pendingResults = (0 until results.length()).map { results.getJSONObject(it).toString() }.toSet()
        try {
            api.post("/api/agent/results", results)
            prefs.pendingResults = emptySet()
        } catch (e: Exception) {
            Log.w(MdmApp.TAG, "Could not send results; will retry with the next check-in", e)
        }
        for (action in afterActions) runCatching { action() }.onFailure { Log.e(MdmApp.TAG, "Post-report action failed", it) }
        if (needsResync) MdmService.syncSoon(context)
    }
}
