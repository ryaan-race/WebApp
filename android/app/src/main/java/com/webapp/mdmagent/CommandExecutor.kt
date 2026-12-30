package com.webapp.mdmagent

import android.app.NotificationManager
import android.app.admin.DevicePolicyManager
import android.content.Context
import android.media.AudioAttributes
import android.media.AudioManager
import android.media.MediaPlayer
import android.media.RingtoneManager
import android.media.ToneGenerator
import android.os.Build
import android.os.Handler
import android.os.Looper
import androidx.core.app.NotificationCompat
import org.json.JSONObject
import java.security.SecureRandom

/** Outcome of a command. [after] runs only once the result has reached the server (reboot, wipe, retire). */
class CommandOutcome(val ok: Boolean, val message: String, val after: (suspend () -> Unit)? = null)

class CommandExecutor(private val context: Context, private val api: ApiClient) {
    private val dpm = Dpm.get(context)
    private val admin = Dpm.admin(context)
    private val prefs = Prefs(context)

    suspend fun execute(type: String, payload: JSONObject): CommandOutcome = try {
        when (type) {
            "SYNC" -> CommandOutcome(true, "Synced")
            "LOCK" -> { dpm.lockNow(); CommandOutcome(true, "Locked") }
            "REBOOT" -> CommandOutcome(true, "Rebooting") { dpm.reboot(admin) }
            "WIPE" -> CommandOutcome(true, "Erasing device") {
                var flags = 0
                if (payload.optBoolean("wipeExternal")) flags = flags or DevicePolicyManager.WIPE_EXTERNAL_STORAGE
                if (Build.VERSION.SDK_INT >= 34) dpm.wipeDevice(flags) else dpm.wipeData(flags)
            }
            "RESET_PASSWORD" -> resetPassword(payload)
            "RING" -> ring(payload.optInt("seconds", 30))
            "LOCATE" -> {
                val loc = LocationHelper.current(context)
                if (loc == null) CommandOutcome(false, "No location available. Is Location on?")
                else {
                    Agent.pendingLocation = loc
                    CommandOutcome(true, "%.5f, %.5f (±%.0f m)".format(loc.latitude, loc.longitude, loc.accuracy))
                }
            }
            "MESSAGE" -> showMessage(payload.optString("title", "Message"), payload.optString("text"),
                payload.optBoolean("requireAck"), payload.optLong("_cmdId", 0))
            "PUSH_FILE" -> {
                val (ok, msg) = FileDelivery.deliver(
                    context, api, payload.getString("url"), payload.optString("sha256"),
                    payload.optString("fileName", payload.optString("name", "file")),
                    payload.optString("contentType", "application/octet-stream"),
                    payload.optString("name", "File")
                )
                CommandOutcome(ok, msg)
            }
            "INSTALL_APP" -> {
                val (ok, msg) = PackageOps.installFromUrl(
                    context, api, payload.getString("url"), payload.optString("sha256"), payload.getString("packageName")
                )
                CommandOutcome(ok, if (ok) "Installed" else msg)
            }
            "UNINSTALL_APP" -> {
                val pkg = payload.getString("packageName")
                val (ok, msg) = PackageOps.uninstall(context, pkg)
                CommandOutcome(ok, if (ok) "Uninstalled" else msg)
            }
            "HIDE_APP" -> hide(payload.getString("packageName"), true)
            "UNHIDE_APP" -> hide(payload.getString("packageName"), false)
            "CLEAR_APP_DATA" -> clearData(payload.getString("packageName"))
            "KIOSK_ON" -> {
                val arr = payload.optJSONArray("packages")
                val pkgs = if (arr != null) (0 until arr.length()).map { arr.optString(it).trim() }.filter { it.isNotEmpty() }
                           else listOf(payload.getString("packageName"))
                prefs.kioskFromCommand = pkgs.joinToString(",")
                if (prefs.lostMode) CommandOutcome(true, "Saved; kiosk starts when lost mode is turned off")
                else {
                    val err = Kiosk.apply(context, Kiosk.effectivePackages(context, currentPolicyKiosk()))
                    if (err != null) { prefs.kioskFromCommand = null; CommandOutcome(false, err) } else CommandOutcome(true, "Kiosk mode on: ${pkgs.joinToString(", ")}")
                }
            }
            "KIOSK_OFF" -> {
                prefs.kioskFromCommand = null
                val policyPkgs = currentPolicyKiosk()
                Kiosk.apply(context, policyPkgs)
                if (policyPkgs.isNotEmpty()) CommandOutcome(false, "Kiosk is required by the policy; change the policy to turn it off.")
                else CommandOutcome(true, "Kiosk mode off")
            }
            "LOST_MODE_ON" -> {
                LostMode.enable(context, payload.optString("message").ifBlank { "This device is lost. Please return it." },
                    payload.optString("phone").takeIf { it.isNotBlank() })
                CommandOutcome(true, "Lost mode on")
            }
            "LOST_MODE_OFF" -> {
                LostMode.disable(context)
                CommandOutcome(true, "Lost mode off")
            }
            // Transparent remote screen view: the user must approve Android's screen-capture prompt,
            // and the system shows a recording indicator the whole time. Nothing is captured silently.
            "REMOTE_VIEW_ON" -> {
                ScreenCapture.request(context)
                CommandOutcome(true, "Screen share requested. The device user must approve the on-screen prompt.")
            }
            "REMOTE_VIEW_OFF" -> {
                ScreenCapture.stop(context)
                CommandOutcome(true, "Screen view stopped")
            }
            "RETIRE" -> CommandOutcome(true, "Management removed") {
                ScreenCapture.stop(context)
                if (prefs.lostMode) LostMode.disable(context)
                Contacts.clear(context)
                PolicyEnforcer.clearAll(context)
                prefs.clearEnrollment()
                @Suppress("DEPRECATION")
                dpm.clearDeviceOwnerApp(context.packageName)
                MdmService.stop(context)
            }
            else -> CommandOutcome(false, "This agent version does not support $type")
        }
    } catch (e: Exception) {
        CommandOutcome(false, e.message ?: e.javaClass.simpleName)
    }

    private fun currentPolicyKiosk(): List<String> = prefs.policyJson?.let {
        Kiosk.packagesFrom(JSONObject(it))
    } ?: emptyList()

    private fun resetPassword(payload: JSONObject): CommandOutcome {
        val token = prefs.resetPasswordToken?.let { android.util.Base64.decode(it, android.util.Base64.NO_WRAP) }
        if (token == null || !dpm.isResetPasswordTokenActive(admin)) {
            ensureResetPasswordToken(context)
            return CommandOutcome(false, "Passcode reset is not ready yet: the user must unlock the device once, then try again.")
        }
        val pw = payload.optString("password").takeIf { it.isNotEmpty() }
        val ok = dpm.resetPasswordWithToken(admin, pw, token, 0)
        if (ok && payload.optBoolean("lock", true)) dpm.lockNow()
        return if (ok) CommandOutcome(true, if (pw == null) "Passcode removed" else "Passcode changed")
        else CommandOutcome(false, "Android rejected the passcode (does it meet the policy's complexity rules?)")
    }

    private fun ring(seconds: Int): CommandOutcome {
        val am = context.getSystemService(AudioManager::class.java)
        runCatching { dpm.setMasterVolumeMuted(admin, false) }
        am.setStreamVolume(AudioManager.STREAM_ALARM, am.getStreamMaxVolume(AudioManager.STREAM_ALARM), 0)
        val uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM) ?: RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE)
        val player = runCatching { MediaPlayer().apply {
            setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ALARM).build())
            setDataSource(context, uri)
            isLooping = true
            prepare()
            start()
        } }.getOrNull()
        val ms = seconds.coerceIn(5, 120) * 1000
        // The alarm sound can be unreadable before the first unlock; Android's built-in tone always works.
        val tone = if (player == null) ToneGenerator(AudioManager.STREAM_ALARM, ToneGenerator.MAX_VOLUME)
            .apply { startTone(ToneGenerator.TONE_CDMA_ALERT_CALL_GUARD, ms) } else null
        Handler(Looper.getMainLooper()).postDelayed({ runCatching { player?.stop(); player?.release(); tone?.release() } }, ms.toLong())
        return CommandOutcome(true, "Ringing for ${seconds}s")
    }

    private fun showMessage(title: String, text: String, requireAck: Boolean, cmdId: Long): CommandOutcome {
        val notifId = (System.currentTimeMillis() % 100000).toInt()
        val builder = NotificationCompat.Builder(context, MdmApp.CHANNEL_MESSAGES)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
        if (requireAck && cmdId > 0) {
            // The message stays until the user taps Acknowledge; that tap is reported back as a read receipt.
            val ackIntent = android.content.Intent(context, AckReceiver::class.java)
                .putExtra("cmdId", cmdId).putExtra("notifId", notifId)
            val pi = android.app.PendingIntent.getBroadcast(
                context, cmdId.toInt(), ackIntent,
                android.app.PendingIntent.FLAG_UPDATE_CURRENT or android.app.PendingIntent.FLAG_IMMUTABLE
            )
            builder.setAutoCancel(false).setOngoing(true).addAction(0, "Acknowledge", pi)
        } else {
            builder.setAutoCancel(true)
        }
        context.getSystemService(NotificationManager::class.java).notify(notifId, builder.build())
        return CommandOutcome(true, if (requireAck) "Delivered — awaiting acknowledgment" else "Shown")
    }

    private fun hide(pkg: String, hidden: Boolean): CommandOutcome {
        val ok = dpm.setApplicationHidden(admin, pkg, hidden)
        return CommandOutcome(ok, if (ok) (if (hidden) "Hidden" else "Visible") else "App not found")
    }

    private suspend fun clearData(pkg: String): CommandOutcome {
        if (Build.VERSION.SDK_INT < 28) return CommandOutcome(false, "Needs Android 9 or newer")
        val result = kotlinx.coroutines.CompletableDeferred<Boolean>()
        dpm.clearApplicationUserData(admin, pkg, context.mainExecutor) { _, ok -> result.complete(ok) }
        return if (result.await()) CommandOutcome(true, "App data cleared") else CommandOutcome(false, "Could not clear data")
    }

    companion object {
        /** A random token registered with Android so the server can later reset the passcode without knowing the old one. */
        fun ensureResetPasswordToken(context: Context) {
            val prefs = Prefs(context)
            val dpm = Dpm.get(context)
            val admin = Dpm.admin(context)
            runCatching {
                if (prefs.resetPasswordToken != null && dpm.isResetPasswordTokenActive(admin)) return
                val existing = prefs.resetPasswordToken?.let { android.util.Base64.decode(it, android.util.Base64.NO_WRAP) }
                val token = existing ?: ByteArray(32).also { SecureRandom().nextBytes(it) }
                if (dpm.setResetPasswordToken(admin, token)) {
                    prefs.resetPasswordToken = android.util.Base64.encodeToString(token, android.util.Base64.NO_WRAP)
                }
            }
        }
    }
}
