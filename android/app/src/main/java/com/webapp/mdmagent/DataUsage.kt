package com.webapp.mdmagent

import android.annotation.SuppressLint
import android.app.usage.NetworkStatsManager
import android.content.Context
import android.net.ConnectivityManager
import org.json.JSONArray
import org.json.JSONObject
import java.util.Calendar

/**
 * Feature 3: aggregate mobile vs Wi-Fi data totals per calendar day, device-wide.
 * This is only byte counts — how much data the phone used — never which sites or any content.
 * Uses the same one-time "Usage access" grant as app screen-time (UsageStats).
 */
object DataUsage {

    /** Per-day mobile + Wi-Fi byte totals for each of the last [days] calendar days (device-local). */
    @SuppressLint("MissingPermission")
    fun collect(context: Context, days: Int): JSONArray {
        val out = JSONArray()
        if (!UsageStats.hasAccess(context)) return out
        val nsm = context.getSystemService(Context.NETWORK_STATS_SERVICE) as? NetworkStatsManager ?: return out

        for (i in 0 until days) {
            val cal = Calendar.getInstance().apply {
                add(Calendar.DAY_OF_YEAR, -i)
                set(Calendar.HOUR_OF_DAY, 0); set(Calendar.MINUTE, 0); set(Calendar.SECOND, 0); set(Calendar.MILLISECOND, 0)
            }
            val start = cal.timeInMillis
            val end = minOf(start + 24L * 3600_000L, System.currentTimeMillis())
            if (end <= start) continue
            val day = "%04d-%02d-%02d".format(cal.get(Calendar.YEAR), cal.get(Calendar.MONTH) + 1, cal.get(Calendar.DAY_OF_MONTH))

            val mobile = bytes(nsm, ConnectivityManager.TYPE_MOBILE, start, end)
            val wifi = bytes(nsm, ConnectivityManager.TYPE_WIFI, start, end)
            if (mobile <= 0 && wifi <= 0) continue
            out.put(JSONObject().apply {
                put("day", day)
                put("mobileBytes", mobile)
                put("wifiBytes", wifi)
            })
        }
        return out
    }

    /** Total rx+tx bytes on one transport in a window. Device-wide (null subscriber id); defensive on any failure. */
    @Suppress("DEPRECATION")
    private fun bytes(nsm: NetworkStatsManager, networkType: Int, start: Long, end: Long): Long = runCatching {
        val bucket = nsm.querySummaryForDevice(networkType, null, start, end) ?: return 0
        bucket.rxBytes + bucket.txBytes
    }.getOrDefault(0)
}
