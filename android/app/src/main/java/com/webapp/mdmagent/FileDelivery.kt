package com.webapp.mdmagent

import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import androidx.core.app.NotificationCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.security.MessageDigest

/**
 * Delivers a content-library file to the device, transparently: it is downloaded, saved to the public
 * Downloads folder (or the app's files folder on old Android) and the user is shown a notification.
 * Nothing is hidden — the point is the person can see and open the file their IT sent.
 */
object FileDelivery {

    suspend fun deliver(
        context: Context, api: ApiClient, url: String, sha256: String?,
        fileName: String, contentType: String, displayName: String
    ): Pair<Boolean, String> {
        val tmp = File(context.cacheDir, "deliver-${System.currentTimeMillis()}")
        try {
            api.download(url, tmp)
            if (!sha256.isNullOrBlank()) {
                val actual = withContext(Dispatchers.IO) { sha256(tmp) }
                if (!actual.equals(sha256, ignoreCase = true)) return false to "Checksum mismatch; download corrupted."
            }
            val safeName = fileName.ifBlank { "file" }
            val uri = withContext(Dispatchers.IO) { saveToDownloads(context, tmp, safeName, contentType) }
            notify(context, displayName.ifBlank { safeName }, safeName, uri, contentType)
            return true to "Delivered to the device's Downloads"
        } catch (e: Exception) {
            return false to (e.message ?: e.javaClass.simpleName)
        } finally {
            tmp.delete()
        }
    }

    private fun saveToDownloads(context: Context, src: File, name: String, contentType: String): Uri? {
        if (Build.VERSION.SDK_INT >= 29) {
            val resolver = context.contentResolver
            val values = ContentValues().apply {
                put(MediaStore.Downloads.DISPLAY_NAME, name)
                put(MediaStore.Downloads.MIME_TYPE, contentType.ifBlank { "application/octet-stream" })
                put(MediaStore.Downloads.IS_PENDING, 1)
            }
            val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                ?: throw IllegalStateException("Could not create the download entry.")
            resolver.openOutputStream(uri)!!.use { out -> src.inputStream().use { it.copyTo(out) } }
            values.clear()
            values.put(MediaStore.Downloads.IS_PENDING, 0)
            resolver.update(uri, values, null, null)
            return uri
        }
        // Android 9 and older: app-specific external files (no storage permission needed).
        val dir = context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS) ?: context.filesDir
        val dest = File(dir, name)
        src.copyTo(dest, overwrite = true)
        return null
    }

    private fun notify(context: Context, title: String, fileName: String, uri: Uri?, contentType: String) {
        val builder = NotificationCompat.Builder(context, MdmApp.CHANNEL_MESSAGES)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("New file from IT")
            .setContentText(title)
            .setStyle(NotificationCompat.BigTextStyle().bigText("$title\nSaved to Downloads as $fileName."))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
        if (uri != null) {
            val view = Intent(Intent.ACTION_VIEW)
                .setDataAndType(uri, contentType.ifBlank { "*/*" })
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
            val pi = PendingIntent.getActivity(
                context, (System.currentTimeMillis() % 100000).toInt(), view,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            builder.setContentIntent(pi).addAction(0, "Open", pi)
        }
        context.getSystemService(NotificationManager::class.java)
            .notify((System.currentTimeMillis() % 100000).toInt(), builder.build())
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
}
