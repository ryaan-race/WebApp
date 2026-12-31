package com.webapp.mdmagent

import android.app.Activity
import android.app.AlertDialog
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Bundle
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.text.DateFormat
import java.util.Date

/**
 * The screen users see when they open "Device Management": who manages the phone, what is collected,
 * and the connection state. Also offers manual enrollment for test phones made device owner with adb.
 */
class MainActivity : Activity() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private lateinit var root: LinearLayout
    private var unlocked = false
    private val listener: () -> Unit = { runOnUiThread { render() } }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(28), dp(20), dp(28)) }
        setContentView(ScrollView(this).apply { addView(root) })
    }

    override fun onResume() {
        super.onResume()
        Agent.listeners += listener
        render()
    }

    override fun onPause() {
        Agent.listeners -= listener
        typedPin = ""
        unlocked = false   // re-prompt for the PIN each time the screen is reopened
        super.onPause()
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    private fun render() {
        root.removeAllViews()
        val prefs = Prefs(this)
        val owner = Dpm.isDeviceOwner(this)

        root.addView(text("Prime Shield", 24f, bold = true))
        val org = prefs.organizationName
        root.addView(text(if (owner) "This device is managed by ${org ?: "your organization"}." else "This device is not managed.", 16f).apply { setPadding(0, dp(6), 0, dp(16)) })

        if (!owner) {
            card(
                "Not set up",
                "To manage this phone, factory reset it and scan your organization's enrollment QR code on the Welcome screen.\n\n" +
                    "For testing, an administrator can run:\nadb shell dpm set-device-owner $packageName/.AdminReceiver"
            )
            return
        }

        if (!prefs.isEnrolled) {
            renderEnrollForm(prefs)
            return
        }

        // Admin-set PIN: the holder must enter it to see the management controls.
        val passcode = agentPasscode(prefs)
        if (passcode != null && !unlocked) {
            // Asking for help must never need the admin's PIN.
            addSosButton()
            addHelpButton()
            renderLock(passcode)
            return
        }

        val status = when {
            prefs.rejected -> "Removed from the management console"
            prefs.lastError != null -> "Can't reach the server: ${prefs.lastError}"
            else -> "Connected"
        }
        val last = if (prefs.lastCheckIn > 0) DateFormat.getDateTimeInstance().format(Date(prefs.lastCheckIn)) else "never"
        card("Status", "$status\nLast contact: $last\nDevice name: ${prefs.deviceName ?: "—"}\nServer: ${prefs.serverUrl}")
        addSosButton()
        addHelpButton()
        prefs.policyError?.let { card("Policy notes", it) }
        prefs.kioskActive?.let { card("Kiosk mode", "Locked to $it") }
        if (!BatteryOpt.isExempt(this)) {
            card("Keep the agent running", "To stay connected while the screen is off, allow this app to run in the background. Without it, the phone may show as offline when idle.")
            root.addView(Button(this).apply {
                text = "Allow background"
                setOnClickListener { BatteryOpt.request(this@MainActivity) }
            })
        }
        card("Instant commands", if (prefs.fcmToken != null) "On (push notifications)" else "Off: checks in every ${prefs.checkInIntervalSeconds} s")
        card(
            "What your organization can see and do",
            "• Device model, serial number, Android version and battery\n" +
                "• SIM card and network, including the Wi-Fi name\n" +
                "• Installed apps, and how long each app is used per day\n" +
                "• How much mobile and Wi-Fi data this phone uses per day (totals only)\n" +
                "• Location: regularly if the policy turns it on, and whenever IT looks up this phone or marks it as lost\n" +
                "• Your screen, only after you approve Android's prompt each time\n" +
                "• Lock, ring, reset the passcode or erase this device\n" +
                "• Install, hide or remove apps, add work contacts and set restrictions\n\n" +
                "It cannot read your messages, photos, or browsing history, and it never reads your own contacts."
        )
        root.addView(Button(this).apply {
            text = "Sync now"
            setOnClickListener {
                isEnabled = false; text = "Syncing…"
                scope.launch {
                    withContext(Dispatchers.IO) { Agent.checkIn(applicationContext) }
                    render()
                }
            }
        })
    }

    /** Feature 14: a prominent SOS button. Two taps (to avoid accidents) send location to IT. */
    // Kept outside the button: this screen is redrawn after every check-in, which replaces the button.
    private enum class SosState(val label: String) {
        READY("SOS — send my location to IT"),
        ARMED("Tap again to confirm SOS"),
        SENDING("Sending…"),
        SENT("SOS sent — IT has been alerted"),
        FAILED("Couldn't send. Check the connection and retry.")
    }
    private var sosState = SosState.READY
    private var sosButton: Button? = null
    private val sosReset = Runnable { showSos(SosState.READY) }

    private fun showSos(state: SosState, resetAfterMs: Long = 0) {
        sosState = state
        sosButton?.apply { text = state.label; isEnabled = state != SosState.SENDING }
        root.removeCallbacks(sosReset)
        if (resetAfterMs > 0) root.postDelayed(sosReset, resetAfterMs)
    }

    private fun addSosButton() {
        val btn = Button(this).apply {
            text = sosState.label
            isEnabled = sosState != SosState.SENDING
            setTextColor(Color.WHITE)
            background = GradientDrawable().apply { cornerRadius = dp(12).toFloat(); setColor(Color.rgb(200, 44, 44)) }
            setPadding(dp(16), dp(18), dp(16), dp(18))
            layoutParams = LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = dp(12) }
        }
        val hint = text("Press twice. This alerts IT and shares where this phone is now. It never locks or wipes the phone.", 13f)
            .apply { setTextColor(Color.rgb(71, 84, 103)); setPadding(dp(4), 0, dp(4), dp(12)) }
        btn.setOnClickListener {
            if (sosState != SosState.ARMED) {
                showSos(SosState.ARMED, 5000)
                return@setOnClickListener
            }
            showSos(SosState.SENDING)
            scope.launch {
                val ok = withContext(Dispatchers.IO) { Sos.send(applicationContext, null) }
                showSos(if (ok) SosState.SENT else SosState.FAILED, 8000)
            }
        }
        sosButton = btn
        root.addView(btn)
        root.addView(hint)
    }

    /** Feature 6: a calm "Request help" button. The user picks a reason and adds an optional note; IT is notified. */
    private val helpReasons = arrayOf(
        "A problem with an app", "Phone is slow or won't work", "Need an app installed",
        "Network or Wi-Fi problem", "Lost or damaged phone", "Something else"
    )
    private fun addHelpButton() {
        root.addView(Button(this).apply {
            text = "Request help from IT"
            setOnClickListener { showHelpDialog() }
            layoutParams = LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = dp(12) }
        })
    }

    private fun showHelpDialog() {
        var chosen = helpReasons[0]
        val note = EditText(this).apply {
            hint = "Add a note (optional)"
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE
            setPadding(dp(12), dp(10), dp(12), dp(10))
        }
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(8), dp(20), 0); addView(note)
        }
        AlertDialog.Builder(this)
            .setTitle("What do you need help with?")
            .setSingleChoiceItems(helpReasons, 0) { _, which -> chosen = helpReasons[which] }
            .setView(box)
            .setPositiveButton("Send") { _, _ ->
                scope.launch {
                    val ok = withContext(Dispatchers.IO) { HelpRequest.send(applicationContext, chosen, note.text?.toString()) }
                    toast(if (ok) "Help request sent — IT has been notified" else "Couldn't send. Check the connection and try again.")
                }
            }
            .setNegativeButton("Cancel", null)
            .show()
    }

    private fun toast(msg: String) = android.widget.Toast.makeText(this, msg, android.widget.Toast.LENGTH_LONG).show()

    private fun agentPasscode(prefs: Prefs): String? {
        val json = prefs.policyJson ?: return null
        val value = runCatching {
            // A policy saved by an older version of this app can still hold an empty (null) PIN.
            JSONObject(json).let { if (it.isNull("agentPasscode")) null else it.optString("agentPasscode") }
        }.getOrNull()
        return if (value.isNullOrBlank()) null else value
    }

    private var typedPin = ""

    private fun renderLock(passcode: String) {
        card("Protected", "Enter the PIN set by your organization to open the management screen.")
        val pin = EditText(this).apply {
            hint = "PIN"
            inputType = InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_VARIATION_PASSWORD
            // The screen is redrawn after each check-in; keep what was typed so far.
            if (typedPin.isNotEmpty()) { setText(typedPin); setSelection(typedPin.length); requestFocus() }
            addTextChangedListener(object : android.text.TextWatcher {
                override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) {}
                override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) {}
                override fun afterTextChanged(s: android.text.Editable?) { typedPin = s?.toString() ?: "" }
            })
        }
        val error = text("", 14f).apply { setTextColor(Color.rgb(192, 54, 44)) }
        val button = Button(this).apply { text = "Unlock" }
        button.setOnClickListener {
            if (pin.text.toString() == passcode) { unlocked = true; typedPin = ""; render() }
            else { error.text = "Wrong PIN."; pin.setText("") }
        }
        listOf(pin, error, button).forEach { root.addView(it) }
    }

    private fun renderEnrollForm(prefs: Prefs) {
        card("Finish enrollment", prefs.lastError ?: "Enter the server address and enrollment code from the management console.")
        val url = EditText(this).apply {
            hint = "Server URL, e.g. https://mdm.company.com"
            setText(prefs.serverUrl ?: "")
            inputType = InputType.TYPE_TEXT_VARIATION_URI
        }
        val code = EditText(this).apply { hint = "Enrollment code"; setText(prefs.enrollmentToken ?: "") }
        val error = text("", 14f).apply { setTextColor(Color.rgb(192, 54, 44)) }
        val button = Button(this).apply { text = "Enroll" }
        button.setOnClickListener {
            val u = url.text.toString().trim()
            val c = code.text.toString().trim()
            if (!u.startsWith("http") || c.isEmpty()) { error.text = "Enter both the server URL and the code."; return@setOnClickListener }
            button.isEnabled = false; button.text = "Enrolling…"; error.text = ""
            scope.launch {
                try {
                    withContext(Dispatchers.IO) { Agent.enroll(applicationContext, u, c) }
                    MdmService.start(applicationContext)
                    MdmService.syncSoon(applicationContext)
                    render()
                } catch (e: Exception) {
                    error.text = e.message ?: "Enrollment failed"
                    button.isEnabled = true; button.text = "Enroll"
                }
            }
        }
        listOf(url, code, error, button).forEach { root.addView(it) }
    }

    private fun card(title: String, body: String) {
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(16), dp(14), dp(16), dp(14))
            background = GradientDrawable().apply { cornerRadius = dp(12).toFloat(); setColor(Color.rgb(243, 245, 248)) }
            layoutParams = LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = dp(12) }
        }
        box.addView(text(title, 15f, bold = true))
        box.addView(text(body, 14f).apply { setPadding(0, dp(6), 0, 0); setTextColor(Color.rgb(71, 84, 103)) })
        root.addView(box)
    }

    private fun text(s: String, size: Float, bold: Boolean = false) = TextView(this).apply {
        text = s
        textSize = size
        setTextColor(Color.rgb(28, 36, 48))
        if (bold) typeface = Typeface.DEFAULT_BOLD
        gravity = Gravity.START
        textAlignment = View.TEXT_ALIGNMENT_VIEW_START
    }

    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
}
