# Disaster recovery & backups

The MDM console can back itself up into a single portable **DR package** (`.zip`) and
redeploy the whole system onto a fresh server from it. This covers automatic backups,
manual backups, and a full restore.

Everything is driven from **Disaster recovery** in the console (admin only), or from the
API if you prefer to automate it off-box.

## What a backup contains

A DR package is a `.zip` with:

- `data/mdm.db` — a **consistent snapshot** of the whole database (devices, enrollments,
  users, policies, compliance rules, alerts, smart groups, settings…). Taken live with
  SQLite `VACUUM INTO`, so it is safe to create while the server is running.
- `data/…` — everything else in the server's data directory: the uploaded Android **agent
  APK**, **Firebase** keys (`service-account.json`, `google-services.json`) and app files.
- `config/appsettings.json` — the server configuration (**may contain SSO/SMTP secrets**).
- `data/secret.key` — the **master key** that decrypts secrets at rest (see below). It travels with
  the package so a restore can read the encrypted values; this is also why the package is sensitive.
- `manifest.json` — what the backup holds and when it was taken.
- `RESTORE.md` — the short restore guide (also reproduced here).

> A package contains your database and secrets. Keep it private and, ideally, encrypted.
> Download copies off the server regularly — a backup that only lives on the box it protects
> will not help if that box is lost.

### Secrets at rest

Sensitive values are encrypted on disk with **AES-256-GCM**:

- The **DataProtection key ring** (auth-cookie / antiforgery keys) under `data/dp-keys/`.
- The **SMTP password** stored in the database.
- The **Firebase service-account key** (`data/firebase/service-account.json`).

The 32-byte master key lives in `data/secret.key` (owner-only permissions), generated once on first
start. To manage it yourself instead — e.g. inject it from a secrets manager and keep it out of the
data directory — set `Mdm:MasterKey` (env `Mdm__MasterKey`) to a base64 32-byte key; it takes
precedence over the file. Keep the same key with the backup, or encrypted secrets can't be restored.
Older plaintext values are read transparently and upgraded to encrypted form on first start/save.

## Automatic backups

On the **Disaster recovery** page, turn on **Automatic backups** and set:

- **Every N hours** — how often a backup is taken (default 24).
- **Keep N backups** — older ones past this count are pruned automatically (default 7).

Backups are written to `/opt/mdm/data/backups/`. Because that folder is inside the data
directory, it is itself preserved by the restore. Still, download the latest package off the
server (or sync `/opt/mdm/data/backups` to object storage / another host) so a lost disk does
not take the backups with it.

### Copy backups off-box (recommended)

**One command — `deploy/offsite-enable.sh`.** It installs the uploader and a daily cron job that ships
the newest package off the VM, then runs one copy immediately to verify. Re-running updates the
schedule (never duplicates it).

```bash
# on the VM, from the repo's deploy/ folder (or fetch both scripts with curl first):
sudo bash deploy/offsite-enable.sh gs://primefixel-mdm-backups        # GCS, keep 14, daily 02:30
sudo bash deploy/offsite-enable.sh s3://primefixel-mdm-backups 30 3   # S3,  keep 30, daily 03:30
sudo bash deploy/offsite-enable.sh gdrive:mdm-backups                 # any rclone remote
# turn it off again:
sudo bash deploy/offsite-enable.sh --disable
```

The destination backend is auto-detected from the prefix: `gs://` → gsutil, `s3://` → aws cli,
`name:path` → rclone (Google Drive, Backblaze B2, Azure, etc.). One-time setup per backend:

- **GCS** (easiest on this VM): `gsutil mb gs://primefixel-mdm-backups`, then give the VM's service
  account *Storage Object Admin* on the bucket. gsutil is already installed on GCP VMs.
- **S3**: `aws configure` (or an instance role); the bucket must already exist.
- **rclone**: `rclone config` to set up the remote once.

**Encrypt the copies.** A package holds the database *and* the key to its secrets, so anyone who can open the
cloud folder can read everything. Set a password once:

```bash
sudo bash /opt/mdm/offsite-backup.sh --set-password
```

Later copies are named `.zip.enc`. **Keep the password somewhere other than this server**: without it nobody can
open them. Copies made earlier stay unencrypted until they age out, so delete those by hand after the first
encrypted run. `restore.sh` accepts a `.zip.enc` file and asks for the password. To open one by hand (needed before
`deploy-from-backup.sh`):

```bash
openssl enc -d -aes-256-cbc -pbkdf2 -iter 600000 -in mdm-backup-XXXX.zip.enc -out mdm-backup-XXXX.zip
```

**Know when it breaks.** Each run records its result, and the console's health report shows **Off-site backup**.
A failed upload, or a newest package older than 48 hours, counts as a failure.

To run only the copy step (no scheduling) — e.g. from your own cron — use `deploy/offsite-backup.sh`
directly with the same destination argument.

Or roll your own with any of these on a schedule:

```bash
# scp the newest backup to another host
scp "$(ls -t /opt/mdm/data/backups/mdm-backup-*.zip | head -1)" user@backup-host:/srv/mdm-backups/

# or sync the whole folder to S3-compatible storage
aws s3 sync /opt/mdm/data/backups s3://your-bucket/mdm-backups/
```

## Manual backup

- **Console:** Disaster recovery → **Create backup now**, then **Download** the package.
- **API:**
  ```bash
  # create
  curl -X POST https://mdm.example.com/api/dr/backup -b cookies.txt
  # download a named package
  curl -OJ https://mdm.example.com/api/dr/backup/mdm-backup-20261218-120000.zip -b cookies.txt
  ```

## Restore onto a fresh server (SQLite — the default)

1. **Build the new server** exactly like the original:
   ```bash
   curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/<branch>/deploy/oracle-setup.sh \
     | sudo bash -s -- <your-domain> <your-email>
   ```
   (Any Ubuntu host — the script is generic despite the "oracle" name.)
2. **Copy the package** to the new server (`scp mdm-backup-*.zip ubuntu@NEW_IP:~`).
3. **Restore** data + config and restart:
   ```bash
   curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/<branch>/deploy/restore.sh \
     | sudo bash -s -- ~/mdm-backup-XXXXXXXX-XXXXXX.zip
   ```
   This stops the service, replaces `/opt/mdm/data` (the old data is moved aside to
   `…/data.before-restore.<timestamp>`), writes the saved config to
   `/opt/mdm/app/appsettings.restored.json` for review, then restarts.
4. **Point DNS** — change your domain's A record to the new server's IP (cPanel Zone Editor).
5. **Re-issue HTTPS** (DNS must resolve to the new box first):
   ```bash
   sudo certbot --nginx -d <your-domain> --agree-tos -m <your-email> --redirect
   ```
6. **Verify** — sign in, confirm devices/policies/settings. Enrolled phones keep working once
   the domain points at the new server; **no re-enrollment** is needed (the agent talks to the
   same hostname, and the enrollment QR/checksum come from the restored database).

If you changed the DB provider or SSO/SMTP settings, merge
`/opt/mdm/app/appsettings.restored.json` into `/opt/mdm/app/appsettings.json` and
`sudo systemctl restart mdm`.

## PostgreSQL databases

When `Mdm:DbProvider=postgres`, the database lives in PostgreSQL, **not** in the package
(the package still carries files and config). Back up and restore the database with your own
tooling, then restore `data/` and `config/` from the package as above:

```bash
pg_dump "<connection string>" > mdm.sql     # old server
psql    "<connection string>" < mdm.sql     # new server
```

## Quick reference

| Action | Where |
| --- | --- |
| Turn on automatic backups | Console → Disaster recovery → Automatic backups |
| Create a backup now | Console → Disaster recovery → Create backup now |
| Download a package | Console → Disaster recovery → Download |
| Backups folder on server | `/opt/mdm/data/backups/` |
| Restore script | `deploy/restore.sh <package.zip>` |
| Rebuild a server | `deploy/oracle-setup.sh <domain> <email>` |
