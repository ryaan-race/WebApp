package com.webapp.mdmagent

import android.app.admin.DevicePolicyManager
import android.content.ComponentName
import android.content.Context
import android.os.UserManager

object Dpm {
    fun get(context: Context): DevicePolicyManager = context.getSystemService(DevicePolicyManager::class.java)
    fun admin(context: Context) = ComponentName(context, AdminReceiver::class.java)
    fun isDeviceOwner(context: Context) = get(context).isDeviceOwnerApp(context.packageName)
}

/**
 * After a restart and until the first unlock ("direct boot") Android keeps the normal app storage
 * encrypted. WorkManager, Firebase and most apps are unavailable then, but the agent still checks in,
 * so a phone that was restarted can be located, rung, locked or erased.
 */
object DirectBoot {
    fun isUnlocked(context: Context) = context.getSystemService(UserManager::class.java)?.isUserUnlocked != false

    /** Commands that work before the first unlock. The server sends the others again until they are done. */
    val COMMANDS = setOf("SYNC", "LOCK", "REBOOT", "WIPE", "RETIRE", "RESET_PASSWORD", "RING", "LOCATE", "MESSAGE",
        "LOST_MODE_ON", "LOST_MODE_OFF")
}
