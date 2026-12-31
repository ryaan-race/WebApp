# Prime Fixel MDM — Runbook & SOP

Operations manual for the Prime Fixel Mobile Device Management system: how it is built,
how to run it, and step-by-step standard operating procedures for everyday tasks.

- **Admin console:** https://mdm.primefixel.com
- **Server:** Google Cloud VM `mdm-server` (Debian 13, Always-Free e2-micro, region us-central1)
- **Agent package:** `com.webapp.mdmagent` (Android Device Owner)
- **Source:** https://github.com/ryaan-race/WebApp

---

## 1. System overview

| Layer | What it is |
|---|---|
| **Admin console** | ASP.NET Core 10 web app (the dashboard you log into) |
| **Database** | SQLite file at `/opt/mdm/data/mdm.db` (PostgreSQL optional) |
| **Web server** | nginx reverse proxy → the app on `127.0.0.1:5000`, HTTPS via Let's Encrypt |
| **Android agent** | Kotlin app enrolled as **Device Owner**; reports to the server and runs its commands |
| **Push (optional)** | Firebase Cloud Messaging, for instant command delivery (otherwise phones poll every 60 s) |

**Data flow:** the agent checks in over HTTPS → the server stores telemetry in the database →
the console reads it live. All management is **transparent** — the device visibly shows it is managed.

### Features at a glance
| Area | Capabilities |
|---|---|
| **Devices & commands** | Live inventory, sync, lock, ring, locate, message, reboot, passcode reset, kiosk mode, lost mode, remove management, factory reset |
| **Policies** | Passcode rules, restrictions, blocked apps, Wi-Fi networks, system-update windows, **CA certificates & always-on VPN** |
| **Apps** | Private catalog, silent install/uninstall, hide/unhide, clear data, install/update history, **app-usage (foreground time) stats** |
| **Compliance** | Rules with grace periods + automatic actions; root, encryption, SIM-swap, offline checks |
| **Smart groups** | Dynamic device groups by live rules (OS, battery, compliance, …) — membership updates itself |
| **Broadcast** | Send one command to a whole group (static or smart) at once |
| **Geofences & scheduled tasks** | Map zones that alert on entry/exit; commands on a schedule (nightly sync, etc.) |
| **Location & battery** | Live map + history; battery health trend |
| **Remote screen** | Transparent screen view — the user approves Android's prompt and sees the recording indicator |
| **Self-service portal** | Public `/portal` page where a device holder sees the phone on a map and rings/locates/locks/marks it lost or found by a per-device code (no login, no destructive actions) |
| **Monitoring & export** | Alerts (email / Slack / Teams), Reports + CSV/PDF export, **audit-log CSV + SIEM forwarding** |
| **Branding** | Custom console name, logo and accent colour (Settings → Branding) |
| **Disaster recovery** | Automatic backups + one-click portable package to redeploy on another server (DR page) |
| **Security** | Role-based access (Admin/Helpdesk/Viewer) with group scoping, TOTP 2FA, Microsoft Entra ID SSO |

### What data the agent collects (transparent, lawful)
Device info (model, serial, IMEI), OS version + security patch, battery (+ health/temperature trend),
storage, RAM, network (type, IP, Wi-Fi SSID), encryption & lock status, GPS location, installed-app
inventory + install/uninstall/update history, **per-app foreground-usage time**, root detection,
SIM-change detection.

### What it does NOT collect (by design)
Message content (WhatsApp/SMS/email), call logs, covert camera/screenshots. These are intentionally
excluded: they are unlawful covert surveillance and violate device-user privacy. Do not add them.

---

## 2. Architecture & key locations (on the server)

| Thing | Location / value |
|---|---|
| App binaries | `/opt/mdm/app/` |
| Database + uploads (APK, Firebase keys) | `/opt/mdm/data/` ← **this is what to back up** |
| systemd service | `mdm.service` |
| nginx site config | `/etc/nginx/sites-available/mdm` |
| TLS certificate | `/etc/letsencrypt/live/mdm.primefixel.com/` (auto-renews) |
| App listens on | `127.0.0.1:5000` (nginx fronts it on 80/443) |
| .NET runtime | `/opt/dotnet` (ASP.NET Core 10 runtime) |

### DNS
`mdm.primefixel.com` is an **A record in cPanel → Zone Editor** pointing to the VM's public IP
(`136.80.75.194`). There must be exactly **one** A record for it.

---

## 3. Deployment & updates

The whole server is installed by one script: `deploy/oracle-setup.sh`
(see **docs/DEPLOY-ORACLE.md** for the first-time, from-scratch guide).

### Upgrade the server to the latest build  ← preferred
Once a new build is pushed, upgrade in place on the VM (GCP console → SSH):
```bash
curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/claude/project-thread-5dggm7/deploy/upgrade.sh | sudo bash
```
This **snapshots the current app + database first** (to `/opt/mdm/releases/<timestamp>/`), downloads the
latest build, installs the .NET runtime it needs if that is missing (older runtimes stay, for rollback), restarts, health-checks it, and **automatically rolls back** (binaries *and* database) if the
new build fails to come up. Your data, `appsettings.json`, uploaded APK, logo and certificate are kept. The site's account can write only to
`/opt/mdm/data`; everything else in `/opt/mdm` belongs to root. Keeps the
last 5 snapshots. To undo the last upgrade manually: `curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/claude/project-thread-5dggm7/deploy/upgrade.sh | sudo bash -s -- --rollback`.

The older full-installer re-run (`deploy/oracle-setup.sh … | sudo bash -s -- mdm.primefixel.com <email>`) still
works and also preserves `/opt/mdm/data`, but it has no snapshot/rollback — prefer `upgrade.sh`.

### Quick front-end-only change (CSS/JS)
```bash
sudo curl -fsSL "<raw github url to the file>" -o /opt/mdm/app/wwwroot/<path>
# then hard-refresh the browser (Ctrl+F5) — no restart needed
```

---

## 4. Routine operations

### Service health & logs
```bash
sudo systemctl status mdm        # is it running?
sudo journalctl -u mdm -n 80     # recent app logs
sudo systemctl restart mdm       # restart the app
sudo nginx -t && sudo systemctl reload nginx   # test + reload web server
```

### Console roles
- **Admin** — full control.
- **Helpdesk** — lock, locate, ring, send message, passcode reset, reboot, lost mode (scoped to assigned groups).
- **Viewer** — read-only, and cannot see enrollment codes.
Manage users in **Users and access** (access plans, plus allow or block single permissions per user). Enable **2FA** per user in **Settings → Your account**.

---

## 5. Standard Operating Procedures (SOP)

### SOP-1 · Enroll a new device
> Enrolling makes the agent **Device Owner**, which requires a **factory-reset** phone. The device
> will visibly show it is managed. Only enroll company-owned devices, with the user's knowledge.

1. **Settings → Android agent** → confirm the APK is uploaded (upload the latest from the GitHub
   Actions *Android agent APK* build if needed).
2. **Settings → Public base URL** = `https://mdm.primefixel.com`.
3. **Enrollment → New enrollment token** → name it → a **QR code** appears.
4. On the phone, either (use **adb** for Android 15 Motorola phones, where QR is blocked):
   - **One-click script (recommended):** the console's **Support** page has the steps; details in **docs/ENROLL-ADB.md**. **OR**
   - **QR:** factory-reset → on the Welcome screen tap 6× → scan the QR. The phone installs the
     agent as Device Owner and enrolls. **OR**
   - **adb (test/no Google account):** `adb shell dpm set-device-owner com.webapp.mdmagent/.AdminReceiver`,
     open the agent, enter the server URL + the enrollment code.
5. Within ~1 minute the device appears under **Devices** and begins reporting.

### SOP-2 · Assign a policy to devices
1. **Policies → New policy** → set restrictions (passcode rules, app rules, Wi-Fi, system updates, etc.) → Save.
2. Mark one policy **Default** (applied to devices with no explicit policy), or assign per-device /
   per enrollment-token.
3. Devices apply the policy at their next check-in.

### SOP-3 · Push or require an app
1. **Apps → Upload** the APK to the private catalog.
2. Install silently on a device from its detail page, or **require** it in a policy.

### SOP-4 · Respond to a lost or stolen device
1. **Devices → open the device → Lost mode** → set a message + contact number. The phone locks into
   a lost-mode screen and reports location.
2. If unrecoverable: **Factory reset** (wipes the device) from the same screen.
3. Track **Location** tab for its last positions.

### SOP-5 · Retire / un-enroll a device
- **Remove management** (keeps data, gives up Device Owner — requires factory reset to re-manage), or
- **Factory reset** (wipes it). Use Remove management for reassigning a phone to another user.

### SOP-6 · Update the agent APK
1. Trigger/download the latest **Android agent APK** build from GitHub Actions.
2. **Settings → Android agent → upload** the new `.apk` (bump the version field).
3. New enrollments use it immediately, and **every enrolled phone installs it by itself** at its next check-ins
   (within about 2 hours) if its version is newer. Test a new version on one phone before you upload it.

### SOP-7 · Add / change an admin or helpdesk user
1. **Users and access → Add user** → choose an access plan (Admin, Helpdesk, Viewer or one of your own).
2. For Helpdesk, limit to specific device **groups** if desired.
3. Ask the user to enable **2FA**.

### SOP-8 · Back up & disaster recovery
Use the built-in **Disaster recovery** page (admin only) rather than manual tars:
1. **Disaster recovery** (left nav, System) → **Create backup now**, or turn on **Automatic backups**
   (choose interval + how many to keep). Backups are stored in `/opt/mdm/data/backups/`.
2. Off-site copies: `deploy/offsite-enable.sh` ships the newest package every night, and the health report shows
   **Off-site backup**. Encrypt them with `sudo bash /opt/mdm/offsite-backup.sh --set-password`, and keep that password
   somewhere other than the server.
3. **Download** the latest package and keep a copy off the VM (GCP SSH → gear → Download file, or Cloud Storage).
   Each package is a portable `.zip` with the database, uploads (APK, Firebase keys, logo), config, and a
   `RESTORE.md`.

To **redeploy on another server:** install the app there (`deploy/oracle-setup.sh`, see docs/DEPLOY-ORACLE.md),
then run `deploy/restore.sh <package.zip>`, point DNS at the new IP, and run certbot. Phones need **no**
re-enrollment if the hostname stays the same. Full guide: **docs/DISASTER-RECOVERY.md**.

### SOP-9 · Self-service portal for a device holder
Let the person who has a phone locate/ring/lock/report-it-lost without a console login:
1. **Devices → open the device → Overview → Self-service portal → Create access code.**
2. **Copy link + code** and give it to the holder. They open `https://mdm.primefixel.com/portal`, enter the
   code, see the phone on a map, and can **ring, locate, lock, mark lost (with a message and number), or turn
   lost mode off** — nothing destructive. Anyone with the code can do this, so share it only with the holder.
3. The code is cancelled by itself when the phone is erased, enrolled again or given a new owner. **Regenerate** to invalidate the old code, or **Turn off** to disable the portal for that device.

### SOP-10 · Enable instant push (optional)
To deliver commands instantly instead of waiting for the 60 s poll, set up Firebase Cloud Messaging:
**Settings → Instant push** → upload `google-services.json` and a service-account key. See
**docs/ANDROID-AGENT.md**.

### SOP-11 · Forward the audit log to a SIEM (optional)
**Settings → Audit forwarding (SIEM)** → set your collector's HTTPS URL → **Test**. New audit events are
POSTed as NDJSON. You can also download the full audit log as CSV from **Reports → Audit log**.

---

## 6. Troubleshooting

| Symptom | Likely cause / fix |
|---|---|
| Console won't load | `sudo systemctl status mdm` → if dead, `journalctl -u mdm -n 80`; `sudo systemctl restart mdm`. Check `sudo nginx -t`. |
| "Not secure" / cert error | `sudo certbot renew --dry-run`; certs auto-renew, but check the VM's clock and that 80/443 are open. |
| Phone won't enroll via QR | APK not uploaded (Settings → Android agent); Public base URL wrong; phone not factory-reset; no internet on phone during setup. |
| `set-device-owner` fails | The phone has a Google account — remove all accounts first, or factory-reset. |
| Device shows offline | It checks in every 60 s; if longer, the phone is off/no network, or the agent was removed. |
| Out of disk | `df -h`; clear old backups/logs. The app + runtime are small; the DB grows slowly. |
| DNS points to wrong server | cPanel → Zone Editor → ensure one A record `mdm.primefixel.com` → `136.80.75.194`. |

---

## 7. Security & compliance notes

- **Transparency is mandatory.** Devices are openly managed; users are informed. This is what keeps
  the deployment lawful and keeps the agent off malware blocklists.
- Enroll **only company-owned devices**, or personal devices **with the owner's informed consent**.
- The system deliberately **does not** capture message content, call logs, or covert camera/screenshots.
- Keep the admin account on **2FA**; limit Helpdesk users to their device groups.
- The VM's firewall exposes only 80/443 (and 22 for admin SSH). Keep SSH access restricted.

---

## 8. Quick reference

| Task | Where |
|---|---|
| Log in | https://mdm.primefixel.com |
| See all devices + status | **Overview**, **Devices** |
| App install/uninstall history | **App activity** |
| Location history | Device → **Location** |
| Rules + auto-actions | **Compliance** |
| Problems & notifications | **Alerts** (forward to Teams/Slack in Settings) |
| Everything a user did | **Audit log** (CSV + SIEM forwarding) |
| Enroll a phone | **Enrollment** |
| Dynamic device groups | **Smart groups** |
| One command to a group | **Broadcast** |
| Map zones / scheduled commands | **Geofences** / **Scheduled tasks** |
| App-usage (screen time) | Device → **Usage** |
| Transparent remote screen | Device → **Screen** |
| Self-service code for a holder | Device → **Overview → Self-service portal** |
| Backups & redeploy package | **Disaster recovery** |
| Console name / logo / colour | **Settings → Branding** |
| Reports + CSV/PDF export | **Reports** |
| Upgrade the live server | SSH → `curl …/deploy/upgrade.sh \| sudo bash` (auto-rollback) |
