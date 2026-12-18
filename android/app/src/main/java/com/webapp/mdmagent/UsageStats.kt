package com.webapp.mdmagent

import android.app.AppOpsManager
import android.app.usage.UsageStatsManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Process
import org.json.JSONArray
import org.json.JSONObject
import java.util.Calendar

/**
 * Collects aggregate per-app foreground time from Android's UsageStatsManager.
 * This is screen-time only — how long each app was in the foreground — never any message
 * content or keystrokes. Requires the one-time "Usage access" grant for the agent.
 */
object UsageStats {

    /** Whether the agent currently holds Usage access (PACKAGE_USAGE_STATS / OPSTR_GET_USAGE_STATS). */
    fun hasAccess(context: Context): Boolean = try {
        val ops = context.getSystemService(AppOpsManager::class.java)
        val mode = if (Build.VERSION.SDK_INT >= 29)
            ops.unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), context.packageName)
        else
            @Suppress("DEPRECATION") ops.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), context.packageName)
        mode == AppOpsManager.MODE_ALLOWED
    } catch (e: Exception) { false }

    /** Per-app foreground totals for each of the last [days] calendar days (device-local). */
    fun collect(context: Context, days: Int): JSONArray {
        val out = JSONArray()
        if (!hasAccess(context)) return out
        val usm = context.getSystemService(Context.USAGE_STATS_SERVICE) as? UsageStatsManager ?: return out
        val pm = context.packageManager
        val labels = HashMap<String, String?>()

        for (i in 0 until days) {
            val cal = Calendar.getInstance().apply {
                add(Calendar.DAY_OF_YEAR, -i)
                set(Calendar.HOUR_OF_DAY, 0); set(Calendar.MINUTE, 0); set(Calendar.SECOND, 0); set(Calendar.MILLISECOND, 0)
            }
            val start = cal.timeInMillis
            val end = minOf(start + 24L * 3600_000L, System.currentTimeMillis())
            if (end <= start) continue
            val day = "%04d-%02d-%02d".format(cal.get(Calendar.YEAR), cal.get(Calendar.MONTH) + 1, cal.get(Calendar.DAY_OF_MONTH))

            // Several UsageStats rows can exist per package in a range; sum foreground time per package.
            val fg = HashMap<String, Long>()
            val last = HashMap<String, Long>()
            val stats = runCatching { usm.queryUsageStats(UsageStatsManager.INTERVAL_DAILY, start, end) }.getOrNull() ?: continue
            for (s in stats) {
                val ms = s.totalTimeInForeground
                if (ms <= 0) continue
                fg[s.packageName] = (fg[s.packageName] ?: 0) + ms
                if (s.lastTimeUsed > (last[s.packageName] ?: 0)) last[s.packageName] = s.lastTimeUsed
            }
            for ((pkg, ms) in fg) {
                val seconds = ms / 1000
                if (seconds < 1) continue
                val label = labels.getOrPut(pkg) {
                    runCatching { pm.getApplicationLabel(pm.getApplicationInfo(pkg, 0)).toString() }.getOrNull()
                }
                out.put(JSONObject().apply {
                    put("day", day)
                    put("packageName", pkg)
                    put("label", label ?: JSONObject.NULL)
                    put("foregroundSeconds", seconds)
                    (last[pkg])?.let { if (it > 0) put("lastUsedMillis", it) }
                })
            }
        }
        return out
    }
}
