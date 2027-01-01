# Enroll a device owner via ADB (USB)

Use this when QR provisioning fails at the end of setup (e.g. **"Something went
wrong" / "Couldn't set up your device"** on some Android 14/15 OEM builds that
block unverified custom device-owner apps). ADB sets the device owner directly
and bypasses the provisioning verification entirely. The agent already includes a
manual-enrollment screen, so **no special APK build is required**.

Result: the phone becomes a fully-managed **device owner** and enrolls into the
console, exactly like the QR path would have produced.

## Easiest: the Windows tool

In the console, open **Enrollment** and press **Download Windows tool**. Double-click
`Enroll phones.cmd` on a Windows 10 or 11 PC and plug in the phone. The file holds the
server address and an enrollment code, gets adb (from Google) and the agent APK (from your
server) by itself, and enrolls one phone after another. The phone still has to be factory
reset without a Google account, with USB debugging on.

Source: `deploy/enroll-phones.cmd`. Tests: `python deploy/tests/test_enroll_phones.py`.

## Other way: PowerShell script (Windows)

`deploy/enroll-device.ps1` does the whole ADB sequence (install → set device
owner → push the server URL + token so the agent enrolls itself). No typing on
the phone. It also
re-enrolls a phone that lost Device Owner.

**Onboard a new device in 5 steps:**

1. On the phone: factory reset → **skip the Google sign-in** → finish setup.
   Enable **USB debugging** (Settings → About phone → tap *Build number* 7×, then
   Settings → System → Developer options → USB debugging). Plug it into the PC
   and approve the **Allow USB debugging** prompt.
   - Re-enrolling an in-use phone instead of a fresh one? Just remove **all
     accounts** first (Settings → Passwords & accounts) — Device Owner needs zero.
2. In the console: **Enrollment → create token**, copy the code.
3. Open **PowerShell in your `platform-tools` folder** (where `adb.exe` lives) and
   download the APK + script into it:

   ```powershell
   # mdm-agent.apk: download from the "Android agent APK" CI run and save here, then:
   Invoke-WebRequest -Uri "https://raw.githubusercontent.com/ryaan-race/WebApp/claude/project-thread-5dggm7/deploy/enroll-device.ps1" -OutFile "enroll-device.ps1"
   ```
4. Run it (the `-ExecutionPolicy Bypass` runs just this one script without
   changing any Windows setting):

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\enroll-device.ps1 -Token "<TOKEN>"
   ```

   Server defaults to `https://mdm.primefixel.com`; override with `-Server`. The
   script prints 6 steps and stops with a reason if any fails (e.g. no device,
   accounts present, expired token).
5. The device shows **managed** on the phone and appears under **Devices** in the
   console within a minute.

> A token works for any number of phones until it expires, reaches its device limit or
> is revoked. If it is refused, create a fresh one and re-run. The manual steps below do the same by hand.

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
