@echo off
setlocal
title Prime Shield - Enroll phones
set "PRIME_SHIELD_FILE=%~f0"
rem Started from PowerShell 7, Windows PowerShell would look for its commands in the wrong folders.
set "PSModulePath="
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -Command "$t = [IO.File]::ReadAllText($env:PRIME_SHIELD_FILE); & ([scriptblock]::Create($t.Substring($t.LastIndexOf('#PS-BEGIN#'))))"
exit /b %errorlevel%

#PS-BEGIN#
# Prime Shield: enroll phones by cable, without typing commands.
#
# The console sends this file to the admin (see EnrollmentApi.EnrollTool) with the server address and enrollment
# code filled in. The batch lines at the top start Windows PowerShell on this part of the same file.
# Keep it plain ASCII and working in Windows PowerShell 5.1, which every Windows 10 and 11 has.
$Server = '__SERVER__'
$Code   = '__CODE__'

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # the progress bar makes downloads many times slower
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$Pkg    = 'com.webapp.mdmagent'
$Admin  = "$Pkg/.AdminReceiver"
$Work   = Join-Path $env:LOCALAPPDATA 'PrimeShield'
$AdbZip = 'https://dl.google.com/android/repository/platform-tools-latest-windows.zip'
# PRIME_SHIELD_... variables are for deploy/tests only.
$WaitSeconds = 90; if ($env:PRIME_SHIELD_WAIT) { $WaitSeconds = [int]$env:PRIME_SHIELD_WAIT }

function Say($text, $color = 'Gray') { Write-Host "  $text" -ForegroundColor $color }
function Good($text) { Write-Host "  [OK] $text" -ForegroundColor Green }
function Stop-Tool($text) {
    Write-Host "`n  [STOPPED] $text`n" -ForegroundColor Red
    Read-Host '  Press Enter to close' | Out-Null
    exit 1
}

# Windows PowerShell turns anything adb writes to stderr into an error that stops the script. Collect it as text.
function Invoke-Adb {
    $ErrorActionPreference = 'Continue'
    & $script:Adb @args 2>&1 | ForEach-Object { "$_" }
}
function Invoke-Phone($serial) {
    # -n: adb must not swallow what the person types into this window.
    (Invoke-Adb -s $serial shell -n @args) -join "`n"
}

# Asks the server whether the code still works and, with a serial number, whether that phone has arrived.
function Get-Check($serial) {
    try {
        $r = Invoke-RestMethod -Method Post -Uri "$Server/api/agent/enroll-check" -ContentType 'application/json' `
            -Headers @{ Authorization = "Bearer $Code" } -Body (ConvertTo-Json @{ serial = "$serial" }) -TimeoutSec 20
        return $r
    } catch {
        $status = 0
        if ($_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        if ($status -eq 403) { return [pscustomobject]@{ usable = $false } }
        return $null
    }
}

function Get-Adb {
    if ($env:PRIME_SHIELD_ADB) { return $env:PRIME_SHIELD_ADB }
    $exe = Join-Path $Work 'platform-tools\adb.exe'
    if (-not (Test-Path -LiteralPath $exe)) {
        Say "Getting the phone connection tool (adb) from Google, about 8 MB..."
        $zip = Join-Path $Work 'platform-tools.zip'
        Invoke-WebRequest -Uri $AdbZip -OutFile $zip -UseBasicParsing
        Expand-Archive -LiteralPath $zip -DestinationPath $Work -Force
        Remove-Item -LiteralPath $zip -Force
    }
    $sig = Get-AuthenticodeSignature -LiteralPath $exe
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Google LLC') {
        Stop-Tool "The downloaded adb.exe is not signed by Google. Delete the folder $Work and run this file again."
    }
    return $exe
}

function Get-Agent($sha256) {
    $apk = Join-Path $Work 'agent.apk'
    if ((Test-Path -LiteralPath $apk) -and (Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash -eq $sha256) { return $apk }
    Say 'Getting the newest phone app from your server...'
    Invoke-WebRequest -Uri "$Server/agent/agent.apk" -OutFile $apk -UseBasicParsing
    if ((Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash -ne $sha256) {
        Stop-Tool 'The phone app did not download completely. Check the internet connection and run this file again.'
    }
    return $apk
}

# Returns $null when the phone is enrolled, or else the reason in plain words.
# $before: when this phone was enrolled the last time, if ever. A newer time means that it has arrived now.
# $id: the serial number Android itself reports, which the console shows. It can differ from the one on the cable.
function Add-Phone($serial, $id, $apk, $before) {
    $owner = Invoke-Phone $serial dumpsys device_policy
    $mine = $false
    if ($owner -match '(?s)Device Owner:.{0,200}?ComponentInfo\{([^/}]+)/') {
        if ($Matches[1] -ne $Pkg) { return "This phone is already managed by another app ($($Matches[1])). Factory reset it first." }
        $mine = $true
    }

    if (-not $mine) {
        $accounts = Invoke-Phone $serial dumpsys account
        if ($accounts -match 'Accounts:\s*(\d+)' -and [int]$Matches[1] -gt 0) {
            return "There is still an account on the phone. Remove every account (Settings, Passwords and accounts), or factory reset it and skip the Google sign-in."
        }
        Say '1 of 3  Installing the phone app...'
        $out = (Invoke-Adb -s $serial install -r $apk) -join "`n"
        if ($out -notmatch 'Success') {
            if ($out -match 'USER_RESTRICTED') { return 'The phone refused the app. In Developer options, turn on "Install via USB", and accept the question on the phone.' }
            return "The phone app could not be installed.`n  $out"
        }

        Say '2 of 3  Making it the manager of this phone...'
        $set = ''
        try {
            Invoke-Phone $serial settings put global device_provisioned 0 | Out-Null
            Invoke-Phone $serial settings put secure user_setup_complete 0 | Out-Null
            $set = Invoke-Phone $serial dpm set-device-owner $Admin
        } finally {
            # Always put these back: a phone left at 0 behaves as if its setup never finished.
            Invoke-Phone $serial settings put global device_provisioned 1 | Out-Null
            Invoke-Phone $serial settings put secure user_setup_complete 1 | Out-Null
        }
        $flags = ((Invoke-Phone $serial settings get global device_provisioned) + (Invoke-Phone $serial settings get secure user_setup_complete)) -replace '\s', ''
        if ($flags -ne '11') { return 'The cable lost contact halfway. Plug the phone in again and repeat, so that its setup is finished properly.' }
        if ($set -notmatch 'Success') {
            if ($set -match 'account') { return 'There is still an account on the phone. Factory reset it and skip the Google sign-in.' }
            if ($set -match 'several users|more than one user') { return 'The phone has a second user or a work profile. Factory reset it.' }
            return "Android did not accept the manager app.`n  $set"
        }
    }

    Say '3 of 3  Connecting it to your console...'
    $start = Get-Date; $sent = $null; $answer = $null
    while (((Get-Date) - $start).TotalSeconds -lt $WaitSeconds) {
        # The phone ignores this once it is enrolled, so repeating it is safe and helps a slow phone.
        if ($null -eq $sent -or ((Get-Date) - $sent).TotalSeconds -ge 20) {
            Invoke-Phone $serial am broadcast -a "$Pkg.CONFIGURE" -n "$Pkg/.ConfigReceiver" --es server_url $Server --es enrollment_token $Code | Out-Null
            $sent = Get-Date
        }
        Start-Sleep -Seconds 4
        $answer = Get-Check $id
        if ($answer -and $answer.managed -and "$($answer.enrolledAt)" -ne "$before") { return $null }
    }
    if ($answer -and -not $answer.usable) { return 'The enrollment code has expired or reached its phone limit. Download a new file from the Enrollment page.' }
    return 'The phone is set up, but it has not reached the console yet. Connect it to Wi-Fi or mobile data. It then appears under Devices by itself.'
}

# ---------- start ----------
Write-Host "`n  PRIME SHIELD - ENROLL PHONES" -ForegroundColor Cyan
Write-Host "  $Server`n" -ForegroundColor DarkGray
try {
    $check = Get-Check ''
    if ($null -eq $check) { Stop-Tool "No answer from $Server. Check the internet connection of this PC and run this file again." }
    if (-not $check.usable) { Stop-Tool 'The enrollment code in this file has expired, was revoked or reached its phone limit. Download a new file from the Enrollment page.' }
    if (-not $check.agentSha256) { Stop-Tool 'The phone app is not on the server yet. Upload it in the console under Settings, Android agent.' }
    New-Item -ItemType Directory -Path $Work -Force | Out-Null
    $script:Adb = Get-Adb
    $apk = Get-Agent $check.agentSha256
    Invoke-Adb start-server | Out-Null
} catch {
    Stop-Tool "Something could not be downloaded. Check the internet connection and run this file again.`n  $($_.Exception.Message)"
}
Good 'This PC is ready.'
if ($null -ne $check.left) { Say "This file can enroll $($check.left) more phone(s)." }
Write-Host "`n  On each phone first:" -ForegroundColor White
Say '1. Factory reset it. Skip the Google sign-in. Connect it to Wi-Fi.'
Say '2. Settings, About phone: tap "Build number" 7 times.'
Say '3. Settings, Developer options: turn on "USB debugging".'
Say '4. Plug it into this PC and tap "Allow" on the phone.'

$seen = @{}; $done = 0; $hint = ''; $idle = Get-Date
Write-Host "`n  Waiting for a phone...  (close this window when you are finished)" -ForegroundColor Yellow
while ($true) {
    $now = @{}
    foreach ($line in (Invoke-Adb devices)) { if ($line -match '^(\S+)\t(\w+)') { $now[$Matches[1]] = $Matches[2] } }
    # A phone that was unplugged may be tried again.
    foreach ($s in @($seen.Keys)) { if (-not $now.ContainsKey($s)) { $seen.Remove($s) } }

    foreach ($serial in @($now.Keys)) {
        if ($seen.ContainsKey($serial)) { continue }
        if ($now[$serial] -eq 'unauthorized') {
            if ($hint -ne $serial) { Say 'Phone found. Look at its screen and tap "Allow" for USB debugging.' 'Yellow'; $hint = $serial }
            continue
        }
        if ($now[$serial] -ne 'device') { continue }
        $seen[$serial] = $true; $hint = ''
        $name = ((Invoke-Phone $serial getprop ro.product.manufacturer) + ' ' + (Invoke-Phone $serial getprop ro.product.model)).Trim()
        Write-Host "`n  Phone found: $name  ($serial)" -ForegroundColor White
        $id = (Invoke-Phone $serial getprop ro.serialno).Trim(); if (-not $id) { $id = $serial }
        $known = Get-Check $id
        if ($known -and $known.managed -and (Invoke-Phone $serial dumpsys device_policy) -match "Device Owner:(.|\n){0,200}?$([regex]::Escape($Pkg))") {
            Good 'This phone is already enrolled. Nothing to do.'
        } elseif ((Read-Host '  Press Enter to enroll it as a company phone, or type S and Enter to skip') -match '^\s*s') {
            Say 'Skipped.'
        } else {
            $before = ''; if ($known) { $before = "$($known.enrolledAt)" }
            $problem = Add-Phone $serial $id $apk $before
            if ($problem) {
                Write-Host "  [NOT DONE] $problem" -ForegroundColor Red
                Say 'Fix this, then unplug the phone and plug it in again.'
            } else {
                $done++
                Good "$name is enrolled and is now in the console under Devices. Done so far: $done"
            }
        }
        $check = Get-Check ''
        if ($check -and -not $check.usable) { Stop-Tool "Finished: the code in this file has reached its phone limit or has expired. Phones enrolled now: $done. For more phones, download a new file from the Enrollment page." }
        Write-Host "`n  Plug in the next phone, or close this window." -ForegroundColor Yellow
        $idle = Get-Date
    }
    if ($now.Count -eq 0 -and ((Get-Date) - $idle).TotalSeconds -gt 60) {
        Say 'No phone found yet. Try another cable or USB port, and set the USB mode on the phone to "File transfer".'
        Say 'If it still is not found, install the Windows USB driver from the phone maker, then plug it in again.'
        $idle = (Get-Date).AddMinutes(10)
    }
    if ($env:PRIME_SHIELD_ONCE -and ($seen.Count -gt 0 -or $now.Count -eq 0)) { exit 0 }
    Start-Sleep -Seconds 2
}
