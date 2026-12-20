package com.webapp.mdmagent

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.SystemClock
import android.util.Log

/**
 * A self-rescheduling "allow while idle" alarm that nudges a check-in roughly every few minutes.
 * This supplements the foreground-service poll and the 15-minute WorkManager safety net so the
 * console sees the device as online sooner after the screen goes off, without any special
 * permission. In deep Doze the OS still throttles these to ~15-minute windows; when the device is
 * awake they fire on time. Instant updates still come over FCM when push is configured.
 */
object Heartbeat {
    private const val INTERVAL_MS = 5 * 60_000L // 5 minutes

    fun schedule(context: Context) {
        runCatching {
            val am = context.getSystemService(AlarmManager::class.java) ?: return
            am.setAndAllowWhileIdle(
                AlarmManager.ELAPSED_REALTIME_WAKEUP,
                SystemClock.elapsedRealtime() + INTERVAL_MS,
                pending(context)
            )
        }.onFailure { Log.w(MdmApp.TAG, "Heartbeat schedule failed", it) }
    }

    fun cancel(context: Context) {
        runCatching { context.getSystemService(AlarmManager::class.java)?.cancel(pending(context)) }
    }

    private fun pending(context: Context): PendingIntent {
        val intent = Intent(context, HeartbeatReceiver::class.java)
        return PendingIntent.getBroadcast(
            context, 0, intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
    }
}

class HeartbeatReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (Dpm.isDeviceOwner(context) && Prefs(context).isEnrolled) {
            MdmService.syncSoon(context)
        }
        // Always reschedule so the chain keeps going.
        Heartbeat.schedule(context)
    }
}
