package com.webapp.mdmagent

import android.app.admin.DeviceAdminReceiver
import android.app.admin.DevicePolicyManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.PersistableBundle
import android.util.Log
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.OutOfQuotaPolicy
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.util.concurrent.TimeUnit

class AdminReceiver : DeviceAdminReceiver() {
    /** Android 9 and older finish QR provisioning here instead of in PolicyComplianceActivity. */
    override fun onProfileProvisioningComplete(context: Context, intent: Intent) {
        @Suppress("DEPRECATION")
        val extras = intent.getParcelableExtra<PersistableBundle>(DevicePolicyManager.EXTRA_PROVISIONING_ADMIN_EXTRAS_BUNDLE)
        Provisioning.saveExtras(context, extras)
        Provisioning.beacon(context, "provisioning_complete")
        Provisioning.onBecameOwner(context)
    }

    override fun onEnabled(context: Context, intent: Intent) {
        Provisioning.beacon(context, "admin_enabled")
        if (Dpm.isDeviceOwner(context)) Provisioning.onBecameOwner(context)
    }
}

object Provisioning {
    fun saveExtras(context: Context, extras: PersistableBundle?) {
        val prefs = Prefs(context)
        extras?.getString("server_url")?.let { prefs.serverUrl = it }
        extras?.getString("enrollment_token")?.let { prefs.enrollmentToken = it }
    }

    /**
     * Called when the device becomes fully managed, during the sensitive setup-wizard window.
     * We must NOT start a foreground service here: on Android 14/15 an FGS start in this window
     * throws and kills the process mid-handoff, which the wizard reports as "Something went wrong".
     * Instead we enroll via a WorkManager job (reaches the server) and let it start the service
     * once setup is done. Everything is wrapped so nothing here can crash provisioning.
     */
    fun onBecameOwner(context: Context) {
        beacon(context, "owner")
        runCatching { PolicyEnforcer.grantSelfPermissions(context) }
            .onFailure { Log.w(MdmApp.TAG, "grantSelfPermissions failed", it) }
        runCatching { EnrollWorker.kick(context) }
            .onFailure { Log.w(MdmApp.TAG, "EnrollWorker kick failed", it) }
        runCatching { CheckInWorker.schedule(context) }
            .onFailure { Log.w(MdmApp.TAG, "CheckInWorker schedule failed", it) }
        beacon(context, "owner_done")
    }

    /**
     * Fire-and-forget breadcrumb to the server so its access log shows how far provisioning got,
     * even if the agent later dies. Never throws, never blocks the caller for more than a moment.
     */
    fun beacon(context: Context, step: String) {
        val base = Prefs(context).serverUrl?.trimEnd('/') ?: return
        val token = Prefs(context).enrollmentToken ?: Prefs(context).deviceToken ?: ""
        // Non-blocking: the DPC app has no network during the setup wizard, so this is best-effort
        // only and must never delay the main thread.
        Thread {
            runCatching {
                val url = URL("$base/api/agent/beacon?step=${URLEncoder.encode(step, "UTF-8")}" +
                    "&token=${URLEncoder.encode(token.take(12), "UTF-8")}")
                (url.openConnection() as HttpURLConnection).run {
                    connectTimeout = 3000; readTimeout = 3000; requestMethod = "GET"
                    responseCode
                    disconnect()
                }
            }
        }.start()
    }
}

/**
 * One-shot enrollment right after provisioning. Runs expedited and OFF the setup-wizard path, so
 * reaching the network can't crash provisioning. It enrolls + first check-in, then starts the
 * foreground service (now safe, because setup has finished).
 */
class EnrollWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        Provisioning.beacon(applicationContext, "enroll_worker")
        runCatching { Agent.checkIn(applicationContext) }
            .onFailure { Log.w(MdmApp.TAG, "Enroll check-in failed", it) }
        runCatching { MdmService.start(applicationContext) }
        return Result.success()
    }

    companion object {
        fun kick(context: Context) {
            val req = OneTimeWorkRequestBuilder<EnrollWorker>()
                // Before Android 12 expedited work must show its own notification, or it crashes the app.
                .apply { if (Build.VERSION.SDK_INT >= 31) setExpedited(OutOfQuotaPolicy.RUN_AS_NON_EXPEDITED_WORK_REQUEST) }
                .build()
            WorkManager.getInstance(context)
                .enqueueUniqueWork("enroll", ExistingWorkPolicy.REPLACE, req)
        }
    }
}

/**
 * Lets a technician finish ADB enrollment without typing on the phone: after `set-device-owner`,
 *   adb shell am broadcast -a com.webapp.mdmagent.CONFIGURE -n com.webapp.mdmagent/.ConfigReceiver \
 *       --es server_url https://mdm.primefixel.com --es enrollment_token <TOKEN>
 * Only acts on a device we own that is not yet enrolled, so it can't re-point an enrolled device.
 */
class ConfigReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (!Dpm.isDeviceOwner(context)) return
        val prefs = Prefs(context)
        if (prefs.isEnrolled) return
        intent.getStringExtra("server_url")?.trim()?.takeIf { it.isNotEmpty() }?.let { prefs.serverUrl = it }
        intent.getStringExtra("enrollment_token")?.trim()?.takeIf { it.isNotEmpty() }?.let { prefs.enrollmentToken = it }
        EnrollWorker.kick(context)
    }
}

/** The device user tapped "Acknowledge" on a message that required it: report the read receipt to the server. */
class AckReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val cmdId = intent.getLongExtra("cmdId", 0)
        val notifId = intent.getIntExtra("notifId", 0)
        if (cmdId <= 0) return
        val pending = goAsync()
        Thread {
            try {
                val prefs = Prefs(context)
                val url = prefs.serverUrl
                val token = prefs.deviceToken
                if (url != null && token != null) {
                    kotlinx.coroutines.runBlocking {
                        ApiClient(url, token).post("/api/agent/ack", org.json.JSONObject().put("id", cmdId))
                    }
                }
                context.getSystemService(android.app.NotificationManager::class.java).cancel(notifId)
            } catch (e: Exception) {
                Log.w(MdmApp.TAG, "Acknowledge failed", e)
            } finally {
                pending.finish()
            }
        }.start()
    }
}

/** An app was installed or removed: check in soon so the server can log it. */
class PackageChangeReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.getBooleanExtra(Intent.EXTRA_REPLACING, false)) return
        if (Dpm.isDeviceOwner(context)) MdmService.syncSoon(context)
    }
}

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (Dpm.isDeviceOwner(context)) MdmService.start(context)
        if (DirectBoot.isUnlocked(context)) {
            runCatching { Push.init(context) }
            runCatching { CheckInWorker.schedule(context) }.onFailure { Log.w(MdmApp.TAG, "CheckInWorker schedule failed", it) }
            // Catch up on what had to wait for the first unlock.
            if (Dpm.isDeviceOwner(context)) MdmService.syncSoon(context)
        }
        if (Dpm.isDeviceOwner(context) && Prefs(context).isEnrolled) Heartbeat.schedule(context)
    }
}

/** Safety net: if the system ever kills the foreground service, this restarts it and checks in. */
class CheckInWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        if (!Dpm.isDeviceOwner(applicationContext)) return Result.success()
        MdmService.start(applicationContext)
        runCatching { Agent.checkIn(applicationContext) }.onFailure { Log.w(MdmApp.TAG, "Worker check-in failed", it) }
        return Result.success()
    }

    companion object {
        fun schedule(context: Context) {
            WorkManager.getInstance(context).enqueueUniquePeriodicWork(
                "checkin", ExistingPeriodicWorkPolicy.KEEP,
                PeriodicWorkRequestBuilder<CheckInWorker>(15, TimeUnit.MINUTES).build()
            )
        }
    }
}
