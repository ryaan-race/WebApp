# Mobile MDM

A self-hosted mobile device management system for company-owned Android phones.

| Part | Folder | What it is |
|---|---|---|
| **Server + admin dashboard** | `server/MdmServer` | ASP.NET Core 10 app (runs on IIS). REST API, SQLite (or PostgreSQL) database and the web console. |
| **Android agent** | `android` | Kotlin app that becomes the phone's **Device Owner** through QR enrollment and enforces what the console sets. |

## What admins can do

- **Fleet overview:** online/offline, compliance, battery, storage, Android versions, models, recent activity.
- **Device actions:** lock, reboot, ring, locate, send a message, reset passcode, install / uninstall / hide / clear data of apps, kiosk mode, factory reset, remove management. Bulk actions on many devices at once.
- **Device details:** hardware, serial, IMEI, OS and patch level, network, encryption, installed apps, live location with history, command history.
- **Policies:** passcode complexity, auto-lock, wipe after failed attempts, camera, screenshots, USB, factory reset, safe boot, developer options, unknown sources, Bluetooth, Wi‑Fi changes, SD cards, calls, SMS, status bar, accounts; OS update windows; required apps; blocked apps; kiosk app; pushed Wi‑Fi networks; lock screen message; check-in and location intervals.
- **App catalog:** upload private APKs, install them silently, require them by policy.
- **Enrollment:** QR codes with optional Wi‑Fi, policy, group, expiry and use limits.
- **Instant commands** through Firebase Cloud Messaging (optional): phones act within seconds instead of at their next check-in.
- **Live dashboard:** pages update the moment a phone reports, over Server-Sent Events.
- **Compliance rules** (no screen lock, not encrypted, old security patch, offline too long, rooted, SIM changed, policy failed, low storage) with automatic actions after a grace period: alert, message, lock, lost mode or wipe.
- **Alerts** in the console, forwarded to Teams, Slack or any HTTPS webhook.
- **Lost mode:** the phone shows only your message and phone number, can't be used, and reports its location every minute.
- **Tamper and SIM-swap detection** reported by the agent.
- **Live location tracking** on an OpenStreetMap map (free, no API key), with a location trail and a live-follow mode.
- **App activity history:** a timeline of every app installed, updated or removed, per device and fleet-wide.
- **Admin access:** Admin, Helpdesk (support actions only) and read-only Viewer roles, optionally limited to device groups; two-factor sign-in with an authenticator app; Microsoft Entra ID single sign-on; full **audit log**.

## How it works

1. A factory-reset phone scans the enrollment QR on its Welcome screen. Android downloads the agent from your server, checks its SHA-256 and makes it Device Owner.
2. The agent enrolls with the code in the QR and gets its own device token.
3. Every check-in (default 60 s) it reports status, receives its policy and pending commands, runs them and reports results.
4. A permanent notification tells the user the phone is managed and what the organization can see.

Phones poll the server, so no Firebase or Google account setup is needed.

## Quick start

- Deploy the server: [docs/DEPLOY-IIS.md](docs/DEPLOY-IIS.md)
- Build and enroll the agent: [docs/ANDROID-AGENT.md](docs/ANDROID-AGENT.md)

Run locally:

```bash
cd server/MdmServer
dotnet run --urls http://0.0.0.0:5080
```

Open http://localhost:5080, create the first admin account, and you're in.
