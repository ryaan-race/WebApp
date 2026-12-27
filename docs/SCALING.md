# Scaling & capacity guide

How far the current server goes, what to change as you grow, and what
multi-tenant (SaaS) needs. **Short version: everything can start on the current
live server, and you can upgrade later without re-enrolling any phone.**

## Current server

- **GCP e2-micro (always-free)**: shared vCPU (burst to 2), **1 GB RAM**, 30 GB disk.
- Stack: ASP.NET Core 10 (Kestrel) + **SQLite** + nginx + Let's Encrypt, on `/opt/mdm`.
- A check-in is a small JSON POST every 60 s (+ a ~5-min heartbeat), with a few
  small DB writes.

## How many devices it handles

| Devices | Current e2-micro + SQLite | What to do |
|--------|---------------------------|------------|
| **1–50** | Comfortable | Nothing. Just enable data-retention pruning + off-site backups. |
| **50–150** | Works; watch RAM | Enable retention pruning (required). Consider a bigger VM if RAM runs high. |
| **150–500** | SQLite's single-writer starts to bottleneck on bursts | Move to **e2-small/medium** + switch to **PostgreSQL** (already supported). |
| **500+ / SaaS** | Needs headroom | Postgres + 2 vCPU / 4–8 GB VM. |

The main limit on the free box is **1 GB RAM** and SQLite's one-writer-at-a-time
model (many simultaneous check-ins queue up). Both are fine for a small fleet.

## Prep steps to take now (any direction)

1. **Enable data-retention pruning** — Disaster recovery page → Data retention
   (location/battery/usage history grows forever otherwise). ~90-day keep.
2. **Enable off-site backups** — `deploy/offsite-backup.sh` + a daily cron, so a
   lost VM doesn't lose its backups.
3. **Keep a static IP** on the VM (so an upgrade/restart keeps the same address).
4. Onboard devices with `deploy/enroll-device.ps1` (see `ENROLL-ADB.md`).

## Upgrading the server later — no lock-in

You are **not** locked to the free box. When you need more:

- **Bigger VM**: stop the VM → change machine type (e2-micro → e2-small/medium) →
  start. Keep the static IP and nothing else changes. Or move to a brand-new VM
  with the **DR package** (`restore.sh`) — see `DISASTER-RECOVERY.md`.
- **SQLite → PostgreSQL**: set `Mdm:DbProvider=postgres` + a connection string
  in config, then a one-time data copy (scriptable). The app code is unchanged.
- **No phone re-enrollment** as long as the hostname stays `mdm.primefixel.com` —
  devices keep working across a VM move or DB switch.

Rough cost if you scale: e2-micro **free** → e2-small ≈ **$13/mo** → e2-medium ≈
**$27/mo**. Postgres can live on the same VM (free) or move to Cloud SQL later.

## Vertical upgrade — exact steps (keep for later)

The easiest scale-up. All in the Google Cloud console; the app/data are untouched.

1. **Reserve the IP first** (so stop/start can't change it): VPC network → IP
   addresses → find external IP `136.80.75.194` (Ephemeral) → **Reserve / promote
   to static**.
2. Compute Engine → VM instances → `mdm-server` → **Stop** (wait until stopped).
3. Instance → **Edit** → **Machine type** → `e2-micro` → **e2-small** (2 GB) or
   **e2-medium** (4 GB) → **Save**.
4. **Start** the instance. ~2–3 min downtime. Same IP, same disk, same app and
   data — no re-deploy, no re-enrollment.

> Leaving the free tier (e2-small/medium) starts billing (~$13–27/mo). Only do
> this when RAM runs tight (roughly 100+ devices).

## Multi-tenant (SaaS) — what it takes

Multi-tenant = one deployment serving **separate companies**, each seeing only
their own devices/users/policies, with a super-admin over all tenants.

- **Code work (I build it)**: add a `TenantId` to the data model and enforce it on
  every query; a super-admin role to create/suspend tenants; per-tenant
  enrollment tokens, branding and settings; optional billing. This is a
  significant, mostly one-time migration — **best done before a lot of real data
  piles up**.
- **Server**: no exotic requirements — same stack. Recommended to switch to
  **PostgreSQL** first (multiple active tenants = more concurrent writes), and a
  2 GB+ VM. Can be built and tested on the current server; upgrade the VM when you
  onboard paying customers.
- **Approach**: because it changes the data model, I'd write a short design doc
  for your approval first, then implement in stages behind the scenes.

## Decision

- **Just more devices, one company** → current server is ready; onboard away, do
  the 2 hygiene steps above.
- **Selling to multiple companies (SaaS)** → say the word; I'll design the
  multi-tenant model first, we switch to Postgres, and size the VM to the
  customer count when real tenants arrive.
