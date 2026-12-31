using System.Security.Cryptography;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>The content library: files (documents, images, PDFs…) that admins push to devices.
/// Delivery is transparent — the device saves the file to Downloads and shows a notification.</summary>
public static class ContentApi
{
    const long MaxBytes = 100L * 1024 * 1024; // 100 MB per file

    static object ToDto(ManagedFile f) => new
    {
        f.Id, f.Name, f.Description, f.ContentType, f.SizeBytes, f.Sha256, f.UploadedBy, f.UploadedAt,
        FileName = Path.GetFileName(f.FileName)
    };

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/content").RequireAuthorization();

        g.MapGet("/", async (MdmDb db) =>
            (await db.Files.OrderByDescending(f => f.UploadedAt).ToListAsync()).Select(ToDto)).RequireAuthorization(Permissions.Library);

        g.MapPost("/", async (HttpRequest request, MdmDb db, StoragePaths paths, Audit audit, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            var name = form["name"].ToString().Trim();
            if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Choose a file." });
            if (file.Length > MaxBytes) return Results.BadRequest(new { error = "File is larger than 100 MB." });
            if (string.IsNullOrEmpty(name)) name = file.FileName;
            if (string.IsNullOrEmpty(name)) return Results.BadRequest(new { error = "A name is required." });

            var ext = Path.GetExtension(file.FileName);
            var stored = $"{Guid.NewGuid():N}{ext}";
            var path = Path.Combine(paths.Files, stored);
            await using (var fs = File.Create(path)) await file.CopyToAsync(fs);
            byte[] hash;
            await using (var fsh = File.OpenRead(path)) hash = await SHA256.HashDataAsync(fsh);

            var entry = new ManagedFile
            {
                Name = name,
                Description = form["description"].ToString().Trim() is { Length: > 0 } d ? d : null,
                FileName = stored,
                ContentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType,
                SizeBytes = file.Length,
                Sha256 = Convert.ToHexString(hash).ToLowerInvariant(),
                UploadedBy = user.UserName()
            };
            db.Files.Add(entry);
            audit.Log("content.uploaded", name, $"{file.Length} bytes");
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(entry));
        }).RequireAuthorization(Permissions.LibraryManage).DisableAntiforgery().MaxBody(BodyLimits.Content);

        g.MapDelete("/{id:int}", async (int id, MdmDb db, StoragePaths paths, Audit audit) =>
        {
            var f = await db.Files.FindAsync(id);
            if (f == null) return Results.NotFound();
            var path = Path.Combine(paths.Files, f.FileName);
            if (File.Exists(path)) File.Delete(path);
            db.Files.Remove(f);
            audit.Log("content.deleted", f.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.LibraryManage);

        g.MapGet("/{id:int}/download", async (int id, MdmDb db, StoragePaths paths) =>
        {
            var f = await db.Files.FindAsync(id);
            if (f == null) return Results.NotFound();
            if (!File.Exists(Path.Combine(paths.Files, f.FileName))) return Results.NotFound(new { error = "The file is no longer on the server. Please upload it again." });
            return Results.File(Path.Combine(paths.Files, f.FileName), f.ContentType, DownloadName(f), enableRangeProcessing: true);
        }).RequireAuthorization(Permissions.Library);
    }

    /// <summary>A sensible download file name: the admin's name plus the stored extension.</summary>
    public static string DownloadName(ManagedFile f)
    {
        var ext = Path.GetExtension(f.FileName);
        var baseName = string.Concat(f.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
        if (string.IsNullOrEmpty(baseName)) baseName = "file";
        return baseName.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? baseName : baseName + ext;
    }
}
