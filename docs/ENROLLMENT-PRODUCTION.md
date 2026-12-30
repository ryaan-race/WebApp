# Production enrollment & rollout plan

> **Decided on 26 December 2026:** Prime Fixel keeps its own agent and enrolls with the USB script
> (Path A, [ENROLL-ADB.md](ENROLL-ADB.md)). Path B (AMAPI) is only a fallback for a much larger fleet.
> The comparison below is kept as background.

How to enroll devices at scale, what works today with our custom agent, and the
strategic choice for the future. Written after verifying full management on a
moto g45 5G (Android 15) via ADB, and confirming QR device-owner provisioning of
our **unverified custom agent** is blocked on that device at the final step.

---

## 1. The landscape (read this first)

Google is **winding down "custom DPC"** management — the model our agent uses,
where you build and ship your own device-policy app. The future direction is the
**Android Management API (AMAPI)**, where **Google provides the on-device agent
("Android Device Policy")** and you build only the server/console against Google's
REST API. New custom-DPC onboarding (Play listing as an EMM, zero-touch
registration) is increasingly gated, and some OEM Android 14/15 builds now refuse
to finish provisioning an *unverified* custom agent — which is exactly what we hit
on the moto g45.

What this means for us:

- Our custom agent is **fully functional** and great for **owned/test devices**.
- **True zero-touch and reliable large-scale QR** effectively require either a
  **Play-published, Google-recognized DPC** (hard, and the custom-DPC path is
  being deprecated) **or** moving to **AMAPI** (Google's agent + our console).

---

## 2. Enrollment methods — what works today

| Method | Works with our custom agent? | Needs | Best for |
|---|---|---|---|
| **ADB (`set-device-owner`)** | ✅ Yes (verified) | USB, no accounts, `docs/ENROLL-ADB.md` | Test & individually-provisioned owned devices |
| **QR (device owner)** | ⚠️ Works on *many* OEMs, **blocked on moto g45 Android 15** | Agent uploaded, QR from console | Devices/OEMs that accept it |
| **NFC bump** | ⚠️ Same limitation as QR | NFC, programmer device | Bulk of same model |
| **afw#setup** (type at account screen) | ⚠️ Downloads DPC from Play — needs Play listing | Play-published DPC | Not available to us yet |
| **Zero-touch** | ❌ Not available to us | **DPC published on Play** + reseller account + GMS | Fleet, drop-ship |
| **Work profile (BYOD)** | ❌ Not built | — | Personal devices (future) |

**Bottom line today:** ADB is reliable for owned devices; QR works on most OEMs
but not all (moto g45 is an exception). Zero-touch is **not** reachable without a
Play-published DPC.

---

## 3. What zero-touch actually requires

Zero-touch (device enrolls itself out of the box, no QR/USB) has hard
prerequisites we do **not** meet yet:

1. **Our DPC must be published on Google Play** — zero-touch downloads and
   installs the agent *from Play*, not from our server. A sideloaded/CI APK
   cannot be used.
2. The DPC must be on **Google's list of zero-touch-compatible DPCs** (request via
   the EMM Provider community).
3. Devices must be **purchased through a zero-touch reseller** and added to the
   customer's zero-touch account.
4. Devices must have **Google Mobile Services** enabled.
5. Our console must call the **zero-touch Customer API** (OAuth as the customer's
   admin) to create/assign configurations.
6. The DPC must handle `ACTION_PROVISION_MANAGED_DEVICE` and read server/OU from
   `dpcExtras` (no secrets in the config).

So zero-touch is downstream of **being a recognized EMM with a Play-listed agent**.

---

## 4. Three strategic paths (with recommendation)

### Path A — Keep the custom agent; ship with ADB + QR now  ⟵ recommended for immediate rollout
- **Do now, free, no Google approval.**
- Register a **Managed Google Play Accounts enterprise** (free, via the Play EMM
  signup) so you can later distribute managed apps and use Play Integrity — this
  also tends to improve QR acceptance.
- Enroll owned devices via **ADB** (reliable), and use **QR** on device models
  that accept it (test per model before committing).
- **Pros:** zero cost, works today, keeps everything you built.
- **Cons:** no true zero-touch; QR unreliable on some OEMs (e.g. moto g45);
  long-term custom-DPC deprecation risk.

### Path B — Migrate the product to the Android Management API (AMAPI)  ⟵ recommended strategic direction
- Rebuild the **console** against Google's AMAPI REST API; **retire our Kotlin
  agent** in favor of Google's **Android Device Policy** app.
- **Pros:** official, future-proof, **real zero-touch + QR + afw#setup all work**,
  Play Integrity, managed Google Play, no OEM provisioning flakiness. Google hosts
  the hard parts.
- **Cons:** significant rework — our policies/commands map onto AMAPI's policy
  model; some custom agent features (e.g. our bespoke remote-screen) are replaced
  by AMAPI equivalents or dropped. We keep our UI/UX, billing, multi-tenant layer;
  we swap the enforcement engine underneath.
- There is a Google-supported **custom-DPC → AMAPI migration** (integrate AMAPI
  SDK ≥1.1.4, devices in a Managed Google Play enterprise, one-way per-device
  tokens) if we first ship Path A and migrate later.

### Path C — Become a full Android Enterprise EMM with our own DPC
- Join the **EMM Developer Program**, publish the DPC on Play, pass Google's
  validation, register for zero-touch.
- **Not recommended:** heavy approval process, and it's the path Google is
  actively deprecating.

### Recommendation
**Do Path A now** (ship, zero cost, works) **and plan Path B** (AMAPI) as the
product's strategic direction for zero-touch and longevity. Avoid Path C.

---

## 5. Concrete next steps

**This week (Path A, free):**
1. Register a **Managed Google Play Accounts enterprise** (Play EMM signup) with
   the `primefixel` Google account.
2. Document per-model enrollment: test **QR** on each target device model; where
   it fails (like moto g45), use **ADB** (`docs/ENROLL-ADB.md`).
3. Optionally script ADB enrollment (install + set-device-owner + push server URL
   + token) into a one-click `.bat`/`.ps1` for technicians.

**Next (decision point for Path B):**
4. Spike the **Android Management API**: create an enterprise, enroll a Pixel with
   Android Device Policy, and map 3–4 of our policies to AMAPI policy fields to
   gauge the rework.
5. Decide: keep custom agent (Path A long-term, accepting limits) vs. migrate the
   enforcement layer to AMAPI (Path B) while keeping our console, billing and
   multi-tenant SaaS layer.

---

## 6. For a quick technician script (Path A, ADB)
See `docs/ENROLL-ADB.md`. The reusable sequence per owned device:
```
adb install -r mdm-agent.apk
adb shell settings put global device_provisioned 0
adb shell settings put secure user_setup_complete 0
adb shell dpm set-device-owner com.webapp.mdmagent/.AdminReceiver
adb shell settings put global device_provisioned 1
adb shell settings put secure user_setup_complete 1
# then enter server URL + a fresh enrollment token in the agent app
```

---

*Sources: Google zero-touch EMM guide, Android Enterprise requirements, and 2026
industry coverage of the custom-DPC → AMAPI shift.*
