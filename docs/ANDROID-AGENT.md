# Android agent

Package name: `com.webapp.mdmagent` · Admin component: `com.webapp.mdmagent/.AdminReceiver` · Android 8.0 (API 26) and newer.

## Getting the APK

Every push that touches `android/` runs the **Android agent APK** GitHub Actions workflow. Download the `mdm-agent-apk` artifact from the run and upload it in the console under **Settings → Android agent**. The server computes the checksum the QR code needs.

### Use your own signing key (do this before enrolling real phones)

Android only installs an agent update over an existing one if both are signed with the same key. Without a key the workflow signs with a throwaway debug key, which is fine for testing only.

```bash
keytool -genkeypair -v -keystore mdm-release.jks -alias mdm -keyalg RSA -keysize 4096 -validity 10000
base64 -w0 mdm-release.jks   # copy the output
```

Add these repository secrets (GitHub → Settings → Secrets and variables → Actions):
`MDM_KEYSTORE_BASE64`, `MDM_KEYSTORE_PASSWORD`, `MDM_KEY_ALIAS`, `MDM_KEY_PASSWORD`. Keep the `.jks` file safe; losing it means re-enrolling every phone to update the agent.

### Build locally

Needs Android Studio or the Android SDK with JDK 17: `cd android && ./gradlew assembleRelease`.

## Enrolling a phone (QR code)

> Android 15 blocks this on some phones, including the Motorola moto g45. The USB script in
> [ENROLL-ADB.md](ENROLL-ADB.md) works on all of them and is the recommended way.

1. Factory reset the phone.
2. On the first Welcome screen, tap the same spot **6 times**. A QR reader opens (Android 8–9 first downloads one, so connect to Wi‑Fi when asked).
3. Scan the QR code from **Enrollment → Show QR**.
4. The phone connects to Wi‑Fi (if the QR includes it), downloads the agent, makes it Device Owner and finishes setup.
5. The phone appears in **Devices** within a minute.

## Enrolling a test phone without a factory reset

Only works when the phone has **no accounts** (remove Google accounts first) and you have adb:

```bash
adb install mdm-agent.apk
adb shell dpm set-device-owner com.webapp.mdmagent/.AdminReceiver
```

Open **Device Management** on the phone and enter the server URL and the enrollment code shown under the QR.

## Removing management

- **Remove management** (console) lifts all restrictions and drops Device Owner; data stays. The phone must be factory reset to enroll again.
- **Factory reset** (console) erases the phone.
- Test phones: `adb shell dpm remove-active-admin` does **not** work for device owners; use one of the above.

## What the agent does

| Area | Implementation |
|---|---|
| Check-in | Foreground service polls `/api/agent/checkin` (interval from policy); WorkManager every 15 min restarts it if killed; starts on boot. After a restart it also checks in before the first unlock, with a reduced set of commands: sync, lock, reboot, wipe, retire, passcode reset, ring, locate, message and lost mode. The rest runs after the unlock. |
| Push | Firebase Cloud Messaging, configured at runtime from the server (no `google-services.json` in the APK). A push only triggers a check-in. |
| Lost mode | Full-screen message pinned with lock task mode, status bar off, location on every check-in (at most every 60 s). |
| Security signals | Root/tamper heuristics (su binaries, Magisk/SuperSU apps, test-keys or debuggable builds) and a SIM fingerprint, reported each check-in. |
| Policies | `DevicePolicyManager`: password complexity, max failed attempts, auto-lock, camera, screen capture, status bar, user restrictions, system update policy, lock screen info, hidden apps, Wi‑Fi networks, location on. Re-applied every 30 min. |
| Commands | lost mode on/off, lock, reboot, wipe, passcode reset (escrow token), ring (alarm stream at max volume), locate, message (notification), silent install/uninstall (PackageInstaller), hide/unhide, clear data, kiosk on/off, transparent remote screen view (user-approved, with the system recording indicator), retire. |
| Usage & health | Per-app foreground-time stats (one-time "Usage access" grant) and a battery health/temperature trend, reported on check-in. |
| Certificates & VPN | Installs CA certificates and sets an always-on VPN from the policy. |
| Kiosk | Lock task mode with the agent as persistent home activity that relaunches the kiosk app. |
| Updates | Upload a newer, same-key agent APK under **Settings → Android agent**. Every enrolled phone installs it by itself, within about 2 hours, and retries a failed install up to 5 times. Test it on one phone first: add the APK to the **app catalog** as `com.webapp.mdmagent` and use **Install app** on that phone. |

Passcode reset needs the user to unlock the phone once after a passcode is first set (Android's reset-token rule).
