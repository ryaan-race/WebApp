package com.webapp.mdmagent

import android.app.Activity
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.Typeface
import android.os.Bundle
import android.view.Gravity
import android.view.WindowManager
import android.widget.LinearLayout
import android.widget.TextView

/**
 * Lost mode: the phone shows only a full-screen message (pinned with lock task mode), the status bar is
 * disabled, and the agent reports location on every check-in until an admin turns it off.
 */
object LostMode {
    fun enable(context: Context, message: String, phone: String?) {
        val prefs = Prefs(context)
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        prefs.lostMessage = message
        prefs.lostPhone = phone
        prefs.lostMode = true
        // Take over from kiosk mode, if it was on.
        dpm.clearPackagePersistentPreferredActivities(admin, context.packageName)
        setComponent(context, KioskActivity::class.java, false)
        dpm.setLockTaskPackages(admin, arrayOf(context.packageName))
        val home = setComponent(context, LostModeActivity::class.java, true)
        dpm.addPersistentPreferredActivity(admin, homeFilter(), home)
        runCatching { dpm.setStatusBarDisabled(admin, true) }
        runCatching { dpm.setDeviceOwnerLockScreenInfo(admin, listOfNotNull(message, phone).joinToString("\n")) }
        context.startActivity(Intent(context, LostModeActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        dpm.lockNow()
    }

    fun disable(context: Context) {
        val prefs = Prefs(context)
        val dpm = Dpm.get(context)
        val admin = Dpm.admin(context)
        prefs.lostMode = false
        dpm.clearPackagePersistentPreferredActivities(admin, context.packageName)
        dpm.setLockTaskPackages(admin, arrayOf())
        setComponent(context, LostModeActivity::class.java, false)
        // Restore whatever the policy wants (status bar, lock screen text, kiosk).
        prefs.kioskActive = null
        prefs.appliedPolicyHash = null
        prefs.policyJson?.let { PolicyEnforcer.apply(context, org.json.JSONObject(it)) }
        runCatching {
            context.startActivity(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        }
    }

    fun homeFilter() = IntentFilter(Intent.ACTION_MAIN).apply {
        addCategory(Intent.CATEGORY_HOME)
        addCategory(Intent.CATEGORY_DEFAULT)
    }

    private fun setComponent(context: Context, cls: Class<*>, enabled: Boolean): ComponentName {
        val c = ComponentName(context, cls)
        context.packageManager.setComponentEnabledSetting(
            c,
            if (enabled) PackageManager.COMPONENT_ENABLED_STATE_ENABLED else PackageManager.COMPONENT_ENABLED_STATE_DISABLED,
            PackageManager.DONT_KILL_APP
        )
        return c
    }
}

class LostModeActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        val prefs = Prefs(this)
        val pad = (24 * resources.displayMetrics.density).toInt()
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER
            setPadding(pad, pad, pad, pad)
            setBackgroundColor(Color.rgb(17, 24, 39))
        }
        fun line(text: String, size: Float, bold: Boolean = false, color: Int = Color.WHITE) = TextView(this).apply {
            this.text = text
            textSize = size
            setTextColor(color)
            gravity = Gravity.CENTER
            if (bold) typeface = Typeface.DEFAULT_BOLD
            setPadding(0, pad / 3, 0, pad / 3)
        }
        root.addView(line("This device is lost", 28f, bold = true))
        root.addView(line(prefs.lostMessage ?: "Please return it to its owner.", 18f, color = Color.rgb(203, 210, 220)))
        prefs.lostPhone?.takeIf { it.isNotBlank() }?.let { root.addView(line("Call $it", 22f, bold = true, color = Color.rgb(96, 165, 250))) }
        root.addView(line("Managed by ${prefs.organizationName ?: "your organization"}", 13f, color = Color.rgb(152, 162, 179)))
        setContentView(root)
    }

    override fun onResume() {
        super.onResume()
        if (!Prefs(this).lostMode) { finish(); return }
        runCatching { startLockTask() }
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        // Ignore: the phone stays on this screen until lost mode is turned off.
    }
}
