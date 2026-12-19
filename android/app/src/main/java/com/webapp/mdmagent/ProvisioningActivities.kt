package com.webapp.mdmagent

import android.app.Activity
import android.app.admin.DevicePolicyManager
import android.content.Intent
import android.os.Bundle
import android.os.PersistableBundle

/** Android 10+: the setup wizard asks which mode to provision. We always want a fully managed device. */
class ProvisioningModeActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        @Suppress("DEPRECATION")
        val extras = intent.getParcelableExtra<PersistableBundle>(DevicePolicyManager.EXTRA_PROVISIONING_ADMIN_EXTRAS_BUNDLE)
        Provisioning.saveExtras(this, extras)
        Provisioning.beacon(this, "mode")
        // We want a fully managed device, but we must return a mode the system offered us
        // (EXTRA_PROVISIONING_ALLOWED_PROVISIONING_MODES). Returning a mode that isn't allowed
        // makes the wizard fail with "Something went wrong".
        @Suppress("DEPRECATION")
        val allowed = intent.getIntegerArrayListExtra(
            DevicePolicyManager.EXTRA_PROVISIONING_ALLOWED_PROVISIONING_MODES
        )
        val mode = when {
            allowed == null || allowed.isEmpty() ||
                allowed.contains(DevicePolicyManager.PROVISIONING_MODE_FULLY_MANAGED_DEVICE) ->
                DevicePolicyManager.PROVISIONING_MODE_FULLY_MANAGED_DEVICE
            else -> allowed.first()
        }
        val result = Intent().putExtra(DevicePolicyManager.EXTRA_PROVISIONING_MODE, mode)
        extras?.let { result.putExtra(DevicePolicyManager.EXTRA_PROVISIONING_ADMIN_EXTRAS_BUNDLE, it) }
        setResult(RESULT_OK, result)
        finish()
    }
}

/**
 * Android 10+: runs at the end of setup, after we became device owner.
 * We save the server details and let the service enroll in the background, so setup never gets stuck on the network.
 */
class PolicyComplianceActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        @Suppress("DEPRECATION")
        val extras = intent.getParcelableExtra<PersistableBundle>(DevicePolicyManager.EXTRA_PROVISIONING_ADMIN_EXTRAS_BUNDLE)
        Provisioning.saveExtras(this, extras)
        // Keep this activity absolutely minimal — just tell the wizard we're satisfied and finish.
        // All enrollment work happens from AdminReceiver.onProfileProvisioningComplete/onEnabled,
        // which fire after this returns, so nothing heavy runs on the setup-wizard's critical path.
        setResult(RESULT_OK)
        finish()
    }
}
