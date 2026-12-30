package com.webapp.mdmagent

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.io.File
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

/** Silent install / uninstall. As device owner, PackageInstaller needs no user confirmation. */
object PackageOps {
    private val waiting = ConcurrentHashMap<Int, CompletableDeferred<Pair<Boolean, String>>>()
    private val nextId = AtomicInteger(1000)

    suspend fun installFromUrl(context: Context, api: ApiClient, url: String, sha256: String?, packageName: String): Pair<Boolean, String> {
        val file = File(context.cacheDir, "install-${System.currentTimeMillis()}.apk")
        try {
            api.download(url, file)
            if (!sha256.isNullOrBlank()) {
                val actual = withContext(Dispatchers.IO) { sha256(file) }
                if (!actual.equals(sha256, ignoreCase = true)) return false to "Checksum mismatch; download corrupted."
            }
            // Updating the agent itself ends this process before it can report the result, so the server sends the
            // command again. Without this check the agent would reinstall itself over and over.
            if (packageName == context.packageName && archiveVersion(context, file) == BuildConfig.VERSION_CODE.toLong())
                return true to "Already installed"
            return install(context, file, packageName)
        } finally {
            file.delete()
        }
    }

    private fun archiveVersion(context: Context, apk: File): Long? =
        context.packageManager.getPackageArchiveInfo(apk.absolutePath, 0)?.let {
            if (Build.VERSION.SDK_INT >= 28) it.longVersionCode else @Suppress("DEPRECATION") it.versionCode.toLong()
        }

    suspend fun install(context: Context, apk: File, packageName: String): Pair<Boolean, String> {
        val installer = context.packageManager.packageInstaller
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
        params.setAppPackageName(packageName)
        val sessionId = installer.createSession(params)
        val deferred = CompletableDeferred<Pair<Boolean, String>>()
        waiting[sessionId] = deferred
        withContext(Dispatchers.IO) {
            installer.openSession(sessionId).use { session ->
                session.openWrite("base.apk", 0, apk.length()).use { out ->
                    apk.inputStream().use { it.copyTo(out) }
                    session.fsync(out)
                }
                session.commit(pendingIntent(context, sessionId).intentSender)
            }
        }
        return withTimeoutOrNull(180_000) { deferred.await() }.also { waiting.remove(sessionId) }
            ?: (false to "Install timed out.")
    }

    suspend fun uninstall(context: Context, packageName: String): Pair<Boolean, String> {
        val id = nextId.incrementAndGet()
        val deferred = CompletableDeferred<Pair<Boolean, String>>()
        waiting[id] = deferred
        context.packageManager.packageInstaller.uninstall(packageName, pendingIntent(context, id).intentSender)
        return withTimeoutOrNull(120_000) { deferred.await() }.also { waiting.remove(id) }
            ?: (false to "Uninstall timed out.")
    }

    private fun pendingIntent(context: Context, id: Int): PendingIntent {
        val intent = Intent(context, PackageResultReceiver::class.java).putExtra(EXTRA_ID, id)
        // Must be mutable: the system adds the result extras to it.
        return PendingIntent.getBroadcast(context, id, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE)
    }

    internal fun complete(id: Int, ok: Boolean, message: String) {
        waiting[id]?.complete(ok to message)
    }

    private fun sha256(file: File): String {
        val md = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { input ->
            val buf = ByteArray(64 * 1024)
            while (true) {
                val n = input.read(buf)
                if (n < 0) break
                md.update(buf, 0, n)
            }
        }
        return md.digest().joinToString("") { "%02x".format(it) }
    }

    const val EXTRA_ID = "op_id"
}

class PackageResultReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val id = intent.getIntExtra(PackageOps.EXTRA_ID, -1)
        val status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)
        val message = intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE) ?: ""
        when (status) {
            PackageInstaller.STATUS_SUCCESS -> PackageOps.complete(id, true, "Done")
            PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                // Should not happen for a device owner; if it does, show the system prompt.
                @Suppress("DEPRECATION")
                val confirm = intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)
                confirm?.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)?.let { runCatching { context.startActivity(it) } }
            }
            else -> PackageOps.complete(id, false, "Failed (status $status) $message".trim())
        }
    }
}
