package com.webapp.mdmagent

import android.content.Context
import android.util.Log
import com.google.firebase.FirebaseApp
import com.google.firebase.FirebaseOptions
import com.google.firebase.messaging.FirebaseMessaging
import com.google.firebase.messaging.FirebaseMessagingService
import com.google.firebase.messaging.RemoteMessage
import org.json.JSONObject

/**
 * Firebase Cloud Messaging, configured at runtime with the project settings the server sends.
 * A push only says "check in now"; commands still come over the authenticated agent API.
 */
object Push {
    /** Initialises Firebase from saved settings. Safe to call repeatedly. */
    fun init(context: Context) {
        val json = Prefs(context).firebaseConfig ?: return
        runCatching {
            if (FirebaseApp.getApps(context).isNotEmpty()) return
            val c = JSONObject(json)
            val options = FirebaseOptions.Builder()
                .setProjectId(c.getString("projectId"))
                .setApplicationId(c.getString("appId"))
                .setApiKey(c.getString("apiKey"))
                .setGcmSenderId(c.getString("senderId"))
                .build()
            FirebaseApp.initializeApp(context.applicationContext, options)
            refreshToken(context)
        }.onFailure { Log.w(MdmApp.TAG, "Firebase init failed", it) }
    }

    /** Called with the "firebase" object from a check-in response (or null when push is turned off). */
    fun configure(context: Context, config: JSONObject?) {
        val prefs = Prefs(context)
        val json = config?.toString()
        if (json == prefs.firebaseConfig) {
            if (json != null && prefs.fcmToken == null) refreshToken(context)
            return
        }
        prefs.firebaseConfig = json
        prefs.fcmToken = null
        runCatching { FirebaseApp.getApps(context).forEach { it.delete() } }
        if (json != null) init(context)
    }

    private fun refreshToken(context: Context) {
        runCatching {
            FirebaseMessaging.getInstance().token
                .addOnSuccessListener { token -> if (token != Prefs(context).fcmToken) { Prefs(context).fcmToken = token; MdmService.syncSoon(context) } }
                .addOnFailureListener { Log.w(MdmApp.TAG, "No FCM token (Google Play services missing?)", it) }
        }
    }
}

class PushService : FirebaseMessagingService() {
    override fun onMessageReceived(message: RemoteMessage) {
        if (Dpm.isDeviceOwner(this)) MdmService.syncSoon(applicationContext)
    }

    override fun onNewToken(token: String) {
        Prefs(this).fcmToken = token
        if (Dpm.isDeviceOwner(this)) MdmService.syncSoon(applicationContext)
    }
}
