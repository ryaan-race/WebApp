package com.webapp.mdmagent

import android.content.Context
import org.json.JSONObject

/**
 * Feature 14: SOS. The device user presses the SOS button in the agent app; this sends the phone's
 * current location to the server, which raises a critical alert that reaches IT at once. It never
 * takes control of the phone — it only asks for help.
 */
object Sos {
    /** Sends an SOS with the best location we can get. Returns true if the server accepted it. */
    suspend fun send(context: Context, message: String?): Boolean {
        val prefs = Prefs(context)
        val url = prefs.serverUrl ?: return false
        val token = prefs.deviceToken ?: return false
        val body = JSONObject()
        runCatching { LocationHelper.current(context) }.getOrNull()?.let {
            body.put("location", LocationHelper.toJson(it))
        }
        if (!message.isNullOrBlank()) body.put("message", message.trim())
        return runCatching {
            ApiClient(url, token).post("/api/agent/sos", body)
            // Nudge a check-in so the console refreshes quickly.
            MdmService.syncSoon(context)
            true
        }.getOrDefault(false)
    }
}
