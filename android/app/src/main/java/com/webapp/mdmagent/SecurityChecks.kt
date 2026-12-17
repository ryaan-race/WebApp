package com.webapp.mdmagent

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.os.Build
import android.telephony.SubscriptionManager
import java.io.File

/** On-device tamper and SIM checks reported to the server, which turns them into compliance results. */
object SecurityChecks {
    private val SU_PATHS = listOf(
        "/system/bin/su", "/system/xbin/su", "/sbin/su", "/su/bin/su", "/data/local/xbin/su", "/data/local/bin/su",
        "/system/sd/xbin/su", "/system/bin/failsafe/su", "/data/local/su", "/system/app/Superuser.apk", "/data/adb/magisk", "/sbin/.magisk"
    )
    private val ROOT_PACKAGES = listOf("com.topjohnwu.magisk", "eu.chainfire.supersu", "com.koushikdutta.superuser", "com.noshufou.android.su", "me.weishu.kernelsu")

    /** Returns null when no sign of root was found, otherwise the reason. */
    fun rootReason(context: Context): String? {
        SU_PATHS.firstOrNull { runCatching { File(it).exists() }.getOrDefault(false) }?.let { return "found $it" }
        if (Build.TAGS?.contains("test-keys") == true) return "test-keys build"
        ROOT_PACKAGES.firstOrNull { Telemetry.versionCode(context, it) != null }?.let { return "root app $it installed" }
        val debuggable = runCatching {
            @SuppressLint("PrivateApi")
            val sp = Class.forName("android.os.SystemProperties")
            sp.getMethod("get", String::class.java).invoke(null, "ro.debuggable") as String
        }.getOrNull()
        if (debuggable == "1" && Build.TYPE != "user") return "debuggable ${Build.TYPE} build"
        return null
    }

    /** Human-readable SIM summary and a stable fingerprint of the inserted SIM(s). */
    @SuppressLint("MissingPermission")
    fun sim(context: Context): Pair<String, String>? {
        if (!Telemetry.has(context, Manifest.permission.READ_PHONE_STATE)) return null
        return runCatching { simUnchecked(context) }.getOrNull()
    }

    @SuppressLint("MissingPermission")
    private fun simUnchecked(context: Context): Pair<String, String>? {
        val sm = context.getSystemService(SubscriptionManager::class.java) ?: return null
        val subs = sm.activeSubscriptionInfoList.orEmpty().sortedBy { it.simSlotIndex }
        if (subs.isEmpty()) return "No SIM" to "none"
        val info = subs.joinToString("; ") { "${it.carrierName ?: it.displayName} (slot ${it.simSlotIndex + 1})" }
        val ids = subs.joinToString("|") { s ->
            @Suppress("DEPRECATION")
            val iccid = runCatching { s.iccId }.getOrNull().orEmpty()
            val mccMnc = if (Build.VERSION.SDK_INT >= 29) "${s.mccString}${s.mncString}" else @Suppress("DEPRECATION") "${s.mcc}${s.mnc}"
            @Suppress("DEPRECATION")
            val number = runCatching { s.number }.getOrNull().orEmpty()
            if (iccid.isNotBlank()) iccid else "$mccMnc:${s.carrierName}:$number:${s.simSlotIndex}"
        }
        return info to Telemetry.sha256(ids)
    }
}
