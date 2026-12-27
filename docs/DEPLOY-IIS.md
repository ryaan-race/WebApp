# Deploying the server on IIS

## 1. Prerequisites on the Windows server

1. IIS with the **ASP.NET Core Hosting Bundle 10.0** installed (download from Microsoft's .NET 10 page; restart IIS afterwards with `iisreset`).
2. A DNS name and a **valid HTTPS certificate** (for example `mdm.yourcompany.com`). Android's setup wizard refuses to download the agent over a certificate it doesn't trust, so self-signed certificates do not work for QR enrollment.

## 2. Build

Either download the `mdm-server-iis` artifact from the **MDM server** GitHub Actions run, or build it yourself:

```powershell
dotnet publish server\MdmServer\MdmServer.csproj -c Release -o C:\inetpub\WebApp
```

## 3. IIS site

1. Create a site (or use the existing one) pointing at `C:\inetpub\WebApp`, with an HTTPS binding for your host name.
2. Application pool: **No Managed Code**, pipeline Integrated.
3. Give the app pool identity write access to the data folder:

   ```powershell
   mkdir C:\inetpub\WebApp\App_Data
   icacls C:\inetpub\WebApp\App_Data /grant "IIS AppPool\<PoolName>:(OI)(CI)M"
   ```

   The SQLite database, uploaded APKs and the agent APK live there. Back it up.
   To keep data outside the site folder, set `Mdm:DataDirectory` in `appsettings.json` (or the `Mdm__DataDirectory` environment variable).

`web.config` is included: it runs the app in-process and allows uploads up to 512 MB.

## 4. First run

1. Open `https://mdm.yourcompany.com` and create the first administrator.
2. **Settings → Public server URL:** enter `https://mdm.yourcompany.com`. This is the address written into enrollment QR codes.
3. **Settings → Android agent:** upload the agent APK (see [ANDROID-AGENT.md](ANDROID-AGENT.md)).
4. **Policies:** adjust the Default policy.
5. **Enrollment:** create a QR code and enroll a phone.

## Optional: instant commands with Firebase

Without this, phones check in on a timer (60 s by default). With it, the server wakes a phone the moment you send a command or change its policy.

1. Create a project at console.firebase.google.com (the free Spark plan is enough; only Cloud Messaging is used, no Firebase database).
2. **Project settings → General → Add app → Android**, package name `com.webapp.mdmagent`. Download `google-services.json`.
3. **Project settings → Service accounts → Generate new private key.** This downloads a JSON key.
4. In the console: **Settings → Instant push**, upload both files.

Phones pick up the settings at their next check-in and show "Instant push" on their device page. Phones without Google Play services keep working on the timer.
The service account key is stored in `App_Data/firebase/`; protect that folder like the database.

## Optional: Microsoft Entra ID (Azure AD) sign-in

1. Entra admin center → **App registrations → New registration**. Redirect URI (Web): `https://mdm.yourcompany.com/signin-oidc`.
2. **Certificates & secrets → New client secret.**
3. Add to `appsettings.json` (or environment variables such as `Mdm__EntraId__ClientSecret`):

   ```json
   "Mdm": {
     "EntraId": {
       "TenantId": "<directory (tenant) id>",
       "ClientId": "<application (client) id>",
       "ClientSecret": "<secret value>",
       "AutoProvisionRole": ""
     }
   }
   ```

4. Restart the site. The sign-in page shows **Sign in with Microsoft**.

Users are matched by the **Work email** on their console account (Settings → Console users). Set `AutoProvisionRole` to `Viewer` (or `Helpdesk`) to let anyone in your tenant in automatically with that role; leave it empty to allow only users you added.

## Alerts to Teams or Slack

Settings → **Alert webhook**: paste an incoming-webhook URL. Each alert is POSTed as JSON with `text`, `title`, `severity`, `details` and `device`. Use **Send test alert** to check it.

## Upgrading

Copy the new build over the site folder (keep `App_Data` and your `appsettings.json` changes). The database is upgraded automatically on start, including databases from the first release. Back up `App_Data` first.

## Database choice

The server ships with **SQLite** (a single file in `App_Data`), which needs no setup and is fine for up to a few hundred devices on one server. It is the recommended default.

To use **PostgreSQL** (the best free option when you grow — no size or licence limits), set in `appsettings.json`:

```json
"Mdm": { "DbProvider": "postgres" },
"ConnectionStrings": { "Mdm": "Host=localhost;Database=mdm;Username=mdm;Password=…" }
```

The schema is created automatically on first start. Switching providers starts an empty database; it does not copy your existing SQLite data.

**SQL Server Express** is also free (10 GB per database limit) if you prefer to stay all-Microsoft. It isn't wired in yet — ask and I'll add it.

## Automatic deployment (push to deploy)

The **Deploy to IIS** workflow (`.github/workflows/deploy-iis.yml`) publishes to your Windows server automatically whenever you push a server change. It uses a **GitHub Actions self-hosted runner** on that server — free, and it needs no inbound firewall ports (the runner connects out to GitHub).

Set it up once on the IIS machine:

1. In GitHub: **repo → Settings → Actions → Runners → New self-hosted runner → Windows.** Follow the shown commands to download and configure it. When it asks for labels, add **`mdm`** (so the full set is `self-hosted`, `windows`, `mdm`).
2. Install it as a service when prompted (`svc install`), so it runs in the background. Run it as an account that can write to `C:\inetpub\WebApp` and manage IIS (or grant those rights).
3. Make sure the **.NET 10 SDK** is installed on the server (the build runs there).
4. Optional: set repo **Variables** (`Settings → Secrets and variables → Actions → Variables`) if your paths differ:
   - `MDM_SITE_PATH` (default `C:\inetpub\WebApp`)
   - `MDM_APP_POOL` (default `WebApp`)
   - `MDM_HEALTH_URL` (default `http://localhost/api/health`)

After that, every push that changes `server/**` stops the app pool, copies the new build (keeping `App_Data` and your `appsettings.json`), restarts the pool and checks `/api/health`. You can also run it by hand from the **Actions** tab. GitHub always holds the latest code, and the server follows it.

## Security notes

- Admin sessions use HTTP-only, SameSite=Strict cookies; sign-in is rate limited; passwords are PBKDF2-hashed.
- Each phone authenticates with its own random token (only a hash is stored). Deleting, retiring or wiping a device revokes it.
- Always serve over HTTPS. The agent allows plain HTTP only so you can test on a LAN.
- Turn on two-factor sign-in for every admin (Settings → Your account), or use Entra ID with your tenant's MFA.
- Give support staff the Helpdesk role and limit them to their device groups; they cannot wipe devices, change policies or see settings.
