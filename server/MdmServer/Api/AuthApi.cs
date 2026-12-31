using System.Security.Claims;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class AuthApi
{
    public record LoginRequest(string Username, string Password, string? Code, bool Remember = true);
    public record CodeRequest(string Code);
    public record PasswordOnly(string Password);
    public record ForgotRequest(string? Username);
    public record ResetRequest(string? Token, string? NewPassword);
    public record SetupRequest(string Username, string Password, string? DisplayName, string? OrganizationName);
    public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/auth");

        g.MapGet("/setup-status", async (MdmDb db, IConfiguration config, SettingsStore settings) => new
        {
            needsSetup = !await db.Users.AnyAsync(),
            canReset = await PasswordResets.Missing(settings, config) == null,
            ssoEnabled = SsoEnabled(config),
            ssoLabel = config["Mdm:EntraId:ButtonText"] ?? "Sign in with Microsoft"
        });

        // First-run: create the first administrator. Only works while no users exist.
        g.MapPost("/setup", async (SetupRequest req, MdmDb db, Audit audit, SettingsStore settings, HttpContext ctx) =>
        {
            if (await db.Users.AnyAsync()) return Results.Conflict(new { error = "Setup has already been completed." });
            if (string.IsNullOrWhiteSpace(req.Username)) return Results.BadRequest(new { error = "Choose a username." });
            if (SignInGuard.PasswordProblem(req.Password, req.Username) is { } weak) return Results.BadRequest(new { error = weak });
            var user = new AdminUser
            {
                Username = req.Username.Trim().ToLowerInvariant(),
                DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? req.Username.Trim() : req.DisplayName.Trim(),
                PasswordHash = Security.HashPassword(req.Password),
                Role = Roles.Admin
            };
            db.Users.Add(user);
            if (!string.IsNullOrWhiteSpace(req.OrganizationName))
                await settings.Set(SettingKeys.OrganizationName, req.OrganizationName.Trim());
            audit.Log("setup.completed", user.Username, actor: user.Username);
            await db.SaveChangesAsync();
            await StartSession(ctx, db, user);
            return Results.Ok(ToDto(user));
        });

        g.MapPost("/login", async (LoginRequest req, MdmDb db, Audit audit, Alerts alerts, HttpContext ctx) =>
        {
            var username = (req.Username ?? "").Trim().ToLowerInvariant();
            if (username.Length > 100) username = username[..100]; // it goes into the audit log
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username);
            var ip = ctx.Connection.RemoteIpAddress?.ToString();
            if (SignInGuard.Blocked(username) && !(user != null && await SignInGuard.KnownAddress(db, user.Id, ip)))
                return Results.Json(new { error = "Too many wrong tries for this account. Wait 15 minutes and try again." }, statusCode: 429);
            async Task Wrong()
            {
                if (SignInGuard.Wrong(username) && user != null)
                    await alerts.Raise("warning", "Many wrong sign-in tries", $"Someone keeps trying to sign in as {username}. New addresses are blocked for 15 minutes. The last try came from {ip}.", null);
            }
            // Run the (deliberately slow) password check even when the username is unknown, so the
            // response time does not reveal whether an account exists.
            var passwordOk = Security.VerifyPassword(req.Password ?? "", user?.PasswordHash ?? DummyHash);
            if (user == null || !passwordOk)
            {
                audit.Log("login.failed", username, actor: username);
                await Wrong();
                await db.SaveChangesAsync();
                return Results.Json(new { error = "Wrong username or password." }, statusCode: 401);
            }
            if (user.Disabled) return await RefuseDisabled(user, db, audit);
            if (user.TotpEnabled)
            {
                if (string.IsNullOrWhiteSpace(req.Code))
                    return Results.Ok(new { needsCode = true });
                if (!SignInGuard.UseCode(user.Id, user.TotpSecret!, req.Code))
                {
                    audit.Log("login.failed_2fa", username, actor: username);
                    await Wrong();
                    await db.SaveChangesAsync();
                    return Results.Json(new { error = "That code is wrong, expired or already used. Wait for the next one.", needsCode = true }, statusCode: 401);
                }
            }
            SignInGuard.Clear(username);
            user.LastLoginAt = DateTime.UtcNow;
            audit.Log("login", username, actor: username);
            await db.SaveChangesAsync();
            await StartSession(ctx, db, user, req.Remember);
            return Results.Ok(ToDto(user));
        }).RequireRateLimiting("login");

        // ---- Forgot password: a link by email ----
        // Always the same answer, sent before the account is looked up.
        g.MapPost("/forgot", (ForgotRequest req, PasswordResets resets, HttpContext ctx) =>
        {
            var name = (req.Username ?? "").Trim().ToLowerInvariant();
            if (name.Length is 0 or > 200) return Results.BadRequest(new { error = "Type your username or work email." });
            resets.Request(name, ctx.Connection.RemoteIpAddress?.ToString());
            return Results.Ok(new { minutes = PasswordResets.Minutes });
        }).RequireRateLimiting("reset");

        g.MapPost("/reset/check", async (ResetRequest req, PasswordResets resets, MdmDb db) =>
            await resets.Find(req.Token, db) is { } u ? Results.Ok(new { username = u.Username }) : BadLink()).RequireRateLimiting("reset");

        g.MapPost("/reset", async (ResetRequest req, PasswordResets resets, MdmDb db, Audit audit, LiveHub live, HttpContext ctx) =>
        {
            if (await resets.Find(req.Token, db) is not { } u) return BadLink();
            if (SignInGuard.PasswordProblem(req.NewPassword, u.Username) is { } weak) return Results.BadRequest(new { error = weak });
            var (before, hash) = (u.PasswordHash, Security.HashPassword(req.NewPassword!));
            // Only if nobody used the same link a moment ago.
            if (await db.Users.Where(x => x.Id == u.Id && x.PasswordHash == before).ExecuteUpdateAsync(x => x.SetProperty(y => y.PasswordHash, hash)) != 1) return BadLink();
            await db.UserSessions.Where(x => x.UserId == u.Id && x.RevokedAt == null).ExecuteUpdateAsync(x => x.SetProperty(y => y.RevokedAt, DateTime.UtcNow));
            SignInGuard.Clear(u.Username);
            audit.Log("user.password_reset", u.Username, "with an email link", actor: u.Username);
            await db.SaveChangesAsync();
            live.AccessChanged(); // open pages of this user go to the sign-in page
            resets.Changed(u, ctx.Connection.RemoteIpAddress?.ToString());
            return Results.Ok(new { username = u.Username });
        }).RequireRateLimiting("reset");

        // ---- Two-factor sign-in (authenticator app) ----
        g.MapPost("/2fa/setup", async (ClaimsPrincipal principal, MdmDb db, SettingsStore settings) =>
        {
            var user = await db.Users.FirstAsync(u => u.Username == principal.UserName());
            if (user.TotpEnabled) return Results.BadRequest(new { error = "Two-factor sign-in is already on." });
            user.TotpSecret = Totp.NewSecret();
            await db.SaveChangesAsync();
            var issuer = await settings.Get(SettingKeys.OrganizationName) ?? "Prime Shield";
            var uri = Totp.Uri(issuer, user.Username, user.TotpSecret);
            using var gen = new QRCoder.QRCodeGenerator();
            using var data = gen.CreateQrCode(uri, QRCoder.QRCodeGenerator.ECCLevel.M);
            var png = new QRCoder.PngByteQRCode(data).GetGraphic(6);
            return Results.Ok(new { secret = user.TotpSecret, qr = "data:image/png;base64," + Convert.ToBase64String(png) });
        }).RequireAuthorization();

        g.MapPost("/2fa/enable", async (CodeRequest req, ClaimsPrincipal principal, MdmDb db, Audit audit) =>
        {
            var user = await db.Users.FirstAsync(u => u.Username == principal.UserName());
            if (user.TotpSecret == null || !Totp.Verify(user.TotpSecret, req.Code))
                return Results.BadRequest(new { error = "That code doesn't match. Check the time on your phone and try again." });
            user.TotpEnabled = true;
            audit.Log("user.2fa_enabled", user.Username);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization();

        g.MapPost("/2fa/disable", async (PasswordOnly req, ClaimsPrincipal principal, MdmDb db, Audit audit) =>
        {
            var user = await db.Users.FirstAsync(u => u.Username == principal.UserName());
            if (await WrongOwnPassword(req.Password, user, db, audit) is { } no) return no;
            user.TotpEnabled = false;
            user.TotpSecret = null;
            audit.Log("user.2fa_disabled", user.Username);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization();

        // ---- Microsoft Entra ID single sign-on ----
        g.MapGet("/sso/login", (HttpContext ctx, IConfiguration config) =>
        {
            if (!SsoEnabled(config)) return Results.NotFound();
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/api/auth/sso/complete" }, new[] { SsoScheme });
        });

        g.MapGet("/sso/complete", async (HttpContext ctx, MdmDb db, Audit audit, IConfiguration config) =>
        {
            var ext = await ctx.AuthenticateAsync(ExternalScheme);
            await ctx.SignOutAsync(ExternalScheme);
            if (!ext.Succeeded || ext.Principal == null) return Results.Redirect("/#/login?sso=failed");
            var p = ext.Principal;
            var email = (p.FindFirstValue("preferred_username") ?? p.FindFirstValue(ClaimTypes.Email) ?? p.FindFirstValue("email") ?? p.FindFirstValue(ClaimTypes.Upn) ?? "").Trim().ToLowerInvariant();
            if (email == "") return Results.Redirect("/#/login?sso=noemail");
            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email || u.Username == email);
            if (user == null)
            {
                var role = config["Mdm:EntraId:AutoProvisionRole"];
                if (role is not (Roles.Admin or Roles.Helpdesk or Roles.Viewer))
                {
                    audit.Log("login.sso_unknown_user", email, actor: email);
                    await db.SaveChangesAsync();
                    return Results.Redirect("/#/login?sso=notallowed");
                }
                user = new AdminUser
                {
                    Username = email, Email = email, Role = role,
                    DisplayName = p.FindFirstValue("name") ?? email,
                    PasswordHash = Security.HashPassword(Security.NewToken()) // unusable local password
                };
                db.Users.Add(user);
                audit.Log("user.sso_provisioned", email, role, actor: email);
            }
            if (user.Disabled)
            {
                await RefuseDisabled(user, db, audit);
                return Results.Redirect("/#/login?sso=disabled");
            }
            user.LastLoginAt = DateTime.UtcNow;
            audit.Log("login.sso", user.Username, actor: user.Username);
            await db.SaveChangesAsync();
            await StartSession(ctx, db, user);
            return Results.Redirect("/");
        });

        g.MapPost("/logout", async (HttpContext ctx, ClaimsPrincipal principal, MdmDb db) =>
        {
            if (principal.FindFirstValue(SessionClaim) is { } s && Guid.TryParse(s, out var sid))
                await db.UserSessions.Where(x => x.Id == sid && x.RevokedAt == null)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.RevokedAt, DateTime.UtcNow));
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok();
        });

        g.MapGet("/me", async (ClaimsPrincipal principal, MdmDb db, SettingsStore settings) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == principal.UserName());
            if (user == null) return Results.Unauthorized();
            return Results.Ok(new
            {
                user = ToDto(user),
                permissions = await Permissions.Load(db, user),
                planName = user.AccessPlanId == null ? user.Role : (await db.AccessPlans.FindAsync(user.AccessPlanId))?.Name ?? "No plan",
                organizationName = await settings.Get(SettingKeys.OrganizationName) ?? "My Organization"
            });
        }).RequireAuthorization();

        g.MapPost("/password", async (ChangePasswordRequest req, ClaimsPrincipal principal, MdmDb db, Audit audit, HttpContext ctx) =>
        {
            var user = await db.Users.FirstAsync(u => u.Username == principal.UserName());
            if (await WrongOwnPassword(req.CurrentPassword, user, db, audit) is { } no) return no;
            if (SignInGuard.PasswordProblem(req.NewPassword, user.Username) is { } weak) return Results.BadRequest(new { error = weak });
            user.PasswordHash = Security.HashPassword(req.NewPassword);
            audit.Log("user.password_changed", user.Username);
            await db.SaveChangesAsync();
            await RenewSession(ctx, user); // every other session is signed out
            return Results.Ok();
        }).RequireAuthorization();
    }

    /// <summary>Only reached with a correct password or Microsoft sign-in, so it gives nothing away about other accounts.</summary>
    static async Task<IResult> RefuseDisabled(AdminUser user, MdmDb db, Audit audit)
    {
        audit.Log("login.blocked", user.Username, "account is turned off", actor: user.Username);
        await db.SaveChangesAsync();
        return Results.Json(new { error = "This account is turned off. Ask an admin to turn it on." }, statusCode: 403);
    }

    static IResult BadLink() => Results.BadRequest(new { error = "This link has expired or was already used. Ask for a new one." });

    /// <summary>For signed-in users who must type their password again. Someone at an unlocked computer must not be able to guess it.</summary>
    static async Task<IResult?> WrongOwnPassword(string? password, AdminUser user, MdmDb db, Audit audit)
    {
        var key = "own:" + user.Username;
        if (SignInGuard.Blocked(key)) return Results.Json(new { error = "Too many wrong tries. Wait 15 minutes and try again." }, statusCode: 429);
        if (Security.VerifyPassword(password ?? "", user.PasswordHash)) { SignInGuard.Clear(key); return null; }
        SignInGuard.Wrong(key);
        audit.Log("user.wrong_password", user.Username);
        await db.SaveChangesAsync();
        return Results.BadRequest(new { error = "Current password is wrong." });
    }

    // A throwaway hash the login path verifies against when the username is unknown, so a bad
    // username costs the same time as a bad password and cannot be told apart.
    private static readonly string DummyHash = Security.HashPassword(Security.NewToken());

    public const string SsoScheme = "entra";
    public const string ExternalScheme = "external";

    public static bool SsoEnabled(IConfiguration config) =>
        !string.IsNullOrWhiteSpace(config["Mdm:EntraId:TenantId"]) && !string.IsNullOrWhiteSpace(config["Mdm:EntraId:ClientId"]);

    public static object ToDto(AdminUser u) => new
    {
        u.Id, u.Username, u.DisplayName, u.Role, u.Email, u.AllowedGroups, u.AccessPlanId, u.Disabled,
        Allow = Permissions.Split(u.AllowPermissions), Block = Permissions.Split(u.BlockPermissions), TwoFactor = u.TotpEnabled, u.CreatedAt, u.LastLoginAt
    };

    public const string StampClaim = "pwd_stamp";

    /// <summary>Changes whenever the password does, which is what signs out the user's other sessions.</summary>
    public static string Stamp(AdminUser user) => Security.Sha256Hex(user.PasswordHash)[..16];

    /// <summary>Renews the current session after its own user changed the password, keeping "remember me" as it was.</summary>
    public static async Task RenewSession(HttpContext ctx, AdminUser user)
    {
        var current = await ctx.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var sid = current.Principal?.FindFirstValue(SessionClaim) is { } s && Guid.TryParse(s, out var g) ? g : (Guid?)null;
        await SignIn(ctx, user, current.Properties?.IsPersistent ?? false, sid);
    }

    public const string SessionClaim = "sid";

    public static async Task SignIn(HttpContext ctx, AdminUser user, bool persistent = true, Guid? sessionId = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role),
            new("display_name", user.DisplayName),
            new(Scope.GroupsClaim, user.AllowedGroups ?? ""),
            new(StampClaim, Stamp(user))
        };
        if (sessionId is Guid sid) claims.Add(new Claim(SessionClaim, sid.ToString()));
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = persistent });
    }

    /// <summary>Records a new sign-in session (for the "signed-in devices" list) and issues the cookie bound to it.</summary>
    public static async Task StartSession(HttpContext ctx, MdmDb db, AdminUser user, bool persistent = true)
    {
        var session = new UserSession
        {
            UserId = user.Id,
            UserAgent = ctx.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua[..Math.Min(ua.Length, 400)] : null,
            Ip = ctx.Connection.RemoteIpAddress?.ToString()
        };
        db.UserSessions.Add(session);
        await db.SaveChangesAsync();
        await SignIn(ctx, user, persistent, session.Id);
    }
}
