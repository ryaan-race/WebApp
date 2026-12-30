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
      - Android platform-tools (adb). Run this script from the platform-tools folder, or pass -Adb.
      - The agent APK file (default name mdm-agent.apk) in the current folder, or pass -Apk.

.PARAMETER Token
    The enrollment token/code. Generate a FRESH one in the console:
      Enrollment > create token. A token works until it expires or reaches its device limit.

.PARAMETER Server
    MDM server base URL. Defaults to https://mdm.primefixel.com

.PARAMETER Apk
    Path to the agent APK. Defaults to .\mdm-agent.apk

.PARAMETER Adb
    Path to adb.exe. Defaults to adb.exe in the script's folder, else adb on PATH.

.EXAMPLE
    .\enroll-device.ps1 -Token 7K3QF9WX
    .\enroll-device.ps1 -Token 7K3QF9WX -Server https://mdm.primefixel.com -Apk .\mdm-agent.apk
#>
param(
    [Parameter(Mandatory = $true)] [string] $Token,
    [string] $Server = "https://mdm.primefixel.com",
    [string] $Apk    = ".\mdm-agent.apk",
    [string] $Adb    = ""
)

$ErrorActionPreference = "Stop"
$pkg       = "com.webapp.mdmagent"
$component = "$pkg/.AdminReceiver"

# Resolve adb.exe: explicit -Adb, else alongside this script, else on PATH.
if ([string]::IsNullOrWhiteSpace($Adb)) {
    $local = Join-Path $PSScriptRoot "adb.exe"
    if (Test-Path $local) { $AdbExe = $local } else { $AdbExe = "adb.exe" }
} else {
    $AdbExe = $Adb
}

# Windows PowerShell turns anything adb writes to stderr into a script-stopping error while
# $ErrorActionPreference is "Stop". Collect it as plain text instead, so every step can report it.
function Invoke-Adb {
    $ErrorActionPreference = "Continue"
    & $AdbExe @args 2>&1 | ForEach-Object { "$_" }
}
function Fail($msg) { Write-Host "`n[FAILED] $msg" -ForegroundColor Red; exit 1 }

Write-Host "MDM one-click enrollment" -ForegroundColor Cyan
Write-Host "  server : $Server"
Write-Host "  apk    : $Apk"
Write-Host "  adb    : $AdbExe`n"

# 1. One device connected and authorized?
$devices = (Invoke-Adb devices) | Select-String -Pattern "\tdevice$"
if (-not $devices) {
    Fail "No authorized device. Check the USB cable, approve the 'Allow USB debugging' prompt on the phone, then run '.\adb devices'."
}
if (@($devices).Count -gt 1) {
    Fail "More than one device connected. Unplug the others and run again."
}
Write-Host "[1/6] Device connected." -ForegroundColor Green

# 2. Install the APK.
if (-not (Test-Path $Apk)) { Fail "APK not found at '$Apk'. Download it from CI (artifact mdm-agent-apk) and put it here, or pass -Apk." }
Write-Host "[2/6] Installing agent..."
$out = (Invoke-Adb install -r "$Apk") | Out-String
if ($out -notmatch "Success") { Fail "Install did not report Success:`n$out" }
$listed = (Invoke-Adb shell pm list packages) | Select-String -SimpleMatch $pkg
if (-not $listed) { Fail "Package $pkg not present after install." }
Write-Host "[2/6] Agent installed." -ForegroundColor Green

# 3. No accounts on the device (Device Owner requires zero).
$acctLine = (Invoke-Adb shell dumpsys account) | Select-String "Accounts:\s*(\d+)" | Select-Object -First 1
if ($acctLine -and [int]$acctLine.Matches[0].Groups[1].Value -gt 0) {
    Fail "The device has Google/other accounts. Remove ALL accounts (Settings > Passwords & accounts), or factory reset without signing in, then run again."
}
Write-Host "[3/6] No accounts on device." -ForegroundColor Green

# 4. Clear the provisioned flags so set-device-owner is allowed on an already-set-up phone,
#    set the device owner, then restore the flags.
Write-Host "[4/6] Setting device owner..."
$set = ""
try {
    Invoke-Adb shell settings put global device_provisioned 0   | Out-Null
    Invoke-Adb shell settings put secure user_setup_complete 0  | Out-Null
    $set = (Invoke-Adb shell dpm set-device-owner "$component") | Out-String
} finally {
    # Always put these back, whatever happened above: a phone left at 0 behaves as if setup never finished.
    Invoke-Adb shell settings put global device_provisioned 1   | Out-Null
    Invoke-Adb shell settings put secure user_setup_complete 1  | Out-Null
}
$flags = ((Invoke-Adb shell settings get global device_provisioned) + (Invoke-Adb shell settings get secure user_setup_complete)) -replace "\s", ""
if ($flags -ne "11") {
    Write-Host "[!] The phone is still marked as 'not set up'. Reconnect the cable and run:" -ForegroundColor Yellow
    Write-Host "      .\adb shell settings put global device_provisioned 1"
    Write-Host "      .\adb shell settings put secure user_setup_complete 1"
}
if ($set -notmatch "Success") {
    Fail "set-device-owner did not report Success:`n$set`nUsually means an account is present or a profile/device owner already exists."
}
Write-Host "[4/6] Device owner set." -ForegroundColor Green

# 5. Push server URL + token to the agent (ConfigReceiver), which enrolls itself.
Write-Host "[5/6] Sending server + token to the agent..."
Invoke-Adb shell am broadcast -a com.webapp.mdmagent.CONFIGURE -n "$pkg/.ConfigReceiver" --es server_url "$Server" --es enrollment_token "$Token" | Out-Null
Write-Host "[5/6] Configuration sent." -ForegroundColor Green

# 6. Done.
Write-Host "`n[6/6] Enrollment triggered." -ForegroundColor Green
Write-Host "The device will check in and appear under Devices in the console within a minute." -ForegroundColor Cyan
Write-Host "If it does not, open the 'Device Management' app on the phone and confirm it shows Connected."
