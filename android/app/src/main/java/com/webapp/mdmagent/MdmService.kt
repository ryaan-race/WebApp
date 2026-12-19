package com.webapp.mdmagent

import android.app.Notification
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.util.Log
import androidx.core.app.NotificationCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** Foreground service that keeps the agent checking in. Its notification is the user's visible sign that the device is managed. */
class MdmService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val wake = Channel<Unit>(Channel.CONFLATED)

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        // startForeground can throw (e.g. ForegroundServiceStartNotAllowed on Android 12+ if we
        // were started from the background). If it does, give up quietly instead of crashing the
        // process — a crash during provisioning shows the user "Something went wrong".
        try {
            val n = buildNotification(this)
            if (Build.VERSION.SDK_INT >= 34) startForeground(NOTIFICATION_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
            else startForeground(NOTIFICATION_ID, n)
        } catch (e: Exception) {
            Log.w(MdmApp.TAG, "startForeground failed; stopping service", e)
            running = false
            stopSelf()
            return
        }
        scope.launch {
            while (true) {
                val delaySeconds = try { Agent.checkIn(applicationContext) } catch (e: Exception) {
                    Log.e(MdmApp.TAG, "Check-in loop error", e); 60
                }
                withTimeoutOrNull(delaySeconds * 1000L) { wake.receive() }
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_SYNC) wake.trySend(Unit)
        return START_STICKY
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    companion object {
        private const val NOTIFICATION_ID = 1
        private const val ACTION_SYNC = "sync"
        @Volatile private var running = false

        fun start(context: Context) {
            runCatching {
                context.startForegroundService(Intent(context, MdmService::class.java))
                running = true
            }.onFailure { Log.w(MdmApp.TAG, "Could not start service", it) }
        }

        fun syncSoon(context: Context) {
            runCatching { context.startForegroundService(Intent(context, MdmService::class.java).setAction(ACTION_SYNC)) }
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, MdmService::class.java))
            running = false
        }

        fun updateNotification(context: Context) {
            if (!Dpm.isDeviceOwner(context)) return
            runCatching { context.getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, buildNotification(context)) }
        }

        private fun buildNotification(context: Context): Notification {
            val prefs = Prefs(context)
            val org = prefs.organizationName ?: "your organization"
            val text = when {
                prefs.rejected -> "The management server no longer recognises this device."
                !prefs.isEnrolled -> "Finishing enrollment…"
                prefs.lastError != null -> "Can't reach the server right now. Retrying."
                else -> "Your organization can see device details, location and installed apps."
            }
            val open = PendingIntent.getActivity(
                context, 0, Intent(context, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
            )
            return NotificationCompat.Builder(context, MdmApp.CHANNEL_STATUS)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle("This device is managed by $org")
                .setContentText(text)
                .setStyle(NotificationCompat.BigTextStyle().bigText(text))
                .setOngoing(true)
                .setContentIntent(open)
                .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
                .build()
        }
    }
}
