# Deploying the server on IIS

## 1. Prerequisites on the Windows server

1. IIS with the **ASP.NET Core Hosting Bundle 8.0** installed (download from Microsoft's .NET 8 page; restart IIS afterwards with `iisreset`).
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

## Security notes

- Admin sessions use HTTP-only, SameSite=Strict cookies; sign-in is rate limited; passwords are PBKDF2-hashed.
- Each phone authenticates with its own random token (only a hash is stored). Deleting, retiring or wiping a device revokes it.
- Always serve over HTTPS. The agent allows plain HTTP only so you can test on a LAN.
- The database schema is created on first start. Before upgrading to a version that changes it, back up `App_Data`.
