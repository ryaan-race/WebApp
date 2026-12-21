package com.webapp.mdmagent

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.PowerManager
import android.provider.Settings

/**
 * Battery-optimization exemption. When the agent is NOT exempt, aggressive OEM power management
 * (common on Motorola/Xiaomi/etc.) can suspend or force-stop it while the phone is idle, so the
 * console shows the device offline until it is next used. Exempting the agent keeps it checking in.
 * There is no silent device-owner API for this, so we surface a one-tap system prompt in the app.
 */
object BatteryOpt {
    fun isExempt(context: Context): Boolean {
        val pm = context.getSystemService(PowerManager::class.java) ?: return true
        return pm.isIgnoringBatteryOptimizations(context.packageName)
    }

    /** Opens the system "allow this app to run in the background" prompt for the agent. */
    fun request(context: Context) {
        runCatching {
            context.startActivity(
                Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS)
                    .setData(Uri.parse("package:${context.packageName}"))
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            )
        }
    }
}
