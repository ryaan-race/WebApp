package com.webapp.mdmagent

import android.Manifest
import android.app.admin.DevicePolicyManager
import android.app.admin.SystemUpdatePolicy
import android.content.Context
import android.content.pm.PackageManager
import android.net.wifi.WifiConfiguration
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Bundle
import android.os.UserManager
import android.util.Log
import org.json.JSONArray
import org.json.JSONObject

/** Turns the policy JSON from the server into Device Policy Manager calls. */
object PolicyEnforcer {

    /** Policy flag -> Android user restriction it controls. */
    private val RESTRICTIONS = mutableMapOf(
        "usbFileTransferDisabled" to UserManager.DISALLOW_USB_FILE_TRANSFER,
        "factoryResetDisabled" to UserManager.DISALLOW_FACTORY_RESET,
        "installUnknownSourcesDisabled" to UserManager.DISALLOW_INSTALL_UNKNOWN_SOURCES,
        "safeBootDisabled" to UserManager.DISALLOW_SAFE_BOOT,
        "debuggingDisabled" to UserManager.DISALLOW_DEBUGGING_FEATURES,
        "addUserDisabled" to UserManager.DISALLOW_ADD_USER,
        "configWifiDisabled" to UserManager.DISALLOW_CONFIG_WIFI,
        "bluetoothDisabled" to UserManager.DISALLOW_BLUETOOTH,
        "mountPhysicalMediaDisabled" to UserManager.DISALLOW_MOUNT_PHYSICAL_MEDIA,
        "outgoingCallsDisabled" to UserManager.DISALLOW_OUTGOING_CALLS,
        "smsDisabled" to UserManager.DISALLOW_SMS,
        "appsControlDisabled" to UserManager.DISALLOW_APPS_CONTROL,
        "uninstallAppsDisabled" to UserManager.DISALLOW_UNINSTALL_APPS,
        "modifyAccountsDisabled" to UserManager.DISALLOW_MODIFY_ACCOUNTS,
    )

    /** Applies everything that does not need the network. Returns problems found (empty = compliant). */
    @Suppress("DEPRECATION")
    fun apply(context: Context, s: JSONObject): List<String> {
        val errors = mutableListOf<String>()
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        fun step(name: String, block: () -> Unit) {
            try { block() } catch (e: Exception) {
                Log.w(MdmApp.TAG, "Policy step $name failed", e)
                errors += "$name: ${e.message ?: e.javaClass.simpleName}"
            }
        }

        step("Self permissions") { grantSelfPermissions(context) }

        // Passcode
        step("Passcode") {
            val complexity = s.optString("passwordComplexity", "none")
            if (Build.VERSION.SDK_INT >= 31) {
                dpm.setRequiredPasswordComplexity(when (complexity) {
                    "low" -> DevicePolicyManager.PASSWORD_COMPLEXITY_LOW
                    "medium" -> DevicePolicyManager.PASSWORD_COMPLEXITY_MEDIUM
                    "high" -> DevicePolicyManager.PASSWORD_COMPLEXITY_HIGH
                    else -> DevicePolicyManager.PASSWORD_COMPLEXITY_NONE
                })
            } else {
                dpm.setPasswordQuality(admin, when (complexity) {
                    "low" -> DevicePolicyManager.PASSWORD_QUALITY_SOMETHING
                    "medium" -> DevicePolicyManager.PASSWORD_QUALITY_NUMERIC_COMPLEX
                    "high" -> DevicePolicyManager.PASSWORD_QUALITY_ALPHANUMERIC
                    else -> DevicePolicyManager.PASSWORD_QUALITY_UNSPECIFIED
                })
                if (complexity != "none") setMinLength(dpm, admin, s.optInt("minPasswordLength", 0))
            }
            dpm.setMaximumFailedPasswordsForWipe(admin, s.optInt("maxFailedPasswordsForWipe", 0))
            dpm.setMaximumTimeToLock(admin, s.optInt("screenLockTimeoutSeconds", 0) * 1000L)
        }

        // Restrictions
        step("Camera") { dpm.setCameraDisabled(admin, s.optBoolean("cameraDisabled")) }
        step("Screen capture") { dpm.setScreenCaptureDisabled(admin, s.optBoolean("screenCaptureDisabled")) }
        val lost = Prefs(context).lostMode
        step("Status bar") { dpm.setStatusBarDisabled(admin, lost || s.optBoolean("statusBarDisabled")) }
        for ((key, restriction) in RESTRICTIONS) {
            step("Restriction $key") {
                if (s.optBoolean(key)) dpm.addUserRestriction(admin, restriction) else dpm.clearUserRestriction(admin, restriction)
            }
        }
        if (Build.VERSION.SDK_INT >= 29) step("Unknown sources (global)") {
            if (s.optBoolean("installUnknownSourcesDisabled")) dpm.addUserRestriction(admin, UserManager.DISALLOW_INSTALL_UNKNOWN_SOURCES_GLOBALLY)
            else dpm.clearUserRestriction(admin, UserManager.DISALLOW_INSTALL_UNKNOWN_SOURCES_GLOBALLY)
        }

        // Lock screen message
        if (!lost) step("Lock screen message") {
            dpm.setDeviceOwnerLockScreenInfo(admin, s.optString("lockScreenMessage").takeIf { it.isNotBlank() && it != "null" })
        }

        // System updates
        step("System updates") {
            val start = s.optInt("systemUpdateWindowStartMinutes", 120)
            val end = s.optInt("systemUpdateWindowEndMinutes", 240)
            dpm.setSystemUpdatePolicy(admin, when (s.optString("systemUpdatePolicy")) {
                "automatic" -> SystemUpdatePolicy.createAutomaticInstallPolicy()
                "windowed" -> SystemUpdatePolicy.createWindowedInstallPolicy(start, end)
                "postpone" -> SystemUpdatePolicy.createPostponeInstallPolicy()
                else -> null
            })
        }

        // Blocked apps: hide the ones listed, unhide the ones we hid before but are no longer listed.
        step("Blocked apps") {
            val prefs = Prefs(context)
            val wanted = s.optJSONArray("blockedPackages").strings().filter { it != context.packageName }.toSet()
            for (pkg in prefs.hiddenByPolicy - wanted) runCatching { dpm.setApplicationHidden(admin, pkg, false) }
            for (pkg in wanted) runCatching { dpm.setApplicationHidden(admin, pkg, true) }
            prefs.hiddenByPolicy = wanted
        }

        // Location
        step("Location") {
            if (s.optBoolean("locationTracking") && Build.VERSION.SDK_INT >= 30) dpm.setLocationEnabled(admin, true)
        }

        step("Wi-Fi") { applyWifi(context, s.optJSONArray("wifiNetworks") ?: JSONArray()) }

        step("Certificates") { applyCaCerts(context, s.optJSONArray("caCertificates") ?: JSONArray()) }

        // Web content filter: push Chrome's managed URLAllowlist / URLBlocklist.
        step("Web filter") {
            applyWebFilter(context, s.optString("webFilterMode", "off"), s.optJSONArray("webFilterUrls").strings())
        }

        step("VPN") {
            val pkg = s.optString("alwaysOnVpnPackage").takeIf { it.isNotBlank() && it != "null" }
            if (Build.VERSION.SDK_INT >= 29) runCatching {
                if (pkg == null) dpm.setAlwaysOnVpnPackage(admin, null, false)
                else dpm.setAlwaysOnVpnPackage(admin, pkg, s.optBoolean("alwaysOnVpnLockdown"))
            }.onFailure { throw IllegalStateException("VPN app '$pkg' is not installed or does not support always-on.") }
        }

        // Kiosk (policy wins over a manual KIOSK_ON command)
        // Lost mode owns the screen; kiosk is restored when lost mode ends.
        if (!lost) step("Kiosk") {
            val policyPkgs = Kiosk.packagesFrom(s)
            Kiosk.apply(context, Kiosk.effectivePackages(context, policyPkgs))?.let { throw IllegalStateException(it) }
        }

        return errors
    }

    @Suppress("DEPRECATION")
    private fun setMinLength(dpm: DevicePolicyManager, admin: android.content.ComponentName, length: Int) =
        dpm.setPasswordMinimumLength(admin, length)

    /** Browsers whose managed configuration we set for URL filtering. */
    private val FILTERED_BROWSERS = listOf("com.android.chrome")

    /**
     * Applies a web content filter through Chrome's managed configuration (URLAllowlist / URLBlocklist).
     * allowlist = only the listed URLs load; blocklist = the listed URLs are blocked; off = clear the filter.
     */
    private fun applyWebFilter(context: Context, mode: String, urls: List<String>) {
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        val bundle = Bundle()
        when (mode) {
            "allowlist" -> {
                bundle.putStringArray("URLBlocklist", arrayOf("*"))
                bundle.putStringArray("URLAllowlist", urls.toTypedArray())
            }
            "blocklist" -> bundle.putStringArray("URLBlocklist", urls.toTypedArray())
            else -> { /* off: an empty bundle clears any filter we set before */ }
        }
        for (pkg in FILTERED_BROWSERS) runCatching { dpm.setApplicationRestrictions(admin, pkg, bundle) }
    }

    /** Installs required apps that are missing or older than the catalog version. Retries at most every 30 min per app. */
    suspend fun installRequiredApps(context: Context, api: ApiClient, apps: JSONArray): List<String> {
        val prefs = Prefs(context)
        val errors = mutableListOf<String>()
        for (i in 0 until apps.length()) {
            val a = apps.getJSONObject(i)
            val pkg = a.getString("packageName")
            val wantedVersion = if (a.isNull("versionCode")) null else a.optLong("versionCode")
            val installed = Telemetry.versionCode(context, pkg)
            if (installed != null && (wantedVersion == null || installed >= wantedVersion)) continue
            if (System.currentTimeMillis() - prefs.requiredAttemptAt(pkg) < 30 * 60_000) {
                errors += "Required app $pkg not installed yet"
                continue
            }
            prefs.setRequiredAttemptAt(pkg, System.currentTimeMillis())
            val (ok, msg) = runCatching { PackageOps.installFromUrl(context, api, a.getString("url"), a.optString("sha256"), pkg) }
                .getOrElse { false to (it.message ?: "error") }
            if (!ok) errors += "Required app $pkg: $msg"
        }
        return errors
    }

    /** Called when management is removed: lift every restriction this agent may have set. */
    fun clearAll(context: Context) {
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        runCatching { Kiosk.apply(context, emptyList()) }
        runCatching { dpm.setCameraDisabled(admin, false) }
        runCatching { dpm.setScreenCaptureDisabled(admin, false) }
        runCatching { dpm.setStatusBarDisabled(admin, false) }
        runCatching { dpm.setMaximumFailedPasswordsForWipe(admin, 0) }
        runCatching { dpm.setMaximumTimeToLock(admin, 0) }
        runCatching { if (Build.VERSION.SDK_INT >= 31) dpm.setRequiredPasswordComplexity(DevicePolicyManager.PASSWORD_COMPLEXITY_NONE) }
        runCatching { dpm.setSystemUpdatePolicy(admin, null) }
        runCatching { dpm.setDeviceOwnerLockScreenInfo(admin, null) }
        for (r in RESTRICTIONS.values) runCatching { dpm.clearUserRestriction(admin, r) }
        if (Build.VERSION.SDK_INT >= 29) runCatching { dpm.clearUserRestriction(admin, UserManager.DISALLOW_INSTALL_UNKNOWN_SOURCES_GLOBALLY) }
        // Apps can be hidden by the policy or one by one from the console; the user could not get either back later.
        runCatching {
            context.packageManager.getInstalledPackages(PackageManager.MATCH_UNINSTALLED_PACKAGES).map { it.packageName }
        }.getOrDefault(Prefs(context).hiddenByPolicy.toList()).forEach { pkg ->
            runCatching { if (dpm.isApplicationHidden(admin, pkg)) dpm.setApplicationHidden(admin, pkg, false) }
        }
        if (Build.VERSION.SDK_INT >= 29) runCatching { dpm.setAlwaysOnVpnPackage(admin, null, false) }
        for (pkg in FILTERED_BROWSERS) runCatching { dpm.setApplicationRestrictions(admin, pkg, Bundle()) }
        val prefs = Prefs(context)
        for (pem in prefs.installedCaCerts) runCatching { dpm.uninstallCaCert(admin, pem.toByteArray()) }
        prefs.installedCaCerts = emptySet()
    }

    /** The device owner may grant itself runtime permissions; that is how location and serial number work without prompts. */
    fun grantSelfPermissions(context: Context) {
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        val perms = mutableListOf(
            Manifest.permission.ACCESS_FINE_LOCATION,
            Manifest.permission.ACCESS_COARSE_LOCATION,
            Manifest.permission.READ_PHONE_STATE,
            Manifest.permission.READ_CONTACTS,
            Manifest.permission.WRITE_CONTACTS,
        )
        if (Build.VERSION.SDK_INT >= 29) perms += Manifest.permission.ACCESS_BACKGROUND_LOCATION
        if (Build.VERSION.SDK_INT >= 33) perms += Manifest.permission.POST_NOTIFICATIONS
        for (p in perms) {
            runCatching { dpm.setPermissionGrantState(admin, context.packageName, p, DevicePolicyManager.PERMISSION_GRANT_STATE_GRANTED) }
        }
    }

    @Suppress("DEPRECATION")
    private fun applyWifi(context: Context, networks: JSONArray) {
        val wm = context.applicationContext.getSystemService(WifiManager::class.java)
        val prefs = Prefs(context)
        val known = prefs.wifiNetworks.toMutableMap()
        val wanted = mutableMapOf<String, JSONObject>()
        for (i in 0 until networks.length()) networks.getJSONObject(i).let { wanted[it.getString("ssid")] = it }

        // Remove networks we added that are no longer in the policy.
        // Keys are "ssid#settingsHash", so a changed password replaces the old entry.
        for ((key, id) in known.toMap()) if (key.substringBeforeLast('#') !in wanted) {
            wm.removeNetwork(id)
            known.remove(key)
        }
        for ((ssid, n) in wanted) {
            val signature = "$ssid|${n.optString("security")}|${n.optString("password")}".hashCode()
            val key = "$ssid#$signature"
            if (key in known) continue
            known.keys.filter { it.substringBeforeLast('#') == ssid }.forEach { wm.removeNetwork(known.remove(it)!!) }
            val config = WifiConfiguration().apply {
                SSID = "\"$ssid\""
                hiddenSSID = n.optBoolean("hidden")
                val password = n.optString("password").takeIf { it.isNotEmpty() && it != "null" }
                when (n.optString("security", "WPA")) {
                    "NONE" -> allowedKeyManagement.set(WifiConfiguration.KeyMgmt.NONE)
                    "WEP" -> {
                        allowedKeyManagement.set(WifiConfiguration.KeyMgmt.NONE)
                        wepKeys[0] = "\"$password\""
                        wepTxKeyIndex = 0
                    }
                    else -> preSharedKey = "\"$password\""
                }
            }
            val id = wm.addNetwork(config)
            if (id == -1) throw IllegalStateException("Could not add Wi-Fi network $ssid")
            wm.enableNetwork(id, false)
            known[key] = id
        }
        prefs.wifiNetworks = known
    }

    /** Installs trusted CA certificates from the policy and removes ones we installed that were dropped. */
    private fun applyCaCerts(context: Context, certs: JSONArray) {
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        val prefs = Prefs(context)
        val wanted = (0 until certs.length()).mapNotNull { certs.getJSONObject(it).optString("pem").takeIf { p -> p.contains("CERTIFICATE") } }.toSet()
        val installed = prefs.installedCaCerts.toMutableSet()

        for (pem in installed - wanted) {
            runCatching { dpm.uninstallCaCert(admin, pem.toByteArray()) }
            installed.remove(pem)
        }
        for (pem in wanted) {
            val bytes = pem.toByteArray()
            if (runCatching { dpm.hasCaCertInstalled(admin, bytes) }.getOrDefault(false)) { installed.add(pem); continue }
            val ok = runCatching { dpm.installCaCert(admin, bytes) }.getOrDefault(false)
            if (ok) installed.add(pem) else throw IllegalStateException("A CA certificate could not be installed (check the PEM is valid).")
        }
        prefs.installedCaCerts = installed
    }

    fun JSONArray?.strings(): List<String> =
        if (this == null) emptyList() else (0 until length()).mapNotNull { optString(it).takeIf { s -> s.isNotBlank() } }
}
