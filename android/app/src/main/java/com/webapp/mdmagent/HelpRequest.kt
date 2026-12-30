package com.webapp.mdmagent

import android.content.Context
import org.json.JSONObject

/**
 * Feature 6: staff help requests. The device user picks a reason (and an optional note) in the agent
 * app and taps "Request help"; this posts it to the server, which records it and alerts IT. It carries
 * only the chosen reason and note — never any message content.
 */
object HelpRequest {
    /** Sends a help request. Returns true if the server accepted it. */
    suspend fun send(context: Context, category: String, message: String?): Boolean {
        val prefs = Prefs(context)
        val url = prefs.serverUrl ?: return false
        val token = prefs.deviceToken ?: return false
        val body = JSONObject().put("category", category)
        if (!message.isNullOrBlank()) body.put("message", message.trim())
        return runCatching {
            ApiClient(url, token).post("/api/agent/help", body)
            MdmService.syncSoon(context)
            true
        }.getOrDefault(false)
    }
}
