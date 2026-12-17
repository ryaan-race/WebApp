using System.Security.Claims;
using System.Security.Cryptography;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class AdminApi
{
    public record CreateUserRequest(string Username, string? DisplayName, string Password, string Role);
    public record SettingsRequest(string? OrganizationName, string? PublicBaseUrl);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapGet("/audit", async (MdmDb db, string? search, int? page) =>
        {
            var q = db.Audit.AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.ToLower();
                q = q.Where(a => a.Action.ToLower().Contains(s) || a.Actor.ToLower().Contains(s) || (a.Target ?? "").ToLower().Contains(s));
            }
            var p = Math.Max(1, page ?? 1);
            return new { total = await q.CountAsync(), items = await q.OrderByDescending(a => a.Id).Skip((p - 1) * 50).Take(50).ToListAsync() };
        });

        // ---- Users ----
        g.MapGet("/users", async (MdmDb db) => (await db.Users.OrderBy(u => u.Username).ToListAsync()).Select(AuthApi.ToDto))
            .RequireAuthorization(Roles.Admin);

        g.MapPost("/users", async (CreateUserRequest req, MdmDb db, Audit audit) =>
        {
            var username = (req.Username ?? "").Trim().ToLowerInvariant();
            if (username.Length < 3) return Results.BadRequest(new { error = "Username must be at least 3 characters." });
            if (!AuthApi.IsStrongPassword(req.Password)) return Results.BadRequest(new { error = "Password must be at least 10 characters." });
            if (req.Role is not (Roles.Admin or Roles.Viewer)) return Results.BadRequest(new { error = "Role must be Admin or Viewer." });
            if (await db.Users.AnyAsync(u => u.Username == username)) return Results.Conflict(new { error = "That username is taken." });
            var u = new AdminUser
            {
                Username = username, DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? username : req.DisplayName.Trim(),
                PasswordHash = Security.HashPassword(req.Password), Role = req.Role
            };
            db.Users.Add(u);
            audit.Log("user.created", username, req.Role);
            await db.SaveChangesAsync();
            return Results.Ok(AuthApi.ToDto(u));
        }).RequireAuthorization(Roles.Admin);

        g.MapDelete("/users/{id:int}", async (int id, MdmDb db, Audit audit, ClaimsPrincipal me) =>
        {
            var u = await db.Users.FindAsync(id);
            if (u == null) return Results.NotFound();
            if (u.Username == me.UserName()) return Results.BadRequest(new { error = "You cannot delete your own account." });
            db.Users.Remove(u);
            audit.Log("user.deleted", u.Username);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // ---- Settings & agent APK ----
        g.MapGet("/settings", async (SettingsStore s, HttpContext ctx, IConfiguration config, StoragePaths paths) => new
        {
            organizationName = await s.Get(SettingKeys.OrganizationName),
            publicBaseUrl = await s.Get(SettingKeys.PublicBaseUrl),
            effectiveBaseUrl = await ctx.BaseUrl(s, config),
            agent = new
            {
                uploaded = File.Exists(paths.AgentApk),
                sha256 = await s.Get(SettingKeys.AgentApkSha256),
                version = await s.Get(SettingKeys.AgentApkVersion),
                uploadedAt = await s.Get(SettingKeys.AgentApkUploadedAt),
                packageName = AgentInfo.PackageName,
                adminComponent = AgentInfo.AdminComponent
            }
        });

        g.MapPut("/settings", async (SettingsRequest req, SettingsStore s, MdmDb db, Audit audit) =>
        {
            var url = req.PublicBaseUrl?.Trim().TrimEnd('/');
            if (!string.IsNullOrEmpty(url) && !Uri.TryCreate(url, UriKind.Absolute, out _))
                return Results.BadRequest(new { error = "Public URL must be a full address like https://mdm.example.com" });
            await s.Set(SettingKeys.OrganizationName, req.OrganizationName?.Trim());
            await s.Set(SettingKeys.PublicBaseUrl, string.IsNullOrEmpty(url) ? null : url);
            audit.Log("settings.updated");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapPost("/settings/agent-apk", async (HttpRequest request, StoragePaths paths, SettingsStore s, MdmDb db, Audit audit) =>
        {
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Choose the agent APK file." });
            var tmp = paths.AgentApk + ".upload";
            await using (var fs = File.Create(tmp)) await file.CopyToAsync(fs);
            byte[] hash;
            await using (var fs = File.OpenRead(tmp)) hash = await SHA256.HashDataAsync(fs);
            File.Move(tmp, paths.AgentApk, overwrite: true);
            // Android expects the URL-safe base64 SHA-256 of the APK file in the provisioning QR code.
            await s.Set(SettingKeys.AgentApkSha256, Security.Base64Url(hash));
            await s.Set(SettingKeys.AgentApkVersion, form["version"].ToString().Trim() is { Length: > 0 } v ? v : null);
            await s.Set(SettingKeys.AgentApkUploadedAt, DateTime.UtcNow.ToString("o"));
            audit.Log("agent.uploaded", AgentInfo.PackageName, form["version"]);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin).DisableAntiforgery();
    }
}
