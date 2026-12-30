package com.webapp.mdmagent

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.util.Log

class MdmApp : Application() {
    override fun onCreate() {
        super.onCreate()
        // Each step is guarded: a crash in Application.onCreate would break every launch of the
        // app, including the setup-wizard provisioning activities ("Something went wrong").
        runCatching {
            val nm = getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(
                NotificationChannel(CHANNEL_STATUS, getString(R.string.channel_status), NotificationManager.IMPORTANCE_LOW)
            )
            nm.createNotificationChannel(
                NotificationChannel(CHANNEL_MESSAGES, getString(R.string.channel_messages), NotificationManager.IMPORTANCE_HIGH)
            )
            nm.createNotificationChannel(
                NotificationChannel(CHANNEL_SCREEN, getString(R.string.channel_screen), NotificationManager.IMPORTANCE_HIGH)
            )
        }.onFailure { Log.w(TAG, "Channel setup failed", it) }
        // Before the first unlock only the check-in service can run; BootReceiver starts the rest after it.
        val unlocked = DirectBoot.isUnlocked(this)
        if (unlocked) runCatching { Push.init(this) }
        // Only start the service once enrollment is complete. During the provisioning window
        // (device owner set, but not yet enrolled) starting a foreground service can crash the
        // process; EnrollWorker starts it afterwards instead.
        runCatching {
            if (Dpm.isDeviceOwner(this)) {
                val prefs = Prefs(this)
                if (prefs.isEnrolled) MdmService.start(this)
                else if (unlocked) EnrollWorker.kick(this)   // finish enrollment promptly after provisioning
            }
        }
        if (unlocked) runCatching { CheckInWorker.schedule(this) }
        runCatching { if (Dpm.isDeviceOwner(this) && Prefs(this).isEnrolled) Heartbeat.schedule(this) }
    }

    companion object {
        const val CHANNEL_STATUS = "status"
        const val CHANNEL_MESSAGES = "messages"
        const val CHANNEL_SCREEN = "screen"
        const val TAG = "MdmAgent"
    }
}
