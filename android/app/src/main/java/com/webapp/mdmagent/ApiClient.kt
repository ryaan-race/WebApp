package com.webapp.mdmagent

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URL

class ApiException(val code: Int, message: String) : Exception(message)

/** Minimal JSON-over-HTTP client for the MDM server. */
class ApiClient(private val baseUrl: String, private val deviceToken: String?) {

    suspend fun post(path: String, body: Any): JSONObject = withContext(Dispatchers.IO) {
        val conn = open(baseUrl + path)
        conn.requestMethod = "POST"
        conn.doOutput = true
        conn.setRequestProperty("Content-Type", "application/json")
        conn.outputStream.use { it.write(body.toString().toByteArray()) }
        val code = conn.responseCode
        val text = (if (code in 200..299) conn.inputStream else conn.errorStream)?.bufferedReader()?.use { it.readText() } ?: ""
        conn.disconnect()
        if (code !in 200..299) {
            val msg = runCatching { JSONObject(text).optString("error") }.getOrNull()?.takeIf { it.isNotEmpty() } ?: "HTTP $code"
            throw ApiException(code, msg)
        }
        if (text.isBlank() || text.trimStart().startsWith("[")) JSONObject() else dropNulls(JSONObject(text))
    }

    suspend fun postArray(path: String, body: JSONArray) = post(path, body)

    /** Uploads raw bytes (e.g. a JPEG screen frame) to [path]. Returns the HTTP status code. */
    suspend fun postBytes(path: String, bytes: ByteArray, contentType: String): Int = withContext(Dispatchers.IO) {
        val conn = open(baseUrl + path)
        conn.requestMethod = "POST"
        conn.doOutput = true
        conn.setRequestProperty("Content-Type", contentType)
        conn.setFixedLengthStreamingMode(bytes.size)
        conn.outputStream.use { it.write(bytes) }
        val code = conn.responseCode
        conn.inputStream?.close()
        conn.disconnect()
        code
    }

    /** Downloads [url] (absolute) to [target], sending the device token. */
    suspend fun download(url: String, target: File) = withContext(Dispatchers.IO) {
        val conn = open(url)
        conn.readTimeout = 120_000
        val code = conn.responseCode
        if (code !in 200..299) throw ApiException(code, "Download failed: HTTP $code")
        conn.inputStream.use { input -> target.outputStream().use { input.copyTo(it) } }
        conn.disconnect()
    }

    /**
     * Removes empty (null) fields. The server sends them for settings nobody has filled in, and Android's
     * optString() turns a JSON null into the text "null", e.g. an app PIN of "null" that nobody can enter.
     */
    private fun dropNulls(json: JSONObject): JSONObject {
        for (key in json.keys().asSequence().toList()) {
            if (json.isNull(key)) json.remove(key) else dropNullsIn(json.get(key))
        }
        return json
    }

    private fun dropNullsIn(value: Any) {
        when (value) {
            is JSONObject -> dropNulls(value)
            is JSONArray -> for (i in 0 until value.length()) dropNullsIn(value.get(i))
        }
    }

    private fun open(url: String): HttpURLConnection {
        val conn = URL(url).openConnection() as HttpURLConnection
        conn.connectTimeout = 20_000
        conn.readTimeout = 30_000
        conn.setRequestProperty("Accept", "application/json")
        conn.setRequestProperty("User-Agent", "MdmAgent/${BuildConfig.VERSION_NAME}")
        deviceToken?.let { conn.setRequestProperty("Authorization", "Bearer $it") }
        return conn
    }
}
