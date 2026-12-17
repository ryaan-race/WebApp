# Expose the MDM server with Cloudflare Tunnel (free HTTPS)

Goal: make the MDM server, running on your Windows IIS box at `http://localhost:8080`,
reachable from any phone at **https://mdm.primefixel.com** — with automatic HTTPS, no
static IP, and no router port-forwarding.

Why a tunnel: `cloudflared` makes an **outbound** connection from your server to
Cloudflare, and Cloudflare routes `mdm.primefixel.com` back down that connection. Your
PC never needs an open inbound port or a public IP.

> The server already trusts proxy headers (`X-Forwarded-Proto`) and lets you set a public
> base URL, so **no code or IIS changes are needed** — only the steps below.

---

## Part A — Put primefixel.com on Cloudflare (one-time)

A custom tunnel hostname requires the domain's DNS to be on Cloudflare (free plan is fine).

1. Create a free account at https://dash.cloudflare.com → **Add a site** → enter `primefixel.com` → **Free** plan.
2. Cloudflare scans and **imports your existing DNS records**. **Check them carefully** before continuing:
   - Your website record(s) (`primefixel.com`, `www`) are present.
   - Your **email `MX` records** and any `mail`/`autodiscover` records are present.
   - Set those existing records to **DNS only** (grey cloud), so your current site and email on cPanel keep working unchanged.
3. Cloudflare gives you **two nameservers** (e.g. `xxx.ns.cloudflare.com`). At your domain registrar
   (where primefixel.com is registered), replace the current nameservers with Cloudflare's.
4. Wait for Cloudflare to show the domain as **Active** (minutes to a few hours). Your website/email
   are unaffected because the records were preserved in step 2.

> This is the only step that touches your whole domain. If primefixel.com is a live business
> site, double-check step 2 before changing nameservers.

---

## Part B — Create the tunnel

1. In Cloudflare: **Zero Trust** (left sidebar) → **Networks → Tunnels** → **Create a tunnel** →
   **Cloudflared** → name it `mdm` → **Save**.
2. On the "Install connector" screen, choose **Windows (64-bit)**. It shows a command containing a
   long **token**. Keep that page open.
3. On the Windows server, install `cloudflared` and register it as a service:
   - Download `cloudflared-windows-amd64.exe` from
     https://github.com/cloudflare/cloudflared/releases/latest → rename it `cloudflared.exe` →
     put it in `C:\cloudflared\`.
   - In an **elevated** PowerShell, run the install command from the dashboard (it looks like):
     ```powershell
     C:\cloudflared\cloudflared.exe service install <PASTE-TOKEN-FROM-DASHBOARD>
     ```
   - The dashboard should flip the connector to **Healthy / Connected**.
4. Back in the tunnel → **Public Hostname** → **Add a public hostname**:
   - **Subdomain:** `mdm`
   - **Domain:** `primefixel.com`
   - **Type:** `HTTP`  **URL:** `localhost:8080`
   - **Save**.

`https://mdm.primefixel.com` now serves your MDM console over HTTPS.

---

## Part C — Tell the MDM server its public URL

So enrollment QR codes embed the right address:

1. Open `https://mdm.primefixel.com` → sign in.
2. **Settings** → **Public base URL** → set `https://mdm.primefixel.com` → **Save**.

---

## Part D — Enroll a phone

1. **Enrollment** page → create an enrollment token → a **QR code** appears.
2. On a **factory-reset** phone, on the first "Hello / welcome" screen, tap the same spot **6 times** →
   a QR scanner opens → scan the code. The phone installs the agent as **Device Owner** and enrolls itself.
3. Within a minute the device appears under **Devices** and starts syncing all telemetry.

**Test phone over USB (no reset):** with USB debugging on and no Google account on the phone:
```
adb install mdm-agent.apk
adb shell dpm set-device-owner com.webapp.mdmagent/.AdminReceiver
```
Then open the agent, enter `https://mdm.primefixel.com` and an enrollment code.

---

## Notes

- Keep the Windows box powered on — the tunnel (and therefore device management) only works while
  `cloudflared` and the IIS site are running. For always-on, run both as services (cloudflared installs
  as a service above; the IIS site runs under its app pool).
- For a production deployment independent of this PC, move the server to a Windows VPS later and repeat
  Parts C–D against that host. Already-enrolled phones would need the new URL, so set the public base URL
  correctly before enrolling at scale.
