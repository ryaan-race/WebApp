package com.webapp.mdmagent

import android.app.Activity
import android.app.ActivityOptions
import android.app.admin.DevicePolicyManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle

/**
 * Kiosk mode: the device is pinned to one app with Android's lock task mode.
 * Our KioskActivity becomes the forced home screen and relaunches the app whenever it is closed.
 */
object Kiosk {

    /** The kiosk apps that should be active: the policy's list wins, else a manual KIOSK_ON command. */
    fun effectivePackages(context: Context, policyPackages: List<String>): List<String> =
        if (policyPackages.isNotEmpty()) policyPackages
        else (Prefs(context).kioskFromCommand ?: "").split(",").map { it.trim() }.filter { it.isNotEmpty() }

    /** Parses a kiosk package list from a policy/command JSON object: prefers the "kioskPackages"
     * array, falling back to the single "kioskPackage" string. */
    fun packagesFrom(json: org.json.JSONObject): List<String> {
        val arr = json.optJSONArray("kioskPackages")
        if (arr != null) return (0 until arr.length()).map { arr.optString(it).trim() }.filter { it.isNotEmpty() }
        val one = json.optString("kioskPackage").takeIf { it.isNotBlank() && it != "null" }
        return if (one != null) listOf(one) else emptyList()
    }

    /** Brings the device to the wanted kiosk state. Returns an error message or null. */
    fun apply(context: Context, packages: List<String>): String? {
        val prefs = Prefs(context)
        val joined = packages.joinToString(",")
        if (joined == (prefs.kioskActive ?: "")) {
            if (packages.isNotEmpty()) launch(context)
            return null
        }
        return if (packages.isEmpty()) { stop(context); null } else start(context, packages)
    }

    private fun start(context: Context, packages: List<String>): String? {
        val primary = packages.first()
        if (context.packageManager.getLaunchIntentForPackage(primary) == null) return "Kiosk app $primary is not installed."
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        val allowed = (listOf(context.packageName) + packages).distinct().toTypedArray()
        dpm.setLockTaskPackages(admin, allowed)
        if (Build.VERSION.SDK_INT >= 28) dpm.setLockTaskFeatures(admin, DevicePolicyManager.LOCK_TASK_FEATURE_GLOBAL_ACTIONS)
        val home = ComponentName(context, KioskActivity::class.java)
        context.packageManager.setComponentEnabledSetting(home, PackageManager.COMPONENT_ENABLED_STATE_ENABLED, PackageManager.DONT_KILL_APP)
        val filter = IntentFilter(Intent.ACTION_MAIN).apply {
            addCategory(Intent.CATEGORY_HOME)
            addCategory(Intent.CATEGORY_DEFAULT)
        }
        dpm.addPersistentPreferredActivity(admin, filter, home)
        Prefs(context).kioskActive = packages.joinToString(",")
        launch(context)
        return null
    }

    private fun stop(context: Context) {
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        dpm.clearPackagePersistentPreferredActivities(admin, context.packageName)
        dpm.setLockTaskPackages(admin, arrayOf())
        context.packageManager.setComponentEnabledSetting(
            ComponentName(context, KioskActivity::class.java),
            PackageManager.COMPONENT_ENABLED_STATE_DISABLED, PackageManager.DONT_KILL_APP
        )
        Prefs(context).kioskActive = null
        runCatching {
            context.startActivity(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        }
    }

    private fun launch(context: Context) {
        runCatching {
            context.startActivity(Intent(context, KioskActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        }
    }
}

class KioskActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
    }

    override fun onResume() {
        super.onResume()
        val pkg = (Prefs(this).kioskActive ?: "").split(",").map { it.trim() }.firstOrNull { it.isNotEmpty() }
        if (pkg == null) { finish(); return }
        runCatching { startLockTask() }
        val launch = packageManager.getLaunchIntentForPackage(pkg) ?: return
        launch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (Build.VERSION.SDK_INT >= 28) {
            val options = ActivityOptions.makeBasic().setLockTaskEnabled(true)
            runCatching { startActivity(launch, options.toBundle()) }
        } else {
            runCatching { startActivity(launch) }
        }
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        // Ignore: this is the kiosk home screen.
    }
}
