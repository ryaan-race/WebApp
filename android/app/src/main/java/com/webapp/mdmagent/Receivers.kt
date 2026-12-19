package com.webapp.mdmagent

import android.app.admin.DeviceAdminReceiver
import android.app.admin.DevicePolicyManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.PersistableBundle
import android.util.Log
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import java.util.concurrent.TimeUnit

class AdminReceiver : DeviceAdminReceiver() {
    /** Android 9 and older finish QR provisioning here instead of in PolicyComplianceActivity. */
    override fun onProfileProvisioningComplete(context: Context, intent: Intent) {
        @Suppress("DEPRECATION")
        val extras = intent.getParcelableExtra<PersistableBundle>(DevicePolicyManager.EXTRA_PROVISIONING_ADMIN_EXTRAS_BUNDLE)
        Provisioning.saveExtras(context, extras)
        Provisioning.onBecameOwner(context)
    }

    override fun onEnabled(context: Context, intent: Intent) {
        if (Dpm.isDeviceOwner(context)) Provisioning.onBecameOwner(context)
    }
}

object Provisioning {
    fun saveExtras(context: Context, extras: PersistableBundle?) {
        val prefs = Prefs(context)
        extras?.getString("server_url")?.let { prefs.serverUrl = it }
        extras?.getString("enrollment_token")?.let { prefs.enrollmentToken = it }
    }

    fun onBecameOwner(context: Context) {
        PolicyEnforcer.grantSelfPermissions(context)
        MdmService.start(context)
        CheckInWorker.schedule(context)
    }
}

/** The device user tapped "Acknowledge" on a message that required it: report the read receipt to the server. */
class AckReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val cmdId = intent.getLongExtra("cmdId", 0)
        val notifId = intent.getIntExtra("notifId", 0)
        if (cmdId <= 0) return
        val pending = goAsync()
        Thread {
            try {
                val prefs = Prefs(context)
                val url = prefs.serverUrl
                val token = prefs.deviceToken
                if (url != null && token != null) {
                    kotlinx.coroutines.runBlocking {
                        ApiClient(url, token).post("/api/agent/ack", org.json.JSONObject().put("id", cmdId))
                    }
                }
                context.getSystemService(android.app.NotificationManager::class.java).cancel(notifId)
            } catch (e: Exception) {
                Log.w(MdmApp.TAG, "Acknowledge failed", e)
            } finally {
                pending.finish()
            }
        }.start()
    }
}

/** An app was installed or removed: check in soon so the server can log it. */
class PackageChangeReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.getBooleanExtra(Intent.EXTRA_REPLACING, false)) return
        if (Dpm.isDeviceOwner(context)) MdmService.syncSoon(context)
    }
}

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (Dpm.isDeviceOwner(context)) MdmService.start(context)
        CheckInWorker.schedule(context)
    }
}

/** Safety net: if the system ever kills the foreground service, this restarts it and checks in. */
class CheckInWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        if (!Dpm.isDeviceOwner(applicationContext)) return Result.success()
        MdmService.start(applicationContext)
        runCatching { Agent.checkIn(applicationContext) }.onFailure { Log.w(MdmApp.TAG, "Worker check-in failed", it) }
        return Result.success()
    }

    companion object {
        fun schedule(context: Context) {
            WorkManager.getInstance(context).enqueueUniquePeriodicWork(
                "checkin", ExistingPeriodicWorkPolicy.KEEP,
                PeriodicWorkRequestBuilder<CheckInWorker>(15, TimeUnit.MINUTES).build()
            )
        }
    }
}
