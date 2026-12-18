package com.webapp.mdmagent

import android.Manifest
import android.annotation.SuppressLint
import android.app.ActivityManager
import android.app.KeyguardManager
import android.app.admin.DevicePolicyManager
import android.content.Context
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.wifi.WifiManager
import android.os.BatteryManager
import android.os.Build
import android.os.Environment
import android.os.StatFs
import android.telephony.TelephonyManager
import androidx.core.content.ContextCompat
import org.json.JSONArray
import org.json.JSONObject
import java.net.Inet4Address
import java.security.MessageDigest

/** Collects device facts reported to the server. Every call is defensive: a missing value never blocks a check-in. */
object Telemetry {

    fun deviceInfo(context: Context): JSONObject = JSONObject().apply {
        put("manufacturer", Build.MANUFACTURER.replaceFirstChar { it.uppercase() })
        put("model", Build.MODEL)
        put("serial", serial(context))
        put("imei", imei(context))
        put("androidVersion", Build.VERSION.RELEASE)
        put("sdkInt", Build.VERSION.SDK_INT)
        put("securityPatch", Build.VERSION.SECURITY_PATCH)
        put("agentVersion", BuildConfig.VERSION_NAME)
        put("managementMode", if (Dpm.isDeviceOwner(context)) "Device Owner" else "Not device owner")
        put("suggestedName", "${Build.MANUFACTURER.replaceFirstChar { it.uppercase() }} ${Build.MODEL}")
    }

    @SuppressLint("MissingPermission", "HardwareIds")
    private fun serial(context: Context): String? = runCatching {
        if (has(context, Manifest.permission.READ_PHONE_STATE)) Build.getSerial() else null
    }.getOrNull()?.takeIf { it.isNotBlank() && it != Build.UNKNOWN }

    @SuppressLint("MissingPermission", "HardwareIds")
    private fun imei(context: Context): String? = runCatching {
        if (has(context, Manifest.permission.READ_PHONE_STATE)) context.getSystemService(TelephonyManager::class.java)?.imei else null
    }.getOrNull()?.takeIf { it.isNotBlank() }

    fun fill(context: Context, json: JSONObject) {
        val bm = context.getSystemService(BatteryManager::class.java)
        json.put("batteryLevel", bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY))
        json.put("charging", bm.isCharging)

        // Battery health details from the sticky ACTION_BATTERY_CHANGED broadcast.
        runCatching {
            val bi = context.registerReceiver(null, android.content.IntentFilter(android.content.Intent.ACTION_BATTERY_CHANGED))
            if (bi != null) {
                val tempTenths = bi.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, Int.MIN_VALUE)
                if (tempTenths != Int.MIN_VALUE) json.put("batteryTemperatureC", tempTenths / 10.0)
                val mv = bi.getIntExtra(BatteryManager.EXTRA_VOLTAGE, -1)
                if (mv > 0) json.put("batteryVoltageMv", mv)
                json.put("batteryHealth", when (bi.getIntExtra(BatteryManager.EXTRA_HEALTH, BatteryManager.BATTERY_HEALTH_UNKNOWN)) {
                    BatteryManager.BATTERY_HEALTH_GOOD -> "GOOD"
                    BatteryManager.BATTERY_HEALTH_OVERHEAT -> "OVERHEAT"
                    BatteryManager.BATTERY_HEALTH_DEAD -> "DEAD"
                    BatteryManager.BATTERY_HEALTH_OVER_VOLTAGE -> "OVER_VOLTAGE"
                    BatteryManager.BATTERY_HEALTH_COLD -> "COLD"
                    BatteryManager.BATTERY_HEALTH_UNSPECIFIED_FAILURE -> "FAILURE"
                    else -> "UNKNOWN"
                })
            }
        }

        runCatching {
            val stat = StatFs(Environment.getDataDirectory().path)
            json.put("storageTotal", stat.totalBytes)
            json.put("storageFree", stat.availableBytes)
        }
        runCatching {
            val mi = ActivityManager.MemoryInfo()
            context.getSystemService(ActivityManager::class.java).getMemoryInfo(mi)
            json.put("ramTotal", mi.totalMem)
        }
        runCatching { network(context, json) }
        json.put("isDeviceSecure", context.getSystemService(KeyguardManager::class.java).isDeviceSecure)
        runCatching {
            val status = Dpm.get(context).storageEncryptionStatus
            json.put("isEncrypted", status == DevicePolicyManager.ENCRYPTION_STATUS_ACTIVE ||
                status == DevicePolicyManager.ENCRYPTION_STATUS_ACTIVE_PER_USER ||
                status == DevicePolicyManager.ENCRYPTION_STATUS_ACTIVE_DEFAULT_KEY)
        }
    }

    @Suppress("DEPRECATION")
    private fun network(context: Context, json: JSONObject) {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val net = cm.activeNetwork ?: run { json.put("networkType", "OFFLINE"); return }
        val caps = cm.getNetworkCapabilities(net)
        val type = when {
            caps == null -> "UNKNOWN"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> "WIFI"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> "CELLULAR"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> "ETHERNET"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) -> "VPN"
            else -> "OTHER"
        }
        json.put("networkType", type)
        cm.getLinkProperties(net)?.linkAddresses
            ?.firstOrNull { it.address is Inet4Address && !it.address.isLoopbackAddress }
            ?.let { json.put("ipAddress", it.address.hostAddress) }
        if (type == "WIFI") {
            val ssid = context.applicationContext.getSystemService(WifiManager::class.java).connectionInfo?.ssid
            if (ssid != null && ssid != WifiManager.UNKNOWN_SSID) json.put("wifiSsid", ssid.trim('"'))
        }
    }

    /** Installed apps, including ones hidden by the MDM. */
    fun installedApps(context: Context): JSONArray {
        val pm = context.packageManager
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        val owner = Dpm.isDeviceOwner(context)
        @Suppress("DEPRECATION")
        val packages = pm.getInstalledPackages(PackageManager.MATCH_UNINSTALLED_PACKAGES)
        val list = JSONArray()
        for (p in packages) {
            val ai = p.applicationInfo ?: continue
            if ((ai.flags and ApplicationInfo.FLAG_INSTALLED) == 0) continue
            val system = (ai.flags and ApplicationInfo.FLAG_SYSTEM) != 0
            // Skip system packages with no launcher entry: they are noise (hundreds of them).
            if (system && pm.getLaunchIntentForPackage(p.packageName) == null) continue
            val hidden = owner && runCatching { dpm.isApplicationHidden(admin, p.packageName) }.getOrDefault(false)
            list.put(JSONObject().apply {
                put("packageName", p.packageName)
                put("label", runCatching { pm.getApplicationLabel(ai).toString() }.getOrDefault(p.packageName))
                put("versionName", p.versionName ?: "")
                put("versionCode", if (Build.VERSION.SDK_INT >= 28) p.longVersionCode else @Suppress("DEPRECATION") p.versionCode.toLong())
                put("system", system)
                put("hidden", hidden)
            })
        }
        return list
    }

    fun versionCode(context: Context, pkg: String): Long? = runCatching {
        @Suppress("DEPRECATION")
        val p = context.packageManager.getPackageInfo(pkg, PackageManager.MATCH_UNINSTALLED_PACKAGES)
        if (p.applicationInfo?.let { (it.flags and ApplicationInfo.FLAG_INSTALLED) != 0 } != true) null
        else if (Build.VERSION.SDK_INT >= 28) p.longVersionCode else @Suppress("DEPRECATION") p.versionCode.toLong()
    }.getOrNull()

    fun sha256(text: String): String =
        MessageDigest.getInstance("SHA-256").digest(text.toByteArray()).joinToString("") { "%02x".format(it) }

    fun has(context: Context, perm: String) =
        ContextCompat.checkSelfPermission(context, perm) == PackageManager.PERMISSION_GRANTED
}
