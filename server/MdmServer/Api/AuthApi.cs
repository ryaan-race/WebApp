using System.Security.Claims;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class AuthApi
{
    public record LoginRequest(string Username, string Password);
    public record SetupRequest(string Username, string Password, string? DisplayName, string? OrganizationName);
    public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/auth");

        g.MapGet("/setup-status", async (MdmDb db) => new { needsSetup = !await db.Users.AnyAsync() });

        // First-run: create the first administrator. Only works while no users exist.
        g.MapPost("/setup", async (SetupRequest req, MdmDb db, Audit audit, SettingsStore settings, HttpContext ctx) =>
        {
            if (await db.Users.AnyAsync()) return Results.Conflict(new { error = "Setup has already been completed." });
            if (string.IsNullOrWhiteSpace(req.Username) || !IsStrongPassword(req.Password))
                return Results.BadRequest(new { error = "Choose a username and a password of at least 10 characters." });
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
            await SignIn(ctx, user);
            return Results.Ok(ToDto(user));
        });

        g.MapPost("/login", async (LoginRequest req, MdmDb db, Audit audit, HttpContext ctx) =>
        {
            var username = (req.Username ?? "").Trim().ToLowerInvariant();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username);
            if (user == null || !Security.VerifyPassword(req.Password ?? "", user.PasswordHash))
            {
                audit.Log("login.failed", username, actor: username);
                await db.SaveChangesAsync();
                return Results.Json(new { error = "Wrong username or password." }, statusCode: 401);
            }
            user.LastLoginAt = DateTime.UtcNow;
            audit.Log("login", username, actor: username);
            await db.SaveChangesAsync();
            await SignIn(ctx, user);
            return Results.Ok(ToDto(user));
        }).RequireRateLimiting("login");

        g.MapPost("/logout", async (HttpContext ctx) =>
        {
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
                organizationName = await settings.Get(SettingKeys.OrganizationName) ?? "My Organization"
            });
        }).RequireAuthorization();

        g.MapPost("/password", async (ChangePasswordRequest req, ClaimsPrincipal principal, MdmDb db, Audit audit) =>
        {
            var user = await db.Users.FirstAsync(u => u.Username == principal.UserName());
            if (!Security.VerifyPassword(req.CurrentPassword, user.PasswordHash))
                return Results.BadRequest(new { error = "Current password is wrong." });
            if (!IsStrongPassword(req.NewPassword))
                return Results.BadRequest(new { error = "New password must be at least 10 characters." });
            user.PasswordHash = Security.HashPassword(req.NewPassword);
            audit.Log("user.password_changed", user.Username);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization();
    }

    public static bool IsStrongPassword(string? p) => !string.IsNullOrEmpty(p) && p.Length >= 10;

    public static object ToDto(AdminUser u) => new { u.Id, u.Username, u.DisplayName, u.Role, u.CreatedAt, u.LastLoginAt };

    private static async Task SignIn(HttpContext ctx, AdminUser user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role),
            new("display_name", user.DisplayName)
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true });
    }
}
