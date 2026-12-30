# Production hardening review

A prioritized review of the MDM server + agent for production use. The stack is in
good shape (PBKDF2 password hashing, TOTP 2FA, rate limiting, hashed device
tokens, HTTPS, forwarded-headers, audit log, backups). Below is what to tighten,
most important first. One safe item is already applied (see §0).

## 0. Applied in this pass
- **HTTP security headers** added to the server: `Strict-Transport-Security`
  (HSTS, HTTPS only), `X-Content-Type-Options: nosniff`, `X-Frame-Options:
  SAMEORIGIN`, `Referrer-Policy`. Ships on the next server upgrade.

## 1. High priority

### 1a. Multi-tenant isolation (required before selling as SaaS)
Today the data model is **single-organization** — there is no `TenantId`/`OrgId`
on devices, users, policies, etc. To host multiple customer companies on one
instance, every table and query needs a tenant key with enforced row-level
isolation, plus a super-admin layer to manage companies/plans. This is the
biggest piece of work and should be scoped deliberately (it also interacts with
the AMAPI decision in the enrollment plan). *If you instead run one instance per
customer, this is optional — but that's costlier to operate.*

### 1b. Encrypt secrets at rest (done, December 2026)
The SMTP password, Firebase service-account key and sign-in key ring are encrypted with AES-256-GCM. API keys
are stored only as hashes. See DISASTER-RECOVERY.md, "Secrets at rest". The original note, for the record:

SMTP password, Firebase config, and read-only API keys are stored **in plaintext**
in the `Settings` table (the backup README even notes "contains secrets"). Encrypt
these columns (ASP.NET Core Data Protection or app-level AES with a key kept
outside the DB) so a stolen DB/backup doesn't leak live credentials.

## 2. Medium priority

### 2a. Use PostgreSQL in production (not SQLite)
Postgres support already exists (`Mdm:DbProvider=postgres`). SQLite is fine for a
single box but serializes writes; for many devices checking in every 60s, move to
Postgres for concurrency, backups (pg_dump), and headroom.

### 2b. Harden nginx at the edge
Add to the nginx server block: `server_tokens off;`, modern `ssl_protocols
TLSv1.2 TLSv1.3;`, the same security headers as a belt, and a basic request rate
limit. (App-level rate limiting already exists for login/agent/portal.)

### 2c. Off-site, encrypted backups
`deploy/offsite-backup.sh` ships copies off the VM every night. Turn on encryption with
`sudo bash /opt/mdm/offsite-backup.sh --set-password`, and keep the password outside the VM.

### 2d. Agent transport hardening
- Set `android:usesCleartextTraffic="false"` (the server is HTTPS-only) to block
  any accidental plaintext.
- Store the device token in **EncryptedSharedPreferences** instead of plain
  `SharedPreferences`.
- Optional: certificate pinning to `mdm.primefixel.com`.
*(Deferred intentionally — not applied now, to avoid disturbing the device that
just enrolled. Bundle into the next planned agent release.)*

## 3. Low priority / polish
- **PBKDF2 iterations** are 210,000 — solid; consider bumping toward 600,000
  (SHA-256) to match current OWASP guidance.
- **BackupService raw SQL** (`VACUUM INTO …`, EF1002 warning) is low-risk (path is
  server-generated and single-quote-escaped); leave as-is or suppress the warning.
- **Login lockout:** rate limiting covers brute force; optionally add explicit
  per-account lockout + alert on repeated failures.
- **Monitoring:** `HealthMonitor` exists — make sure its alerts (cert expiry,
  disk, service down) actually reach you (email/Slack configured).
- **Dependency cadence:** schedule periodic `dotnet`/Gradle dependency updates.

## Suggested order
1. Decide single-instance-per-customer vs. multi-tenant (§1a) — it shapes
   everything else.
2. Encrypt secrets at rest (§1b).
3. Move prod to PostgreSQL (§2a) + off-site encrypted backups (§2c).
4. nginx hardening (§2b) + agent transport hardening in the next agent release
   (§2d).
5. Polish items (§3).
