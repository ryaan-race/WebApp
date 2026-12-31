using System.Security.Cryptography;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class AppsApi
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/apps").RequireAuthorization();

        g.MapGet("/", async (MdmDb db) => await db.Apps.OrderBy(a => a.Name).ToListAsync()).RequireAuthorization(Permissions.Library);

        g.MapPost("/", async (HttpRequest request, MdmDb db, StoragePaths paths, Audit audit) =>
        {
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            var name = form["name"].ToString().Trim();
            var package = form["packageName"].ToString().Trim();
            if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Choose an APK file." });
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(package))
                return Results.BadRequest(new { error = "App name and package name are required." });
            if (!System.Text.RegularExpressions.Regex.IsMatch(package, @"^[a-zA-Z][\w]*(\.[a-zA-Z][\w]*)+$"))
                return Results.BadRequest(new { error = "Package name looks wrong (example: com.company.app)." });

            var stored = $"{Guid.NewGuid():N}.apk";
            var path = Path.Combine(paths.Apps, stored);
            await using (var fs = File.Create(path)) await file.CopyToAsync(fs);
            byte[] hash;
            await using (var fs = File.OpenRead(path)) hash = await SHA256.HashDataAsync(fs);
            // An APK is a ZIP file; reject anything else early.
            await using (var fs = File.OpenRead(path))
            {
                var magic = new byte[2];
                if (await fs.ReadAsync(magic) < 2 || magic[0] != 'P' || magic[1] != 'K')
                {
                    fs.Close();
                    File.Delete(path);
                    return Results.BadRequest(new { error = "That file is not an APK." });
                }
            }

            var entry = new ManagedApp
            {
                Name = name, PackageName = package,
                VersionName = form["versionName"].ToString().Trim() is { Length: > 0 } v ? v : null,
                VersionCode = int.TryParse(form["versionCode"], out var vc) ? vc : null,
                FileName = stored, SizeBytes = file.Length, Sha256 = Convert.ToHexString(hash).ToLowerInvariant()
            };
            db.Apps.Add(entry);
            audit.Log("app.uploaded", $"{name} ({package})", entry.VersionName);
            await db.SaveChangesAsync();
            return Results.Ok(entry);
        }).RequireAuthorization(Permissions.LibraryManage).DisableAntiforgery().MaxBody(BodyLimits.Apk);

        g.MapDelete("/{id:int}", async (int id, MdmDb db, StoragePaths paths, Audit audit) =>
        {
            var a = await db.Apps.FindAsync(id);
            if (a == null) return Results.NotFound();
            var path = Path.Combine(paths.Apps, a.FileName);
            if (File.Exists(path)) File.Delete(path);
            db.Apps.Remove(a);
            audit.Log("app.deleted", $"{a.Name} ({a.PackageName})");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.LibraryManage);

        g.MapGet("/{id:int}/download", async (int id, MdmDb db, StoragePaths paths) =>
        {
            var a = await db.Apps.FindAsync(id);
            if (a == null) return Results.NotFound();
            if (!File.Exists(Path.Combine(paths.Apps, a.FileName))) return Results.NotFound(new { error = "The file is no longer on the server. Please upload it again." });
            return Results.File(Path.Combine(paths.Apps, a.FileName), "application/vnd.android.package-archive", $"{a.PackageName}.apk");
        }).RequireAuthorization(Permissions.Library);
    }
}
