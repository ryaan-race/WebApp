package com.webapp.mdmagent

import android.app.Activity
import android.app.Notification
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.graphics.Bitmap
import android.graphics.PixelFormat
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.ImageReader
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.os.IBinder
import android.util.Log
import androidx.core.app.NotificationCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import java.io.ByteArrayOutputStream
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Transparent remote screen view. The flow is deliberately visible to the device user:
 *  1. REMOTE_VIEW_ON launches [ScreenConsentActivity], which shows Android's own screen-capture
 *     consent dialog. Nothing is captured until the user taps "Start now".
 *  2. While capturing, [ScreenCaptureService] runs as a foreground service with an ongoing
 *     notification, and the OS shows its mandatory screen-recording indicator the entire time.
 *  3. Frames are JPEG snapshots sent to the server for a live view only; no video is recorded.
 * There is no silent or hidden capture path.
 */
object ScreenCapture {
    fun request(context: Context) {
        val i = Intent(context, ScreenConsentActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        context.startActivity(i)
    }

    fun stop(context: Context) {
        runCatching { context.startService(Intent(context, ScreenCaptureService::class.java).setAction(ScreenCaptureService.ACTION_STOP)) }
    }
}

/** Transparent activity that only exists to show the system screen-capture consent dialog. */
class ScreenConsentActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val mpm = getSystemService(MediaProjectionManager::class.java)
        @Suppress("DEPRECATION")
        startActivityForResult(mpm.createScreenCaptureIntent(), REQ)
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == REQ && resultCode == Activity.RESULT_OK && data != null) {
            val svc = Intent(this, ScreenCaptureService::class.java)
                .putExtra(ScreenCaptureService.EXTRA_CODE, resultCode)
                .putExtra(ScreenCaptureService.EXTRA_DATA, data)
            startForegroundService(svc)
        }
        finish()
    }

    companion object { private const val REQ = 4711 }
}

/** Foreground service that mirrors the display into JPEG frames and uploads them while a session is live. */
class ScreenCaptureService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var projection: MediaProjection? = null
    private var vdisplay: VirtualDisplay? = null
    private var reader: ImageReader? = null
    private var thread: HandlerThread? = null
    private val busy = AtomicBoolean(false)
    @Volatile private var lastSent = 0L

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) { stopSelf(); return START_NOT_STICKY }

        startForegroundCompat()

        val code = intent?.getIntExtra(EXTRA_CODE, Activity.RESULT_CANCELED) ?: Activity.RESULT_CANCELED
        val data: Intent? = if (Build.VERSION.SDK_INT >= 33) intent?.getParcelableExtra(EXTRA_DATA, Intent::class.java)
            else @Suppress("DEPRECATION") intent?.getParcelableExtra(EXTRA_DATA)
        if (code != Activity.RESULT_OK || data == null) { stopSelf(); return START_NOT_STICKY }

        val prefs = Prefs(this)
        if (!prefs.isEnrolled) { stopSelf(); return START_NOT_STICKY }
        val api = ApiClient(prefs.serverUrl!!, prefs.deviceToken)

        runCatching { startCapture(code, data, api) }.onFailure {
            Log.w(MdmApp.TAG, "Screen capture failed to start", it); stopSelf()
        }
        return START_NOT_STICKY
    }

    private fun startCapture(code: Int, data: Intent, api: ApiClient) {
        val mpm = getSystemService(MediaProjectionManager::class.java)
        val proj = mpm.getMediaProjection(code, data) ?: run { stopSelf(); return }
        projection = proj

        val dm = resources.displayMetrics
        // Downscale so the longest side is at most 720px — enough to read the screen, small to upload.
        val maxSide = 720f
        val scale = minOf(1f, maxSide / maxOf(dm.widthPixels, dm.heightPixels))
        val w = (dm.widthPixels * scale).toInt().coerceAtLeast(2) and 1.inv()
        val h = (dm.heightPixels * scale).toInt().coerceAtLeast(2) and 1.inv()

        thread = HandlerThread("mdm-screen").also { it.start() }
        val handler = Handler(thread!!.looper)

        proj.registerCallback(object : MediaProjection.Callback() {
            override fun onStop() { stopSelf() }
        }, handler)

        val ir = ImageReader.newInstance(w, h, PixelFormat.RGBA_8888, 2)
        reader = ir
        vdisplay = proj.createVirtualDisplay(
            "mdm-screen", w, h, dm.densityDpi,
            DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, ir.surface, null, handler
        )

        ir.setOnImageAvailableListener({ r ->
            val image = r.acquireLatestImage() ?: return@setOnImageAvailableListener
            try {
                val now = System.currentTimeMillis()
                // Throttle to ~1.3s and skip if a previous upload is still in flight.
                if (now - lastSent < 1300 || !busy.compareAndSet(false, true)) return@setOnImageAvailableListener
                lastSent = now
                val jpeg = toJpeg(image, w, h)
                scope.launch {
                    try {
                        val status = api.postBytes("/api/agent/screen", jpeg, "image/jpeg")
                        if (status == 401) stopSelf()
                    } catch (e: Exception) {
                        Log.w(MdmApp.TAG, "Frame upload failed", e)
                    } finally { busy.set(false) }
                }
            } finally { image.close() }
        }, handler)
    }

    private fun toJpeg(image: android.media.Image, w: Int, h: Int): ByteArray {
        val plane = image.planes[0]
        val pixelStride = plane.pixelStride
        val rowStride = plane.rowStride
        val rowPadding = rowStride - pixelStride * w
        val bmp = Bitmap.createBitmap(w + rowPadding / pixelStride, h, Bitmap.Config.ARGB_8888)
        bmp.copyPixelsFromBuffer(plane.buffer)
        val cropped = if (rowPadding == 0) bmp else Bitmap.createBitmap(bmp, 0, 0, w, h)
        val out = ByteArrayOutputStream()
        cropped.compress(Bitmap.CompressFormat.JPEG, 45, out)
        if (cropped != bmp) cropped.recycle()
        bmp.recycle()
        return out.toByteArray()
    }

    private fun startForegroundCompat() {
        val open = PendingIntent.getActivity(
            this, 0, Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )
        val org = Prefs(this).organizationName ?: "your organization"
        val text = "Your screen is being shared with $org for support. Tap to stop."
        val stop = PendingIntent.getService(
            this, 1, Intent(this, ScreenCaptureService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )
        val n: Notification = NotificationCompat.Builder(this, MdmApp.CHANNEL_SCREEN)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("Screen sharing is on")
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setOngoing(true)
            .setContentIntent(open)
            .addAction(0, "Stop sharing", stop)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .build()
        if (Build.VERSION.SDK_INT >= 29)
            startForeground(NOTIFICATION_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION)
        else startForeground(NOTIFICATION_ID, n)
    }

    override fun onDestroy() {
        runCatching { vdisplay?.release() }
        runCatching { reader?.close() }
        runCatching { projection?.stop() }
        runCatching { thread?.quitSafely() }
        scope.cancel()
        super.onDestroy()
    }

    companion object {
        const val ACTION_STOP = "stop"
        const val EXTRA_CODE = "code"
        const val EXTRA_DATA = "data"
        private const val NOTIFICATION_ID = 7
    }
}
