package com.webapp.mdmagent

import org.json.JSONObject
import java.util.Calendar

/**
 * Feature 11: working hours. When a policy sets working hours, the agent only reports its location
 * during those hours, so staff are not tracked on their own time. On-demand Locate and lost mode are
 * unaffected — this gates periodic reporting only.
 */
object WorkingHours {
    /**
     * True when periodic location is allowed right now: either the policy has no working hours, or the
     * device's local time falls inside them. [policy] is the policy settings object (may be null).
     */
    fun active(policy: JSONObject?): Boolean {
        if (policy == null) return true
        if (!policy.optBoolean("workingHoursEnabled", false)) return true
        val start = policy.optInt("workingHoursStart", 540)
        val end = policy.optInt("workingHoursEnd", 1080)
        val days = policy.optJSONArray("workingDays")
        val now = Calendar.getInstance()
        // Calendar.DAY_OF_WEEK: Sunday = 1 … Saturday = 7. Our policy uses 0 = Sunday … 6 = Saturday.
        val today = now.get(Calendar.DAY_OF_WEEK) - 1
        val dayAllowed = if (days == null || days.length() == 0) true
            else (0 until days.length()).any { days.optInt(it, -1) == today }
        if (!dayAllowed) return false
        val minutes = now.get(Calendar.HOUR_OF_DAY) * 60 + now.get(Calendar.MINUTE)
        // A window that wraps past midnight (end <= start) is treated as inclusive of the overnight span.
        return if (end > start) minutes in start until end else (minutes >= start || minutes < end)
    }
}
