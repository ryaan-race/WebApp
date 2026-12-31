using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using MdmServer.Api;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<StoragePaths>();

// --- Secrets at rest ---
// Master key for AES-256-GCM encryption of stored secrets and the DataProtection key ring.
var dataRoot = string.IsNullOrWhiteSpace(builder.Configuration["Mdm:DataDirectory"])
    ? Path.Combine(builder.Environment.ContentRootPath, "App_Data")
    : Path.GetFullPath(builder.Configuration["Mdm:DataDirectory"]!);
Directory.CreateDirectory(dataRoot);
var secretProtector = new SecretProtector(dataRoot, builder.Configuration["Mdm:MasterKey"]);
builder.Services.AddSingleton(secretProtector);
AesGcmXmlDecryptor.Protector = secretProtector;

// Persist and ENCRYPT the DataProtection key ring (auth cookies, antiforgery) at rest.
var dpKeyDir = Path.Combine(dataRoot, "dp-keys");
Directory.CreateDirectory(dpKeyDir);
builder.Services.AddDataProtection()
    .SetApplicationName("mdm")
    .PersistKeysToFileSystem(new DirectoryInfo(dpKeyDir));
builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(
    o => o.XmlEncryptor = new AesGcmXmlEncryptor(secretProtector));
builder.Services.AddDbContext<MdmDb>((sp, o) =>
{
    var paths = sp.GetRequiredService<StoragePaths>();
    var cs = builder.Configuration.GetConnectionString("Mdm");
    var provider = (builder.Configuration["Mdm:DbProvider"] ?? "sqlite").Trim().ToLowerInvariant();
    if (provider is "postgres" or "postgresql" or "npgsql")
    {
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("Mdm:DbProvider is postgres, so set ConnectionStrings:Mdm to your PostgreSQL connection string.");
        o.UseNpgsql(cs);
    }
    else
    {
        o.UseSqlite(string.IsNullOrWhiteSpace(cs) ? $"Data Source={Path.Combine(paths.Root, "mdm.db")}" : cs).AddInterceptors(SqliteBusyWait.Instance);
    }
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<Audit>();
builder.Services.AddScoped<SettingsStore>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<LiveHub>();
builder.Services.AddSingleton<ScreenStream>();
builder.Services.AddSingleton<Firebase>();
builder.Services.AddScoped<Alerts>();
builder.Services.AddScoped<Geofencing>();
builder.Services.AddScoped<ScheduledTaskRunner>();
builder.Services.AddScoped<ComplianceEngine>();
builder.Services.AddScoped<BackupService>();
builder.Services.AddSingleton<PasswordResets>();
builder.Services.AddScoped<HealthMonitor>();
builder.Services.AddScoped<HealthEmailSender>();
builder.Services.AddScoped<RetentionPruner>();
builder.Services.AddScoped<ReportEmailSender>();
builder.Services.AddScoped<AlertDigestSender>();
builder.Services.AddHostedService<ComplianceWorker>();
builder.Services.AddHostedService<ScheduledTaskWorker>();
builder.Services.AddHostedService<SiemForwarder>();
builder.Services.AddHostedService<BackupScheduler>();
builder.Services.AddHostedService<HealthEmailScheduler>();
builder.Services.AddHostedService<RetentionService>();
builder.Services.AddHostedService<ReportEmailScheduler>();
builder.Services.AddHostedService<AlertDigestScheduler>();

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

var auth = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme);
auth.AddCookie(o =>
    {
        o.Cookie.Name = "mdm_session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        // Secure by default: the session cookie is sent only over HTTPS. For HTTP-only local
        // testing (no TLS in front), set Mdm:AllowInsecureCookies=true.
        o.Cookie.SecurePolicy = builder.Configuration.GetValue("Mdm:AllowInsecureCookies", false)
            ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        // API: answer 401/403 instead of redirecting to a login page.
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        // Sign out sessions whose user was deleted, or whose role or password changed.
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var db = ctx.HttpContext.RequestServices.GetRequiredService<MdmDb>();
            var name = ctx.Principal?.Identity?.Name;
            var role = ctx.Principal?.FindFirstValue(ClaimTypes.Role);
            var groups = ctx.Principal?.FindFirstValue(Scope.GroupsClaim) ?? "";
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == name);
            if (user == null || user.Disabled || user.Role != role || ctx.Principal?.FindFirstValue(AuthApi.StampClaim) != AuthApi.Stamp(user) || (user.AllowedGroups ?? "") != groups)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }
            // Signed-in-devices: a cookie bound to a session is rejected once that session is signed out.
            // Every session ends after 30 days, even one in daily use, so a stolen cookie does not live forever.
            {
                _ = Guid.TryParse(ctx.Principal?.FindFirstValue(AuthApi.SessionClaim), out var sid);
                var session = await db.UserSessions.FirstOrDefaultAsync(s => s.Id == sid);
                if (session == null || session.RevokedAt != null || session.CreatedAt < DateTime.UtcNow.AddDays(-30))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }
                // Keep "last active" fresh without a write on every request.
                if (DateTime.UtcNow - session.LastSeenAt > TimeSpan.FromMinutes(5))
                    await db.UserSessions.Where(s => s.Id == sid).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastSeenAt, DateTime.UtcNow));
            }
            ctx.ReplacePrincipal(Permissions.With(ctx.Principal!, await Permissions.Load(db, user)));
        };
    });

// Optional Microsoft Entra ID (Azure AD) single sign-on. Configure Mdm:EntraId:TenantId / ClientId / ClientSecret.
auth.AddCookie(AuthApi.ExternalScheme, o =>
{
    o.Cookie.Name = "mdm_external";
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.ExpireTimeSpan = TimeSpan.FromMinutes(10);
});
if (AuthApi.SsoEnabled(builder.Configuration))
{
    auth.AddOpenIdConnect(AuthApi.SsoScheme, o =>
    {
        var cfg = builder.Configuration.GetSection("Mdm:EntraId");
        o.SignInScheme = AuthApi.ExternalScheme;
        o.Authority = $"https://login.microsoftonline.com/{cfg["TenantId"]}/v2.0";
        o.ClientId = cfg["ClientId"];
        o.ClientSecret = cfg["ClientSecret"];
        o.ResponseType = "code";
        o.UsePkce = true;
        o.CallbackPath = "/signin-oidc";
        o.Scope.Clear();
        o.Scope.Add("openid");
        o.Scope.Add("profile");
        o.Scope.Add("email");
        o.MapInboundClaims = false;
        o.SaveTokens = false;
    });
}

// One policy per permission, so an endpoint asks for exactly what it needs.
var authz = builder.Services.AddAuthorizationBuilder().AddPolicy(Roles.Admin, p => p.RequireRole(Roles.Admin));
foreach (var perm in Permissions.All)
    authz.AddPolicy(perm.Key, p => p.RequireAuthenticatedUser().RequireAssertion(c => c.User.Can(perm.Key)));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "x",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5) }));
    // Its own budget, so asking for a link never uses up the sign-in tries of an office behind one address.
    o.AddPolicy("reset", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "x",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(5) }));
    o.AddPolicy("demo-login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "x",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5) }));
    o.AddPolicy("agent", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Request.Headers.Authorization.ToString() is { Length: > 0 } a ? a : ctx.Connection.RemoteIpAddress?.ToString() ?? "x",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    // Live screen frames arrive about every 1.3 s (up to 46 a minute), so they get their own budget. Sharing the
    // one above froze the picture and blocked the phone's check-ins while someone was viewing.
    o.AddPolicy("screen", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Request.Headers.Authorization.ToString() is { Length: > 0 } a ? a : ctx.Connection.RemoteIpAddress?.ToString() ?? "x",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 90, Window = TimeSpan.FromMinutes(1) }));
    // SOS always sends an alert, by email too. Six a minute never stops a real call for help, but stops a flood.
    o.AddPolicy("sos", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Request.Headers.Authorization.ToString() is { Length: > 0 } a ? a : ctx.Connection.RemoteIpAddress?.ToString() ?? "x",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 6, Window = TimeSpan.FromMinutes(1) }));
    // Public self-service portal: the code is a bearer secret, so throttle guessing by IP. The open page also
    // refreshes itself (up to 15 a minute), and an office shares one IP. Guessing stays hopeless at this rate:
    // there are 32^8 (about 10^12) codes.
    o.AddPolicy("portal", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "x",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
});

// Requests are small by default, because JSON bodies are read into memory and some endpoints (sign-in,
// enrollment) are open to anyone. Upload endpoints raise the limit for themselves with .MaxBody(...).
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = 512L * 1024 * 1024);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = BodyLimits.Default);
builder.Services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = BodyLimits.Default);

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    // Trust X-Forwarded-* only from the reverse proxy in front of Kestrel, so a client cannot
    // spoof X-Forwarded-For to get a fresh per-IP bucket and defeat the login / portal rate
    // limits. The proxy is the local nginx (loopback) by default; set Mdm:KnownProxies to a
    // comma-separated list of IPs if the proxy runs elsewhere (e.g. a separate load balancer).
    o.ForwardLimit = 1;
    var proxies = builder.Configuration["Mdm:KnownProxies"] is { Length: > 0 } cfg
        ? cfg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        : new[] { "127.0.0.1", "::1" };
    foreach (var ip in proxies)
        if (System.Net.IPAddress.TryParse(ip, out var addr)) o.KnownProxies.Add(addr);
    if (int.TryParse(builder.Configuration["Mdm:ForwardLimit"], out var limit) && limit > 0)
        o.ForwardLimit = limit;
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var bootDb = scope.ServiceProvider.GetRequiredService<MdmDb>();
    DbBootstrap.Upgrade(bootDb, app.Configuration["Mdm:DbProvider"]);
    // Backfill the APK signing-certificate checksum from an already-uploaded APK, so existing
    // deployments get robust enrollment without needing to re-upload the agent.
    if (!bootDb.Settings.Any(s => s.Key == SettingKeys.AgentApkSignatureChecksum))
    {
        var apkPath = scope.ServiceProvider.GetRequiredService<StoragePaths>().AgentApk;
        if (File.Exists(apkPath) && ApkSignature.SignatureChecksum(apkPath) is { } sig)
        {
            bootDb.Settings.Add(new Setting { Key = SettingKeys.AgentApkSignatureChecksum, Value = sig });
            bootDb.SaveChanges();
        }
    }

    // Encrypt secrets that predate secrets-at-rest (one-time, in place).
    var sp = scope.ServiceProvider.GetRequiredService<SecretProtector>();
    var sPaths = scope.ServiceProvider.GetRequiredService<StoragePaths>();
    var pw = bootDb.Settings.FirstOrDefault(s => s.Key == SettingKeys.SmtpPassword);
    if (pw?.Value != null && !sp.IsProtected(pw.Value)) { pw.Value = sp.Protect(pw.Value); bootDb.SaveChanges(); }
    try
    {
        if (File.Exists(sPaths.FirebaseServiceAccount))
        {
            var txt = File.ReadAllText(sPaths.FirebaseServiceAccount);
            if (!sp.IsProtected(txt)) File.WriteAllText(sPaths.FirebaseServiceAccount, sp.Protect(txt));
        }
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Firebase service-account encrypt-at-rest migration skipped"); }
}

app.UseForwardedHeaders();

// Baseline security headers for the console and APIs.
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "SAMEORIGIN";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    // Content-Security-Policy: scripts only from our own origin (no inline script), so an
    // injected <script> cannot run. Styles allow inline because the UI sets style="" attributes;
    // map tiles come from OpenStreetMap; the 2FA QR is a data: image and live screen frames are blob: images.
    h["Content-Security-Policy"] =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data: blob: https://*.tile.openstreetmap.org; " +
        "font-src 'self'; " +
        "connect-src 'self'; " +
        "frame-ancestors 'self'; base-uri 'self'; object-src 'none'; " +
        "form-action 'self' https://login.microsoftonline.com";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
    h["Cross-Origin-Opener-Policy"] = "same-origin";
    if (ctx.Request.IsHttps)
        h["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
    await next();
});

// Changes may only come from our own pages. SameSite cookies already stop other websites; this also stops other
// sites under the same domain name (for example a hacked company website). Phones and API clients do not send this header.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
        && ctx.Request.Headers["Sec-Fetch-Site"].ToString() is ("cross-site" or "same-site"))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    await next();
});

app.UseDefaultFiles();
var ctp = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
ctp.Mappings[".webmanifest"] = "application/manifest+json";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = ctp });

// Friendly URL for the public self-service portal.
app.MapGet("/portal", async ctx =>
{
    ctx.Response.ContentType = "text/html";
    await ctx.Response.SendFileAsync(Path.Combine(app.Environment.WebRootPath, "portal.html"));
});

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", () => new { status = "ok", time = DateTime.UtcNow });
AuthApi.Map(app);
DemoApi.Map(app);
DevicesApi.Map(app);
PoliciesApi.Map(app);
AppsApi.Map(app);
ContentApi.Map(app);
EnrollmentApi.Map(app);
AdminApi.Map(app);
AccessApi.Map(app);
AgentApi.Map(app);
ComplianceApi.Map(app);
GeofencesApi.Map(app);
SmartGroupsApi.Map(app);
DrApi.Map(app);
PortalApi.Map(app);
HealthApi.Map(app);
ScheduledTasksApi.Map(app);
ReportsApi.Map(app);
ApiKeysApi.Map(app);
Stage1Api.Map(app);
Stage3Api.Map(app);
app.MapGet("/api/live", (HttpContext ctx, LiveHub hub, ClaimsPrincipal user) => hub.Stream(ctx, user)).RequireAuthorization();

app.MapFallback(async ctx =>
{
    if (ctx.Request.Path.StartsWithSegments("/api")) { ctx.Response.StatusCode = 404; return; }
    ctx.Response.ContentType = "text/html";
    await ctx.Response.SendFileAsync(Path.Combine(app.Environment.WebRootPath, "index.html"));
});

app.Run();
