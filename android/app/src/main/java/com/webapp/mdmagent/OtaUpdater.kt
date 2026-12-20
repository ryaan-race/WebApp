package com.webapp.mdmagent

import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.util.Log
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.security.MessageDigest

/**
 * Over-the-air self-update. On check-in the server sends the checksum + version of the APK the
 * console currently holds. When that checksum differs from the one we last evaluated, we download
 * the APK, verify its checksum, and — only if its versionCode is strictly newer than the running
 * build — install it silently (we are the device owner). This can never downgrade a device, and a
 * device re-evaluates a given APK only once, so there is no reinstall loop.
 */
object OtaUpdater {
    private const val MIN_INTERVAL_MS = 2 * 60 * 60_000L // check at most every 2 hours

    suspend fun maybeUpdate(context: Context, api: ApiClient, serverUrl: String, update: org.json.JSONObject?) {
        if (update == null) return
        val sha = update.optString("sha256").takeIf { it.isNotBlank() } ?: return
        val prefs = Prefs(context)
        if (sha == prefs.otaSeenSha) return
        if (System.currentTimeMillis() - prefs.otaCheckedAt < MIN_INTERVAL_MS) return
        prefs.otaCheckedAt = System.currentTimeMillis()

        val file = File(context.cacheDir, "agent-update.apk")
        try {
            api.download("$serverUrl/agent/agent.apk", file)
            val actual = withContext(Dispatchers.IO) { sha256Url(file) }
            if (!actual.equals(sha, ignoreCase = true)) {
                Log.w(MdmApp.TAG, "OTA: checksum mismatch, skipping")
                return
            }
            val info = context.packageManager.getPackageArchiveInfo(file.absolutePath, 0)
            if (info == null) { Log.w(MdmApp.TAG, "OTA: could not read downloaded APK"); return }
            val candidate = if (Build.VERSION.SDK_INT >= 28) info.longVersionCode
                else @Suppress("DEPRECATION") info.versionCode.toLong()
            // Mark this APK evaluated regardless of outcome, so we don't re-download it next time.
            prefs.otaSeenSha = sha
            if (candidate <= BuildConfig.VERSION_CODE) {
                Log.i(MdmApp.TAG, "OTA: server APK v$candidate not newer than ${BuildConfig.VERSION_CODE}")
                return
            }
            Log.i(MdmApp.TAG, "OTA: updating ${BuildConfig.VERSION_CODE} -> $candidate")
            val (ok, msg) = PackageOps.install(context, file, context.packageName)
            if (!ok) Log.w(MdmApp.TAG, "OTA: install failed: $msg")
        } catch (e: Exception) {
            Log.w(MdmApp.TAG, "OTA: update check failed", e)
        } finally {
            runCatching { file.delete() }
        }
    }

    /** base64url(no padding) of the SHA-256 — matches how the server stores AgentApkSha256. */
    private fun sha256Url(file: File): String {
        val md = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { input ->
            val buf = ByteArray(64 * 1024)
            while (true) { val n = input.read(buf); if (n < 0) break; md.update(buf, 0, n) }
        }
        return android.util.Base64.encodeToString(
            md.digest(),
            android.util.Base64.URL_SAFE or android.util.Base64.NO_PADDING or android.util.Base64.NO_WRAP
        )
    }
}
