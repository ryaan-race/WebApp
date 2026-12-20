# Enroll a device owner via ADB (USB)

Use this when QR provisioning fails at the end of setup (e.g. **"Something went
wrong" / "Couldn't set up your device"** on some Android 14/15 OEM builds that
block unverified custom device-owner apps). ADB sets the device owner directly
and bypasses the provisioning verification entirely. The agent already includes a
manual-enrollment screen, so **no special APK build is required**.

Result: the phone becomes a fully-managed **device owner** and enrolls into the
console, exactly like the QR path would have produced.

## Fast path: one-click script (Windows)

`deploy/enroll-device.ps1` does the whole ADB sequence (install → set device
owner → push the server URL + token so the agent enrolls itself). No typing on
the phone.

1. Prepare the phone (factory reset, **no Google account**, finish setup,
   enable **USB debugging**), plug it in and approve the USB-debugging prompt.
2. Put `mdm-agent.apk` and `enroll-device.ps1` in your platform-tools folder.
3. Create a **fresh enrollment token** in the console (Enrollment → create token).
4. Run:

   ```powershell
   .\enroll-device.ps1 -Token <TOKEN>
   ```

   (Server defaults to `https://mdm.primefixel.com`; override with `-Server`.)

The device appears under **Devices** within a minute. If anything fails the
script stops and prints why. The manual steps below are the same process by hand.

## Prerequisites

- The phone, **factory reset**, with **no accounts added** (do not sign into
  Google during setup). `dpm set-device-owner` refuses if any account exists.
- **USB debugging** enabled on the phone.
- A Windows/macOS/Linux computer with **adb** (Google SDK Platform-Tools).
- The agent APK (`mdm-agent.apk`, from the "Android agent APK" CI artifact).

## Steps

### 1. Prepare the phone
1. Factory reset → during setup, **skip Google sign-in** → reach the home screen.
2. Enable developer mode: **Settings → About phone → tap "Build number" 7×**.
3. **Settings → System → Developer options → enable "USB debugging"**.

### 2. Install adb
- Download **SDK Platform-Tools**: https://developer.android.com/tools/releases/platform-tools
- Unzip (e.g. `C:\platform-tools`) and put `mdm-agent.apk` in the same folder.
- Open a terminal in that folder.

### 3. Connect
- Plug in the phone over USB, set USB mode to **File transfer**, tap **Allow** on
  the "Allow USB debugging?" prompt.
- `adb devices` → the device should be listed as `device`.
  - Empty list on Windows → install the OEM USB driver (e.g. Motorola) and replug.

### 4. Install the agent and set it as device owner
First install the APK (it must be in the current folder, or give a full path) and
confirm it is present — if the package isn't installed, `set-device-owner` fails
with `Invalid component ... for device owner`:
```
adb install -r mdm-agent.apk
adb shell pm list packages | findstr webapp   (should print package:com.webapp.mdmagent)
```
Confirm there are no accounts (must be 0):
```
adb shell dumpsys account | findstr Accounts:
```
Then set the device owner:
```
adb shell dpm set-device-owner com.webapp.mdmagent/.AdminReceiver
```
Expected: `Success: Device owner set to package com.webapp.mdmagent`.

**If it fails with `Invalid component ... for device owner` even though the app is
installed and there are no accounts**, the device has already finished setup
(`dumpsys device_policy` shows `Device provisioned: true`). Clear the provisioned
flags, set the owner, then restore the flags:
```
adb shell settings put global device_provisioned 0
adb shell settings put secure user_setup_complete 0
adb shell dpm set-device-owner com.webapp.mdmagent/.AdminReceiver
adb shell settings put global device_provisioned 1
adb shell settings put secure user_setup_complete 1
```
- `Not allowed to set the device owner because there are already some accounts` →
  remove every account (Settings → Passwords & accounts) or factory reset again,
  then retry. No account may be present.

### 5. Enroll to the server
1. Console → **Enrollment** → create a token → copy its **code** (the `token`).
2. On the phone open the **Device Management** app → it shows *managed, not
   enrolled* → enter:
   - **Server URL:** your console base URL (e.g. `https://mdm.primefixel.com`)
   - **Enrollment code:** the token
   → tap **Enroll**.
3. The device appears in the console **Devices** list and begins checking in.

## Removing management (for a test device)
```
adb shell dpm remove-active-admin com.webapp.mdmagent/.AdminReceiver
```
(or factory reset). On a true device owner, `remove-active-admin` works only while
testing; a production device owner is removed by the console "retire"/erase action
or a factory reset.

## Notes
- This is the standard method for test devices and single-device setups. For
  fleet zero-touch enrollment without USB, a QR/zero-touch path with a Google-
  verified EMM is required; the custom-DPC QR path is unreliable on some Android
  14/15+ OEM builds.
