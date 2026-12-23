# Instant push (Firebase Cloud Messaging) — setup

Instant push wakes a managed phone the moment you send a command, so actions
land in ~1 second instead of waiting for the next check-in. It is **free**.

Everything in the app is already built — you only need to create a free
Firebase project and upload two files into the console. No new APK, no
re-enrollment.

## What you'll upload
1. **google-services.json** — tells the agent which Firebase project to register with.
2. **A service account key (.json)** — lets the server send the wake-up pushes.

Both are stored only on your server. The agent gets its config from the server
at check-in; nothing is baked into the APK.

## Step 1 — Create a Firebase project (2 min)
1. Go to <https://console.firebase.google.com> and sign in.
2. **Add project** → name it (e.g. "Prime Shield MDM") → you can disable
   Google Analytics → **Create project**.

## Step 2 — Add the Android app
1. In the project, click the **Android** icon ("Add app").
2. **Android package name:** `com.webapp.mdmagent` (exactly this).
3. Nickname/SHA-1 are optional — skip them. Click **Register app**.
4. **Download google-services.json.** (Skip the SDK/gradle steps it shows — the
   app already has the SDK.)

## Step 3 — Get the service account key
1. Firebase console → gear icon → **Project settings** → **Service accounts** tab.
2. Click **Generate new private key** → **Generate key**. A `.json` file downloads.
3. Keep this file private — it can send pushes on your behalf.

## Step 4 — Upload both into the console
1. Open <https://mdm.primefixel.com> → **Settings** → **Instant push (Firebase
   Cloud Messaging)**.
2. Choose **google-services.json** and the **service account key**, click **Upload**.
3. The panel should show **On**, with your project id, and both files ticked.

## Step 5 — Verify
1. Wait for your phone to check in once (or tap **Sync now**) so it registers a
   push token — the device page's **Push** row shows **Registered**.
2. On that device page, click **Send test push**. The phone should check in
   within a couple of seconds.
3. From then on, every command ("Instant push" badge) reaches the device almost
   instantly.

## Turning it off
Settings → Instant push → **Turn off push**. Phones fall back to their timer
check-in (default every 60 s). Nothing else changes.

## Notes
- Requires Google Play services on the phone (present on standard Android devices).
- The Firebase files are included in disaster-recovery backups, so a restored
  server keeps instant push working.
- Firebase Cloud Messaging has no cost for this usage.
