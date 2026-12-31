package com.webapp.mdmagent

import android.content.Context
import android.content.SharedPreferences

/** Everything the agent remembers between runs. Stored in device-protected storage so it works before first unlock. */
class Prefs(context: Context) {
    private val sp: SharedPreferences =
        context.createDeviceProtectedStorageContext().getSharedPreferences("mdm", Context.MODE_PRIVATE)

    var serverUrl: String?
        get() = sp.getString("server_url", null)
        set(v) = sp.edit().putString("server_url", v?.trimEnd('/')).apply()
    var enrollmentToken: String?
        get() = sp.getString("enrollment_token", null)
        set(v) = sp.edit().putString("enrollment_token", v).apply()
    var deviceToken: String?
        get() = sp.getString("device_token", null)
        set(v) = sp.edit().putString("device_token", v).apply()
    var deviceId: String?
        get() = sp.getString("device_id", null)
        set(v) = sp.edit().putString("device_id", v).apply()
    var deviceName: String?
        get() = sp.getString("device_name", null)
        set(v) = sp.edit().putString("device_name", v).apply()
    var organizationName: String?
        get() = sp.getString("org_name", null)
        set(v) = sp.edit().putString("org_name", v).apply()
    /** Set when the server stops recognising this device (deleted, retired or wiped from the console). */
    var rejected: Boolean
        get() = sp.getBoolean("rejected", false)
        set(v) = sp.edit().putBoolean("rejected", v).apply()

    var lastCheckIn: Long
        get() = sp.getLong("last_checkin", 0)
        set(v) = sp.edit().putLong("last_checkin", v).apply()
    var lastError: String?
        get() = sp.getString("last_error", null)
        set(v) = sp.edit().putString("last_error", v).apply()
    var checkInIntervalSeconds: Int
        get() = sp.getInt("checkin_interval", 60)
        set(v) = sp.edit().putInt("checkin_interval", v).apply()

    // Policy state
    var policyJson: String?
        get() = sp.getString("policy_json", null)
        set(v) = sp.edit().putString("policy_json", v).apply()
    var appliedPolicyHash: String?
        get() = sp.getString("policy_hash", null)
        set(v) = sp.edit().putString("policy_hash", v).apply()
    var appliedPolicyVersion: Int
        get() = sp.getInt("policy_version", 0)
        set(v) = sp.edit().putInt("policy_version", v).apply()
    var policyAppliedAt: Long
        get() = sp.getLong("policy_applied_at", 0)
        set(v) = sp.edit().putLong("policy_applied_at", v).apply()
    var policyError: String?
        get() = sp.getString("policy_error", null)
        set(v) = sp.edit().putString("policy_error", v).apply()
    var hiddenByPolicy: Set<String>
        get() = sp.getStringSet("hidden_by_policy", emptySet()) ?: emptySet()
        set(v) = sp.edit().putStringSet("hidden_by_policy", v).apply()
    /** "ssid" -> network id, for networks this agent added. Stored as "ssid\u0000id". */
    var wifiNetworks: Map<String, Int>
        get() = (sp.getStringSet("wifi_networks", emptySet()) ?: emptySet()).mapNotNull {
            val parts = it.split('\u0000'); if (parts.size == 2) parts[0] to parts[1].toInt() else null
        }.toMap()
        set(v) = sp.edit().putStringSet("wifi_networks", v.map { "${it.key}\u0000${it.value}" }.toSet()).apply()
    /** PEM strings of CA certificates this agent installed, so they can be removed when dropped from policy. */
    var installedCaCerts: Set<String>
        get() = sp.getStringSet("installed_ca_certs", emptySet()) ?: emptySet()
        set(v) = sp.edit().putStringSet("installed_ca_certs", v).apply()

    // Kiosk
    var kioskFromCommand: String?
        get() = sp.getString("kiosk_command", null)
        set(v) = sp.edit().putString("kiosk_command", v).apply()
    var kioskActive: String?
        get() = sp.getString("kiosk_active", null)
        set(v) = sp.edit().putString("kiosk_active", v).apply()

    // Reporting state
    var appsHash: String?
        get() = sp.getString("apps_hash", null)
        set(v) = sp.edit().putString("apps_hash", v).apply()
    var appsSentAt: Long
        get() = sp.getLong("apps_sent_at", 0)
        set(v) = sp.edit().putLong("apps_sent_at", v).apply()
    var lastLocationAt: Long
        get() = sp.getLong("last_location_at", 0)
        set(v) = sp.edit().putLong("last_location_at", v).apply()
    var usageSentAt: Long
        get() = sp.getLong("usage_sent_at", 0)
        set(v) = sp.edit().putLong("usage_sent_at", v).apply()
    var dataUsageSentAt: Long
        get() = sp.getLong("data_usage_sent_at", 0)
        set(v) = sp.edit().putLong("data_usage_sent_at", v).apply()
    /** Hash of the last work-contact set written to the address book, so we only rewrite on change (Feature 12). */
    var contactsHash: String?
        get() = sp.getString("contacts_hash", null)
        set(v) = sp.edit().putString("contacts_hash", v).apply()
    var resetPasswordToken: String?
        get() = sp.getString("reset_pw_token", null)
        set(v) = sp.edit().putString("reset_pw_token", v).apply()

    /** Results of executed commands not yet delivered to the server, as JSON lines. */
    var pendingResults: Set<String>
        get() = sp.getStringSet("pending_results", emptySet()) ?: emptySet()
        set(v) = sp.edit().putStringSet("pending_results", v).commit().let { }
    /** Ids of commands already executed, so a re-delivered command is not run twice. */
    var executedCommands: Set<String>
        get() = sp.getStringSet("executed", emptySet()) ?: emptySet()
        set(v) = sp.edit().putStringSet("executed", v.sortedBy { it.toLongOrNull() ?: 0 }.takeLast(200).toSet()).commit().let { }
    /** Package -> last time we tried to install it as a required app. */
    fun requiredAttemptAt(pkg: String) = sp.getLong("req_$pkg", 0)
    fun setRequiredAttemptAt(pkg: String, t: Long) = sp.edit().putLong("req_$pkg", t).apply()

    // OTA self-update: the checksum of the APK we are done with, when we last checked, and the
    // APK we are trying to install with the number of attempts so far.
    var otaSeenSha: String?
        get() = sp.getString("ota_seen_sha", null)
        set(v) = sp.edit().putString("ota_seen_sha", v).apply()
    var otaTrySha: String?
        get() = sp.getString("ota_try_sha", null)
        set(v) = sp.edit().putString("ota_try_sha", v).commit().let { }
    var otaTries: Int
        get() = sp.getInt("ota_tries", 0)
        set(v) = sp.edit().putInt("ota_tries", v).commit().let { }
    var otaCheckedSha: String?
        get() = sp.getString("ota_checked_sha", null)
        set(v) = sp.edit().putString("ota_checked_sha", v).apply()
    var otaCheckedAt: Long
        get() = sp.getLong("ota_checked_at", 0)
        set(v) = sp.edit().putLong("ota_checked_at", v).apply()

    // Push
    var firebaseConfig: String?
        get() = sp.getString("firebase_config", null)
        set(v) = sp.edit().putString("firebase_config", v).apply()
    var fcmToken: String?
        get() = sp.getString("fcm_token", null)
        set(v) = sp.edit().putString("fcm_token", v).apply()

    // Lost mode
    var lostMode: Boolean
        get() = sp.getBoolean("lost_mode", false)
        set(v) = sp.edit().putBoolean("lost_mode", v).commit().let { }
    var lostMessage: String?
        get() = sp.getString("lost_message", null)
        set(v) = sp.edit().putString("lost_message", v).apply()
    var lostPhone: String?
        get() = sp.getString("lost_phone", null)
        set(v) = sp.edit().putString("lost_phone", v).apply()

    val isEnrolled get() = deviceToken != null && serverUrl != null

    fun clearEnrollment() {
        sp.edit().clear().commit()
    }
}
