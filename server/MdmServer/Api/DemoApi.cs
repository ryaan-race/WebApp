using System.Security.Claims;
using System.Text.RegularExpressions;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>
/// The client demo at /demo and the logins for it. A demo login opens only the demo, which runs on made-up data in
/// the visitor's browser: it is a separate table and a separate cookie, so it can never sign in to the console.
/// </summary>
public static partial class DemoApi
{
    const string Cookie = "mdm_demo";
    const int MaxHours = 90 * 24, MaxLogins = 200;
    static readonly string DummyHash = Security.HashPassword("no such demo login");

    // Everything in Demo/ is served from here, never as a public static file.
    static readonly Dictionary<string, (string File, string Type)> Files = new()
    {
        ["demo.js"] = ("demo.js", "text/javascript"), ["demo.css"] = ("demo.css", "text/css"), ["data.json"] = ("data.json", "application/json")
    };

    public record CreateRequest(string? Name, string? Username, string? Password, int Hours);
    public record HoursRequest(int Hours);
    public record LoginRequest(string? Username, string? Password);

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,39}$")] private static partial Regex UsernamePattern();

    static object ToDto(DemoLogin d) => new
    {
        d.Id, d.Name, d.Username, d.CreatedAt, d.CreatedBy, d.ExpiresAt, d.LastLoginAt, d.LoginCount,
        status = d.Stopped ? "stopped" : d.ExpiresAt <= DateTime.UtcNow ? "expired" : "active"
    };

    static bool Open(DemoLogin d) => !d.Stopped && d.ExpiresAt > DateTime.UtcNow;
    // Part of the cookie, so a new password signs out whoever used the old one.
    static string Stamp(DemoLogin d) => Security.Sha256Hex(d.PasswordHash)[..16];
    static string NewPassword()
    {
        const string abc = "abcdefghjkmnpqrstuvwxyz23456789"; // no look-alikes: these are read out and typed on phones
        return string.Join("-", Enumerable.Range(0, 3).Select(_ => System.Security.Cryptography.RandomNumberGenerator.GetString(abc, 4)));
    }

    public static void Map(WebApplication app)
    {
        var dir = Path.Combine(app.Environment.ContentRootPath, "Demo");
        var protector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("demo-login");
        var insecure = app.Configuration.GetValue<bool>("Mdm:AllowInsecureCookies");

        // The demo login behind the request, or null. Looked up every time, so stopping or expiry works at once.
        async Task<DemoLogin?> Visitor(HttpContext ctx, MdmDb db)
        {
            if (ctx.Request.Cookies[Cookie] is not { Length: > 0 } raw) return null;
            string[] parts;
            try { parts = protector.Unprotect(raw).Split(':'); } catch { return null; }
            if (parts.Length != 2 || !int.TryParse(parts[0], out var id)) return null;
            var d = await db.DemoLogins.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            return d != null && Open(d) && Stamp(d) == parts[1] ? d : null;
        }
        static bool IsAdmin(HttpContext ctx) => ctx.User.Identity?.IsAuthenticated == true && ctx.User.IsInRole(Roles.Admin);

        app.MapGet("/demo", async (HttpContext ctx, MdmDb db) =>
        {
            var ok = IsAdmin(ctx) || await Visitor(ctx, db) != null;
            ctx.Response.Headers.CacheControl = "no-store";
            if (ok) return Results.File(Path.Combine(dir, "demo.html"), "text/html; charset=utf-8");
            await ctx.SendPage("demo-login.html");
            return Results.Empty;
        });
        app.MapGet("/demo/{file}", async (string file, HttpContext ctx, MdmDb db) =>
        {
            if (!Files.TryGetValue(file, out var f)) return Results.NotFound();
            if (!IsAdmin(ctx) && await Visitor(ctx, db) == null) return Results.Unauthorized();
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(Path.Combine(dir, f.File), f.Type + "; charset=utf-8");
        });

        var p = app.MapGroup("/api/demo");
        p.MapPost("/login", async (LoginRequest req, HttpContext ctx, MdmDb db, Audit audit) =>
        {
            var username = (req.Username ?? "").Trim().ToLowerInvariant();
            var d = await db.DemoLogins.FirstOrDefaultAsync(x => x.Username == username);
            var ok = Security.VerifyPassword(req.Password ?? "", d?.PasswordHash ?? DummyHash);
            if (d == null || !ok)
            {
                audit.Log("demo.login_failed", username.Length > 40 ? username[..40] : username, actor: "demo visitor");
                await db.SaveChangesAsync();
                return Results.Json(new { error = "Wrong username or password." }, statusCode: 401);
            }
            if (!Open(d)) return Results.Json(new { error = "Your demo time has ended. Please ask your contact for more time." }, statusCode: 403);
            d.LastLoginAt = DateTime.UtcNow; d.LoginCount++;
            audit.Log("demo.login", d.Name, actor: "demo visitor");
            await db.SaveChangesAsync();
            ctx.Response.Cookies.Append(Cookie, protector.Protect($"{d.Id}:{Stamp(d)}"), new CookieOptions
            {
                HttpOnly = true, Secure = !insecure, SameSite = SameSiteMode.Lax, Expires = d.ExpiresAt, IsEssential = true
            });
            return Results.Ok(new { d.ExpiresAt });
        }).RequireRateLimiting("demo-login");
        p.MapGet("/session", async (HttpContext ctx, MdmDb db) =>
            await Visitor(ctx, db) is { } d ? Results.Ok(new { d.Name, expiresAt = (DateTime?)d.ExpiresAt })
            : IsAdmin(ctx) ? Results.Ok(new { name = "Admin preview", expiresAt = (DateTime?)null }) : Results.Unauthorized());
        p.MapPost("/logout", (HttpContext ctx) => { ctx.Response.Cookies.Delete(Cookie); return Results.Ok(); });

        // ---- Demo access page, admins only ----
        var g = app.MapGroup("/api/demo-access").RequireAuthorization(Roles.Admin);
        g.MapGet("/", async (MdmDb db) => (await db.DemoLogins.AsNoTracking().OrderByDescending(d => d.Id).ToListAsync()).Select(ToDto));
        g.MapPost("/", async (CreateRequest req, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var name = (req.Name ?? "").Trim();
            if (name.Length is 0 or > 80) return Results.BadRequest(new { error = "Enter the client's name, up to 80 characters." });
            if (HoursError(req.Hours) is { } he) return Results.BadRequest(new { error = he });
            var username = (req.Username ?? "").Trim().ToLowerInvariant();
            if (!UsernamePattern().IsMatch(username)) return Results.BadRequest(new { error = "The username needs 3 to 40 letters, numbers, dots or dashes." });
            var password = string.IsNullOrWhiteSpace(req.Password) ? NewPassword() : req.Password.Trim();
            if (password.Length is < 8 or > 100) return Results.BadRequest(new { error = "The password needs at least 8 characters." });
            if (await db.DemoLogins.AnyAsync(d => d.Username == username)) return Results.BadRequest(new { error = "That username is already used for another demo login." });
            if (await db.DemoLogins.CountAsync() >= MaxLogins) return Results.BadRequest(new { error = $"There are already {MaxLogins} demo logins. Delete old ones first." });
            var d = new DemoLogin { Name = name, Username = username, PasswordHash = Security.HashPassword(password), ExpiresAt = DateTime.UtcNow.AddHours(req.Hours), CreatedBy = user.UserName() };
            db.DemoLogins.Add(d);
            audit.Log("demo.access_created", name, $"{username}, {req.Hours} h");
            await db.SaveChangesAsync();
            return Results.Ok(new { login = ToDto(d), password });
        });
        g.MapPost("/{id:int}/extend", async (int id, HoursRequest req, MdmDb db, Audit audit) =>
        {
            if (HoursError(req.Hours) is { } he) return Results.BadRequest(new { error = he });
            if (await db.DemoLogins.FindAsync(id) is not { } d) return Results.NotFound();
            var from = Open(d) ? d.ExpiresAt : DateTime.UtcNow;
            var until = from.AddHours(req.Hours);
            if (until > DateTime.UtcNow.AddHours(MaxHours)) return Results.BadRequest(new { error = "Demo access can last 90 days at most." });
            d.ExpiresAt = until; d.Stopped = false;
            audit.Log("demo.access_extended", d.Name, $"{req.Hours} h");
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(d));
        });
        g.MapPost("/{id:int}/stop", async (int id, MdmDb db, Audit audit) =>
        {
            if (await db.DemoLogins.FindAsync(id) is not { } d) return Results.NotFound();
            d.Stopped = true;
            audit.Log("demo.access_stopped", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(d));
        });
        g.MapPost("/{id:int}/password", async (int id, MdmDb db, Audit audit) =>
        {
            if (await db.DemoLogins.FindAsync(id) is not { } d) return Results.NotFound();
            var password = NewPassword();
            d.PasswordHash = Security.HashPassword(password);
            audit.Log("demo.password_reset", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok(new { login = ToDto(d), password });
        });
        g.MapDelete("/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            if (await db.DemoLogins.FindAsync(id) is not { } d) return Results.NotFound();
            db.DemoLogins.Remove(d);
            audit.Log("demo.access_deleted", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    static string? HoursError(int hours) => hours is < 1 or > MaxHours ? "Choose a time between 1 hour and 90 days." : null;
}
