package com.webapp.mdmagent

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager

class MdmApp : Application() {
    override fun onCreate() {
        super.onCreate()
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
        Push.init(this)
        if (Dpm.isDeviceOwner(this)) MdmService.start(this)
        CheckInWorker.schedule(this)
    }

    companion object {
        const val CHANNEL_STATUS = "status"
        const val CHANNEL_MESSAGES = "messages"
        const val CHANNEL_SCREEN = "screen"
        const val TAG = "MdmAgent"
    }
}
