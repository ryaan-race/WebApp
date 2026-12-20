<#
.SYNOPSIS
    One-click ADB device-owner enrollment for the MDM agent (Windows + PowerShell).

.DESCRIPTION
    Installs the agent APK, makes it the Android Device Owner, and pushes the server
    URL + enrollment token to it so the device enrolls itself. No typing on the phone.

    Prerequisites on the PHONE (do these once, by hand):
      1. Factory reset the phone. On the welcome screen, do NOT sign in to any Google account.
      2. Finish the setup wizard (skip Google sign-in). A Device Owner needs ZERO accounts.
      3. Enable Developer options (Settings > About phone > tap "Build number" 7 times)
         and turn on "USB debugging".
      4. Plug the phone into this PC with USB and approve the "Allow USB debugging" prompt.

    Prerequisites on this PC:
      - Android platform-tools (adb) on PATH, or run this script from the platform-tools folder.
      - The agent APK file (default name mdm-agent.apk) in the current folder, or pass -Apk.

.PARAMETER Token
    The enrollment token/code. Generate a FRESH one in the console:
      Enrollment > create token. Tokens are single-use and expire.

.PARAMETER Server
    MDM server base URL. Defaults to https://mdm.primefixel.com

.PARAMETER Apk
    Path to the agent APK. Defaults to .\mdm-agent.apk

.PARAMETER Adb
    Path to adb. Defaults to "adb" (must be on PATH).

.EXAMPLE
    .\enroll-device.ps1 -Token 7K3QF9WX
    .\enroll-device.ps1 -Token 7K3QF9WX -Server https://mdm.primefixel.com -Apk .\mdm-agent.apk
#>
param(
    [Parameter(Mandatory = $true)] [string] $Token,
    [string] $Server = "https://mdm.primefixel.com",
    [string] $Apk    = ".\mdm-agent.apk",
    [string] $Adb    = "adb"
)

$ErrorActionPreference = "Stop"
$pkg       = "com.webapp.mdmagent"
$component = "$pkg/.AdminReceiver"

function Adb { & $Adb @args }
function Fail($msg) { Write-Host "`n[FAILED] $msg" -ForegroundColor Red; exit 1 }

Write-Host "MDM one-click enrollment" -ForegroundColor Cyan
Write-Host "  server : $Server"
Write-Host "  apk    : $Apk`n"

# 1. One device connected and authorized?
$devices = (Adb devices) | Select-String -Pattern "\tdevice$"
if (-not $devices) {
    Fail "No authorized device. Check the USB cable, approve the 'Allow USB debugging' prompt on the phone, and run '$Adb devices'."
}
if ($devices.Count -gt 1) {
    Fail "More than one device connected. Unplug the others and run again."
}
Write-Host "[1/6] Device connected." -ForegroundColor Green

# 2. Install the APK.
if (-not (Test-Path $Apk)) { Fail "APK not found at '$Apk'. Download it from CI (artifact mdm-agent-apk) and put it here, or pass -Apk." }
Write-Host "[2/6] Installing agent..."
$out = Adb install -r "$Apk" 2>&1 | Out-String
if ($out -notmatch "Success") { Fail "Install did not report Success:`n$out" }
$listed = (Adb shell pm list packages) | Select-String -SimpleMatch $pkg
if (-not $listed) { Fail "Package $pkg not present after install." }
Write-Host "[2/6] Agent installed." -ForegroundColor Green

# 3. No accounts on the device (Device Owner requires zero).
$accts = (Adb shell dumpsys account) | Select-String "Accounts:\s*(\d+)"
if ($accts -and [int]$accts.Matches[0].Groups[1].Value -gt 0) {
    Fail "The device has Google/other accounts. Remove ALL accounts (or factory reset without signing in) and run again."
}
Write-Host "[3/6] No accounts on device." -ForegroundColor Green

# 4. Clear the provisioned flags so set-device-owner is allowed on an already-set-up phone,
#    set the device owner, then restore the flags.
Write-Host "[4/6] Setting device owner..."
Adb shell settings put global device_provisioned 0   | Out-Null
Adb shell settings put secure user_setup_complete 0  | Out-Null
$set = Adb shell dpm set-device-owner "$component" 2>&1 | Out-String
Adb shell settings put global device_provisioned 1   | Out-Null
Adb shell settings put secure user_setup_complete 1  | Out-Null
if ($set -notmatch "Success") {
    Fail "set-device-owner did not report Success:`n$set`nUsually means an account is present or a profile/device owner already exists."
}
Write-Host "[4/6] Device owner set." -ForegroundColor Green

# 5. Push server URL + token to the agent (ConfigReceiver), which enrolls itself.
Write-Host "[5/6] Sending server + token to the agent..."
Adb shell am broadcast -a com.webapp.mdmagent.CONFIGURE -n "$pkg/.ConfigReceiver" --es server_url "$Server" --es enrollment_token "$Token" | Out-Null
Write-Host "[5/6] Configuration sent." -ForegroundColor Green

# 6. Done.
Write-Host "`n[6/6] Enrollment triggered." -ForegroundColor Green
Write-Host "The device will check in and appear under Devices in the console within a minute." -ForegroundColor Cyan
Write-Host "If it does not, open the 'Device Management' app on the phone and confirm it shows Connected."
