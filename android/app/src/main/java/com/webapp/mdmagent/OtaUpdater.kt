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
 * build — install it silently (we are the device owner). This can never downgrade a device. A failed
 * install is tried again at the next check, up to MAX_TRIES times per APK, so there is no endless loop.
 */
object OtaUpdater {
    private const val RETRY_MS = 15 * 60_000L // wait before trying the same APK again
    private const val MAX_TRIES = 5

    suspend fun maybeUpdate(context: Context, api: ApiClient, serverUrl: String, update: org.json.JSONObject?) {
        if (update == null) return
        val sha = update.optString("sha256").takeIf { it.isNotBlank() } ?: return
        val prefs = Prefs(context)
        if (sha == prefs.otaSeenSha) return
        // A new APK is fetched at once. Only a repeat of the same one, after a failure, has to wait.
        if (sha == prefs.otaCheckedSha && System.currentTimeMillis() - prefs.otaCheckedAt < RETRY_MS) return
        prefs.otaCheckedSha = sha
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
            if (candidate <= BuildConfig.VERSION_CODE) {
                prefs.otaSeenSha = sha   // done with this APK: don't download it again
                Log.i(MdmApp.TAG, "OTA: server APK v$candidate not newer than ${BuildConfig.VERSION_CODE}")
                return
            }
            // Count the attempt first: a successful install replaces this process before it can return.
            val tries = if (prefs.otaTrySha == sha) prefs.otaTries + 1 else 1
            prefs.otaTrySha = sha
            prefs.otaTries = tries
            Log.i(MdmApp.TAG, "OTA: updating ${BuildConfig.VERSION_CODE} -> $candidate")
            val (ok, msg) = PackageOps.install(context, file, context.packageName)
            if (!ok) {
                Log.w(MdmApp.TAG, "OTA: install attempt $tries of $MAX_TRIES failed: $msg")
                if (tries >= MAX_TRIES) prefs.otaSeenSha = sha   // give up until another APK is uploaded
            }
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
