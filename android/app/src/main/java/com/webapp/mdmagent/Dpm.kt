package com.webapp.mdmagent

import android.app.admin.DevicePolicyManager
import android.content.ComponentName
import android.content.Context

object Dpm {
    fun get(context: Context): DevicePolicyManager = context.getSystemService(DevicePolicyManager::class.java)
    fun admin(context: Context) = ComponentName(context, AdminReceiver::class.java)
    fun isDeviceOwner(context: Context) = get(context).isDeviceOwnerApp(context.packageName)
}
