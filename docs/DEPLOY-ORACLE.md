# Deploy the MDM server free on Oracle Cloud "Always Free"

End result: `https://mdm.primefixel.com` running 24/7 on a free, always-on Linux VM with
a public IP — your domain stays on cPanel, you only change one DNS record. A single
script (`deploy/oracle-setup.sh`) installs and configures everything, so you don't need
to know Linux.

---

## Step 1 — Create the Oracle account

1. Go to https://www.oracle.com/cloud/free/ → **Start for free**.
2. Sign up. A card is required for identity verification but **Always Free resources are never charged**.
3. **Home Region: pick an India region** (e.g. *India West (Mumbai)* or *India South (Hyderabad)*) for low latency to your phones. ⚠️ The home region **can't be changed later**.

## Step 2 — Create the free VM

1. Console → **Menu → Compute → Instances → Create instance**.
2. **Image:** click *Edit* → **Canonical Ubuntu 22.04**.
3. **Shape:** click *Edit* → **Ampere (ARM)** → `VM.Standard.A1.Flex`, set **1 OCPU / 6 GB** (Always Free). If ARM capacity is unavailable, choose **`VM.Standard.E2.1.Micro`** (Always Free, x86).
4. **SSH keys:** choose *Generate a key pair* and **download the private key** (keep it safe) — or paste your own public key.
5. **Create.** When it's running, copy its **Public IP address**.

## Step 3 — Open ports 80 and 443

1. On the instance page, under **Primary VNIC**, click the **Subnet** link → open its **Security List** (Default).
2. **Add Ingress Rules** (Source `0.0.0.0/0`, IP Protocol **TCP**):
   - Destination port **80**
   - Destination port **443**
3. Save. (Port 22 for SSH is already open.)

## Step 4 — Point your subdomain at the VM

In **cPanel → Zone Editor** for primefixel.com:
- Find/add the **A record** for `mdm.primefixel.com` and set its value to the VM's **Public IP**.
- (If an A record from the earlier subdomain exists pointing to the cPanel server, just edit it to the VM IP.) Keep TTL low (e.g. 300).

Give DNS a few minutes to update.

## Step 5 — Run the setup script

SSH into the VM. On Windows, open **PowerShell**:
```powershell
ssh -i C:\path\to\your-key.key ubuntu@YOUR_VM_PUBLIC_IP
```
Then run (replace the email — it's only used for the free SSL certificate):
```bash
curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/claude/project-thread-5dggm7/deploy/oracle-setup.sh | sudo bash -s -- mdm.primefixel.com you@example.com
```
It installs .NET, builds the app, runs it behind nginx, opens the firewall, and issues a
Let's Encrypt HTTPS certificate. Takes a few minutes. When it prints **DONE**, the site is live.

> If the SSL step reports DNS isn't ready yet, wait for DNS to propagate and re-run just:
> `sudo certbot --nginx -d mdm.primefixel.com --agree-tos -m you@example.com --redirect`

## Step 6 — First-time setup

1. Open **https://mdm.primefixel.com** → create your admin account.
2. **Settings → Public base URL** → `https://mdm.primefixel.com` → Save.

## Step 7 — Enroll a phone

- **Enrollment** page → create a token → QR code.
- Factory-reset phone → on the welcome screen tap 6× → scan the QR → it enrolls as Device Owner and starts syncing.
- Test phone over USB: `adb install mdm-agent.apk` then `adb shell dpm set-device-owner com.webapp.mdmagent/.AdminReceiver`, open the agent, enter `https://mdm.primefixel.com` + a code.

---

## Updating later

To deploy new changes, SSH in and re-run the same `curl ... | sudo bash` command — it pulls
the latest code, rebuilds, and restarts the service. Your database and uploads live in
`/opt/mdm/data` and are preserved across updates.

## Managing the service

```bash
sudo systemctl status mdm      # health
sudo journalctl -u mdm -n 50   # recent logs
sudo systemctl restart mdm     # restart
```
