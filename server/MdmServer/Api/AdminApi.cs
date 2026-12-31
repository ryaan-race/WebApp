using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class AdminApi
{
    public record CreateUserRequest(string Username, string? DisplayName, string Password, string? Role, string? Email, string? AllowedGroups,
        int? AccessPlanId = null, List<string>? Allow = null, List<string>? Block = null, bool Disabled = false);
    public record UpdateUserRequest(string? DisplayName, string? Role, string? Email, string? AllowedGroups, bool ResetTwoFactor = false, string? NewPassword = null,
        int? AccessPlanId = null, List<string>? Allow = null, List<string>? Block = null, bool Disabled = false);
    public record SettingsRequest(string? OrganizationName, string? PublicBaseUrl, string? WebhookUrl,
        string? WebhookType, string? AlertMinSeverity,
        string? SmtpHost, string? SmtpPort, string? SmtpUser, string? SmtpPassword, string? SmtpFrom, string? SmtpTo, bool? SmtpUseSsl,
        string? SiemWebhookUrl, string? BrandName, string? BrandAccent);
    public record TestEmailRequest(string? To);
    public record CompanyRequest(string? Name, string? Address, string? Phone, string? Email, string? Website);
    public record ItContactRequest(string? Name, string? Phone, string? Email);
    public record AgentRolloutTestRequest(List<Guid>? DeviceIds);

    static string? CleanGroups(string? g) =>
        string.IsNullOrWhiteSpace(g) ? null : string.Join(",", g.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct());

    /// <summary>Puts a user on a built-in or custom plan with their own allow and block lists. Returns an error, or null.</summary>
    static async Task<string?> SetAccess(AdminUser u, MdmDb db, string? role, int? planId, List<string>? allow, List<string>? block, string? groups, bool disabled)
    {
        if (planId != null)
        {
            if (!await db.AccessPlans.AnyAsync(p => p.Id == planId)) return "That access plan no longer exists.";
            u.Role = Roles.Viewer;
        }
        else
        {
            if (role == null || !Roles.All.Contains(role)) return "Choose an access plan.";
            u.Role = role;
        }
        u.AccessPlanId = planId;
        // Admins can always do everything, so personal rules would only mislead.
        var admin = u.Role == Roles.Admin;
        u.BlockPermissions = admin ? null : Permissions.Join(block);
        u.AllowPermissions = admin ? null : Permissions.Join((allow ?? []).Except(block ?? []));
        u.AllowedGroups = CleanGroups(groups);
        u.Disabled = disabled;
        return null;
    }

    static async Task<string> DescribeAccess(AdminUser u, MdmDb db) =>
        $"plan {(u.AccessPlanId == null ? u.Role : (await db.AccessPlans.FindAsync(u.AccessPlanId))?.Name)}, groups {u.AllowedGroups ?? "all"}" +
        (u.AllowPermissions == null ? "" : $", allowed: {u.AllowPermissions}") + (u.BlockPermissions == null ? "" : $", blocked: {u.BlockPermissions}") +
        (u.Disabled ? ", sign-in off" : "");

    public static void Map(WebApplication app)
    {
        // ---- Public branding (needed by the login screen, before sign-in) ----
        app.MapGet("/api/branding", async (SettingsStore s, StoragePaths paths) => new
        {
            name = await s.Get(SettingKeys.BrandName),
            accent = await s.Get(SettingKeys.BrandAccent),
            organizationName = await s.Get(SettingKeys.OrganizationName),
            hasLogo = File.Exists(paths.BrandLogo),
            logoVersion = await s.Get(SettingKeys.BrandLogoAt)
        });

        app.MapGet("/brand/logo", async (StoragePaths paths, SettingsStore s) =>
            File.Exists(paths.BrandLogo) ? Results.File(paths.BrandLogo, await s.Get(SettingKeys.BrandLogoType) ?? "image/png") : Results.NotFound());

        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapGet("/audit", async (MdmDb db, ClaimsPrincipal user, string? search, int? page) =>
        {
            if (Scope.Groups(user) != null) return Results.Json(new { error = "The audit log is only for users who can see all devices." }, statusCode: 403);
            var q = db.Audit.AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.ToLower();
                q = q.Where(a => a.Action.ToLower().Contains(s) || a.Actor.ToLower().Contains(s) || (a.Target ?? "").ToLower().Contains(s));
            }
            var p = Math.Max(1, page ?? 1);
            return Results.Ok(new { total = await q.CountAsync(), items = await q.OrderByDescending(a => a.Id).Skip((p - 1) * 50).Take(50).ToListAsync() });
        }).RequireAuthorization(Permissions.AuditLog);

        // ---- Users ----
        g.MapGet("/users", async (MdmDb db) => (await db.Users.OrderBy(u => u.Username).ToListAsync()).Select(AuthApi.ToDto))
            .RequireAuthorization(Roles.Admin);

        g.MapPost("/users", async (CreateUserRequest req, MdmDb db, Audit audit) =>
        {
            var username = (req.Username ?? "").Trim().ToLowerInvariant();
            if (username.Length < 3) return Results.BadRequest(new { error = "Username must be at least 3 characters." });
            if (SignInGuard.PasswordProblem(req.Password, username) is { } weak) return Results.BadRequest(new { error = weak });
            if (await db.Users.AnyAsync(u => u.Username == username)) return Results.Conflict(new { error = "That username is taken." });
            if (Emails.Error(req.Email) is { } mailError) return Results.BadRequest(new { error = mailError });
            var u = new AdminUser
            {
                Username = username, DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? username : req.DisplayName.Trim(),
                PasswordHash = Security.HashPassword(req.Password),
                Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim().ToLowerInvariant()
            };
            if (await SetAccess(u, db, req.Role, req.AccessPlanId, req.Allow, req.Block, req.AllowedGroups, req.Disabled) is { } error)
                return Results.BadRequest(new { error });
            db.Users.Add(u);
            audit.Log("user.created", username, await DescribeAccess(u, db));
            await db.SaveChangesAsync();
            return Results.Ok(AuthApi.ToDto(u));
        }).RequireAuthorization(Roles.Admin);

        g.MapPut("/users/{id:int}", async (int id, UpdateUserRequest req, MdmDb db, Audit audit, ClaimsPrincipal me, LiveHub live, HttpContext ctx) =>
        {
            var u = await db.Users.FindAsync(id);
            if (u == null) return Results.NotFound();
            if (u.Username == me.UserName() && (req.Role != Roles.Admin || req.AccessPlanId != null || req.Disabled || CleanGroups(req.AllowedGroups) != null))
                return Results.BadRequest(new { error = "You cannot remove your own admin rights." });
            if (!string.IsNullOrEmpty(req.NewPassword) && SignInGuard.PasswordProblem(req.NewPassword, u.Username) is { } weak)
                return Results.BadRequest(new { error = weak });
            if (Emails.Error(req.Email) is { } mailError) return Results.BadRequest(new { error = mailError });
            u.DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? u.DisplayName : req.DisplayName.Trim();
            if (await SetAccess(u, db, req.Role, req.AccessPlanId, req.Allow, req.Block, req.AllowedGroups, req.Disabled) is { } error)
                return Results.BadRequest(new { error });
            u.Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim().ToLowerInvariant();
            if (req.ResetTwoFactor) { u.TotpEnabled = false; u.TotpSecret = null; }
            if (!string.IsNullOrEmpty(req.NewPassword)) u.PasswordHash = Security.HashPassword(req.NewPassword);
            audit.Log("user.updated", u.Username, $"{await DescribeAccess(u, db)}{(req.ResetTwoFactor ? ", 2FA reset" : "")}{(string.IsNullOrEmpty(req.NewPassword) ? "" : ", password reset")}");
            await db.SaveChangesAsync();
            // An admin resetting their own password here stays signed in on this browser. No access event in that
            // case: it would make this page re-check itself with the old cookie, before the new one arrives.
            if (u.Username == me.UserName() && !string.IsNullOrEmpty(req.NewPassword)) await AuthApi.RenewSession(ctx, u);
            else live.AccessChanged();
            return Results.Ok(AuthApi.ToDto(u));
        }).RequireAuthorization(Roles.Admin);

        g.MapDelete("/users/{id:int}", async (int id, MdmDb db, Audit audit, ClaimsPrincipal me, LiveHub live) =>
        {
            var u = await db.Users.FindAsync(id);
            if (u == null) return Results.NotFound();
            if (u.Username == me.UserName()) return Results.BadRequest(new { error = "You cannot delete your own account." });
            db.Users.Remove(u);
            audit.Log("user.deleted", u.Username);
            await db.SaveChangesAsync();
            live.AccessChanged();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // ---- Settings & agent APK ----
        g.MapGet("/settings", async (SettingsStore s, HttpContext ctx, IConfiguration config, StoragePaths paths, Firebase fb, ClaimsPrincipal user) => new
        {
            organizationName = await s.Get(SettingKeys.OrganizationName),
            brandName = await s.Get(SettingKeys.BrandName),
            brandAccent = await s.Get(SettingKeys.BrandAccent),
            brandHasLogo = File.Exists(paths.BrandLogo),
            company = new
            {
                name = await s.Get(SettingKeys.CompanyName),
                address = await s.Get(SettingKeys.CompanyAddress),
                phone = await s.Get(SettingKeys.CompanyPhone),
                email = await s.Get(SettingKeys.CompanyEmail),
                website = await s.Get(SettingKeys.CompanyWebsite)
            },
            itContact = user.Role() != Roles.Admin ? null : new
            {
                name = await s.Get(SettingKeys.ItContactName),
                phone = await s.Get(SettingKeys.ItContactPhone),
                email = await s.Get(SettingKeys.ItContactEmail)
            },
            webhookUrl = user.Role() == Roles.Admin ? await s.Get(SettingKeys.WebhookUrl) : null,
            webhookType = await s.Get(SettingKeys.WebhookType) ?? "generic",
            alertMinSeverity = await s.Get(SettingKeys.AlertMinSeverity) ?? "info",
            siemWebhookUrl = user.Role() == Roles.Admin ? await s.Get(SettingKeys.SiemWebhookUrl) : null,
            smtp = user.Role() == Roles.Admin ? new
            {
                host = await s.Get(SettingKeys.SmtpHost),
                port = await s.Get(SettingKeys.SmtpPort),
                user = await s.Get(SettingKeys.SmtpUser),
                hasPassword = !string.IsNullOrEmpty(await s.Get(SettingKeys.SmtpPassword)),
                from = await s.Get(SettingKeys.SmtpFrom),
                to = await s.Get(SettingKeys.SmtpTo),
                useSsl = await s.Get(SettingKeys.SmtpUseSsl) == "1"
            } : null,
            sso = new { enabled = AuthApi.SsoEnabled(config), tenantId = config["Mdm:EntraId:TenantId"], autoProvisionRole = config["Mdm:EntraId:AutoProvisionRole"] },
            firebase = new
            {
                canSend = fb.CanSend,
                clientConfigured = fb.GetClientConfig() != null,
                projectId = fb.GetClientConfig()?.ProjectId
            },
            publicBaseUrl = await s.Get(SettingKeys.PublicBaseUrl),
            effectiveBaseUrl = await ctx.BaseUrl(s, config),
            passwordResetMissing = await PasswordResets.Missing(s, config),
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

        // Agent OTA rollout: how the console's uploaded agent is spreading across devices.
        g.MapGet("/agent/rollout", async (SettingsStore s, MdmDb db, StoragePaths paths) =>
        {
            var uploadedVersion = await s.Get(SettingKeys.AgentApkVersion);
            var versions = await db.Devices
                .Where(d => d.Status == DeviceStatus.Active && !d.IsDemo && d.AgentVersion != null)
                .Select(d => d.AgentVersion!)
                .ToListAsync();
            var groups = versions.GroupBy(v => v)
                .Select(gr => new { version = gr.Key, count = gr.Count() })
                .ToList();
            var newest = groups.Select(x => x.version)
                .OrderByDescending(AgentVersionKey).ThenByDescending(v => v, StringComparer.Ordinal)
                .FirstOrDefault();
            // The target each device should reach: the uploaded version if labelled, else the newest seen.
            var target = !string.IsNullOrWhiteSpace(uploadedVersion) ? uploadedVersion : newest;
            // Compare by version NUMBER, not the raw label, so a typed label like "Version 1.0.18"
            // still matches a device reporting "1.0.18". A device at or above the target counts as current.
            var targetKey = AgentVersionKey(target);
            var breakdown = groups
                .OrderByDescending(x => AgentVersionKey(x.version)).ThenByDescending(x => x.version, StringComparer.Ordinal)
                .Select(x => new { x.version, x.count, isTarget = targetKey > 0 && AgentVersionKey(x.version) >= targetKey })
                .ToList();
            var total = versions.Count;
            var onTarget = targetKey == 0 ? 0 : versions.Count(v => AgentVersionKey(v) >= targetKey);

            // Feature 7: staged rollout. While "staged", only the listed test devices are offered the update.
            var stage = await s.Get(SettingKeys.AgentRolloutStage) ?? "all";
            var testIds = ((await s.Get(SettingKeys.AgentRolloutTestDeviceIds)) ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => Guid.TryParse(x, out var gid) ? gid : (Guid?)null).Where(x => x != null).Select(x => x!.Value).ToList();
            var testDevices = await db.Devices.Where(d => testIds.Contains(d.Id))
                .Select(d => new { id = d.Id, name = d.Name, version = d.AgentVersion, lastSeenAt = d.LastSeenAt }).ToListAsync();
            var testOrdered = testDevices
                .Select(d => new { d.id, d.name, d.version, d.lastSeenAt, onTarget = targetKey > 0 && AgentVersionKey(d.version) >= targetKey })
                .OrderBy(d => d.name).ToList();

            return Results.Ok(new
            {
                uploaded = new { present = File.Exists(paths.AgentApk), version = uploadedVersion, uploadedAt = await s.Get(SettingKeys.AgentApkUploadedAt) },
                target,
                total,
                onTarget,
                behind = total - onTarget,
                breakdown,
                stage,
                stagedVersion = await s.Get(SettingKeys.AgentRolloutStagedVersion),
                testDevices = testOrdered,
                testOnTarget = testOrdered.Count(d => d.onTarget)
            });
        }).RequireAuthorization(Roles.Admin);

        // Feature 7: choose which devices test a staged agent build before it reaches everyone.
        g.MapPost("/agent/rollout/test", async (AgentRolloutTestRequest req, SettingsStore s, MdmDb db, Audit audit, StoragePaths paths, Firebase fcm, ClaimsPrincipal user) =>
        {
            var ids = (req.DeviceIds ?? new List<Guid>()).Distinct().ToList();
            // Keep only ids that are real, active, managed devices.
            var valid = await db.Devices.Where(d => ids.Contains(d.Id) && d.Status == DeviceStatus.Active).Select(d => d.Id).ToListAsync();
            await s.Set(SettingKeys.AgentRolloutStage, "staged");
            await s.Set(SettingKeys.AgentRolloutTestDeviceIds, valid.Count == 0 ? null : string.Join(",", valid));
            audit.Log("agent.rollout_test", "", $"{valid.Count} test device(s)");
            var sent = await SendAgentUpdate(s, db, paths, fcm, user);
            return Results.Ok(new { count = valid.Count, sent });
        }).RequireAuthorization(Roles.Admin);

        // Feature 7: release the staged build to every managed device.
        g.MapPost("/agent/rollout/release", async (SettingsStore s, MdmDb db, Audit audit, StoragePaths paths, Firebase fcm, ClaimsPrincipal user) =>
        {
            await s.Set(SettingKeys.AgentRolloutStage, "all");
            audit.Log("agent.rollout_release", "", await s.Get(SettingKeys.AgentApkVersion));
            var sent = await SendAgentUpdate(s, db, paths, fcm, user);
            return Results.Ok(new { sent });
        }).RequireAuthorization(Roles.Admin);

        // Ask the phones that are still behind to update now instead of at their next own check for updates.
        g.MapPost("/agent/rollout/update-now", async (SettingsStore s, MdmDb db, Audit audit, StoragePaths paths, Firebase fcm, ClaimsPrincipal user) =>
        {
            var sent = await SendAgentUpdate(s, db, paths, fcm, user);
            audit.Log("agent.rollout_update_now", "", $"{sent} device(s)");
            await db.SaveChangesAsync();
            return Results.Ok(new { sent });
        }).RequireAuthorization(Roles.Admin);

        // Feature 7: pause a rollout — hold it at the test devices again (e.g. after a bad release is noticed).
        g.MapPost("/agent/rollout/hold", async (SettingsStore s, MdmDb db, Audit audit) =>
        {
            await s.Set(SettingKeys.AgentRolloutStage, "staged");
            audit.Log("agent.rollout_hold", "", await s.Get(SettingKeys.AgentApkVersion));
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapPut("/settings", async (SettingsRequest req, SettingsStore s, MdmDb db, Audit audit) =>
        {
            var url = req.PublicBaseUrl?.Trim().TrimEnd('/');
            if (!string.IsNullOrEmpty(url) && !Uri.TryCreate(url, UriKind.Absolute, out _))
                return Results.BadRequest(new { error = "Public URL must be a full address like https://mdm.example.com" });
            if ((Emails.Error(req.SmtpFrom) ?? Emails.Error(req.SmtpTo, many: true)) is { } mailError) return Results.BadRequest(new { error = mailError });
            await s.Set(SettingKeys.OrganizationName, req.OrganizationName?.Trim());
            await s.Set(SettingKeys.PublicBaseUrl, string.IsNullOrEmpty(url) ? null : url);
            var hook = req.WebhookUrl?.Trim();
            if (PublicHttpsError(hook) is { } hookErr)
                return Results.BadRequest(new { error = $"Webhook {hookErr}" });
            await s.Set(SettingKeys.WebhookUrl, string.IsNullOrEmpty(hook) ? null : hook);

            var siem = req.SiemWebhookUrl?.Trim();
            if (PublicHttpsError(siem) is { } siemErr)
                return Results.BadRequest(new { error = $"SIEM endpoint {siemErr}" });
            // When the SIEM URL changes (set, changed or cleared), reset the cursor so the forwarder starts cleanly from the current tail.
            if ((await s.Get(SettingKeys.SiemWebhookUrl) ?? "") != (siem ?? ""))
                await s.Set(SettingKeys.SiemCursor, null);
            await s.Set(SettingKeys.SiemWebhookUrl, string.IsNullOrEmpty(siem) ? null : siem);

            await s.Set(SettingKeys.BrandName, Blank(req.BrandName));
            var accent = req.BrandAccent?.Trim();
            if (!string.IsNullOrEmpty(accent) && !System.Text.RegularExpressions.Regex.IsMatch(accent, "^#[0-9a-fA-F]{6}$"))
                return Results.BadRequest(new { error = "Accent colour must be a hex value like #2563eb." });
            await s.Set(SettingKeys.BrandAccent, string.IsNullOrEmpty(accent) ? null : accent.ToLowerInvariant());

            var type = (req.WebhookType ?? "generic").ToLowerInvariant();
            await s.Set(SettingKeys.WebhookType, type is "slack" or "teams" ? type : "generic");
            var minSev = (req.AlertMinSeverity ?? "info").ToLowerInvariant();
            await s.Set(SettingKeys.AlertMinSeverity, minSev is "warning" or "critical" ? minSev : "info");

            // SMTP email
            await s.Set(SettingKeys.SmtpHost, Blank(req.SmtpHost));
            await s.Set(SettingKeys.SmtpPort, Blank(req.SmtpPort));
            await s.Set(SettingKeys.SmtpUser, Blank(req.SmtpUser));
            if (!string.IsNullOrEmpty(req.SmtpPassword)) await s.Set(SettingKeys.SmtpPassword, req.SmtpPassword); // keep existing if blank
            await s.Set(SettingKeys.SmtpFrom, Blank(req.SmtpFrom));
            await s.Set(SettingKeys.SmtpTo, Blank(req.SmtpTo));
            await s.Set(SettingKeys.SmtpUseSsl, req.SmtpUseSsl == true ? "1" : null);

            audit.Log("settings.updated");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapPut("/settings/company", async (CompanyRequest req, SettingsStore s, MdmDb db, Audit audit) =>
        {
            var web = req.Website?.Trim();
            if (!string.IsNullOrEmpty(web) && !(Uri.TryCreate(web, UriKind.Absolute, out var w) && (w.Scheme == "https" || w.Scheme == "http")))
                return Results.BadRequest(new { error = "Website must be a full address like https://example.com" });
            if (Emails.Error(req.Email) is { } mailError) return Results.BadRequest(new { error = mailError });
            await s.Set(SettingKeys.CompanyName, Blank(req.Name));
            await s.Set(SettingKeys.CompanyAddress, Blank(req.Address));
            await s.Set(SettingKeys.CompanyPhone, Blank(req.Phone));
            await s.Set(SettingKeys.CompanyEmail, Blank(req.Email));
            await s.Set(SettingKeys.CompanyWebsite, string.IsNullOrEmpty(web) ? null : web);
            audit.Log("settings.company_updated");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // The person staff should contact about a lost device; printed on the device-use policy.
        g.MapPut("/settings/it-contact", async (ItContactRequest req, SettingsStore s, MdmDb db, Audit audit) =>
        {
            if (Emails.Error(req.Email) is { } mailError) return Results.BadRequest(new { error = mailError });
            await s.Set(SettingKeys.ItContactName, Blank(req.Name));
            await s.Set(SettingKeys.ItContactPhone, Blank(req.Phone));
            await s.Set(SettingKeys.ItContactEmail, Blank(req.Email));
            audit.Log("settings.it_contact_updated");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapPost("/settings/test-webhook", async (Alerts alerts, MdmDb db) =>
        {
            await alerts.NotifyExternal("warning", "Test alert from Prime Shield", "If you can read this, alerts reach this channel.", null);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapPost("/settings/test-siem", async (SettingsStore s, IHttpClientFactory http, Audit audit, MdmDb db) =>
        {
            var url = (await s.Get(SettingKeys.SiemWebhookUrl))?.Trim();
            if (string.IsNullOrEmpty(url)) return Results.BadRequest(new { error = "Set a SIEM endpoint URL first (and save)." });
            var sample = SiemForwarder.BuildNdjson(new[]
            {
                new AuditEntry { Id = 0, At = DateTime.UtcNow, Actor = "mdm", Action = "siem.test",
                    Details = "Test event from Prime Shield. If you can read this, audit forwarding works." }
            }, await s.Get(SettingKeys.OrganizationName));
            try
            {
                var client = http.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(15);
                var resp = await client.PostAsync(url, new StringContent(sample, System.Text.Encoding.UTF8, "application/x-ndjson"));
                audit.Log("settings.test_siem", url);
                await db.SaveChangesAsync();
                if (!resp.IsSuccessStatusCode)
                    return Results.BadRequest(new { error = $"Endpoint returned HTTP {(int)resp.StatusCode}." });
                return Results.Ok(new { status = (int)resp.StatusCode });
            }
            catch (Exception e) { return Results.BadRequest(new { error = "Could not reach endpoint: " + e.Message }); }
        }).RequireAuthorization(Roles.Admin);

        g.MapPost("/settings/test-email", async (TestEmailRequest req, SettingsStore s, Audit audit, MdmDb db) =>
        {
            var host = await s.Get(SettingKeys.SmtpHost);
            var from = await s.Get(SettingKeys.SmtpFrom);
            var to = string.IsNullOrWhiteSpace(req.To) ? await s.Get(SettingKeys.SmtpTo) : req.To.Trim();
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
                return Results.BadRequest(new { error = "Set SMTP host, from and to addresses first (and save)." });
            var port = int.TryParse(await s.Get(SettingKeys.SmtpPort), out var pp) ? pp : 587;
            var ssl = Services.Alerts.WantSsl(port, await s.Get(SettingKeys.SmtpUseSsl) == "1");
            try
            {
                await Alerts.SendEmail(host, port, ssl, await s.Get(SettingKeys.SmtpUser), await s.Get(SettingKeys.SmtpPassword), from!, to!,
                    "Prime Shield test email", "This is a test email from Prime Shield. Email alerts are configured correctly.");
                audit.Log("settings.test_email", to);
                return Results.Ok(new { sent = to });
            }
            catch (Exception e) { return Results.BadRequest(new { error = "Could not send: " + e.Message }); }
        }).RequireAuthorization(Roles.Admin);

        // Firebase: google-services.json (for the agent) and a service account key (for the server to send pushes).
        g.MapPost("/settings/firebase", async (HttpRequest request, StoragePaths paths, Audit audit, MdmDb db, Services.SecretProtector secrets) =>
        {
            var form = await request.ReadFormAsync();
            var client = form.Files.GetFile("googleServices");
            var account = form.Files.GetFile("serviceAccount");
            if (client == null && account == null) return Results.BadRequest(new { error = "Choose at least one file." });
            try
            {
                if (client != null)
                {
                    using var r = new StreamReader(client.OpenReadStream());
                    var json = await r.ReadToEndAsync();
                    Firebase.ParseClientConfig(json);
                    await File.WriteAllTextAsync(paths.FirebaseClientConfig, json);
                }
                if (account != null)
                {
                    using var r = new StreamReader(account.OpenReadStream());
                    var json = await r.ReadToEndAsync();
                    Firebase.ValidateServiceAccount(json);
                    await File.WriteAllTextAsync(paths.FirebaseServiceAccount, secrets.Protect(json));
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.Text.Json.JsonException or NullReferenceException)
            {
                return Results.BadRequest(new { error = e is InvalidOperationException ? e.Message : "That file doesn't look right." });
            }
            audit.Log("settings.firebase_updated", null, $"{(client != null ? "google-services.json " : "")}{(account != null ? "service account" : "")}");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin).DisableAntiforgery();

        g.MapDelete("/settings/firebase", (StoragePaths paths, Audit audit, MdmDb db) =>
        {
            File.Delete(paths.FirebaseClientConfig);
            File.Delete(paths.FirebaseServiceAccount);
            audit.Log("settings.firebase_removed");
            db.SaveChanges();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapPost("/settings/firebase/test/{id:guid}", async (Guid id, MdmDb db, Firebase fb) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (d?.FcmToken == null) return Results.BadRequest(new { error = "That device has not registered for push yet." });
            try { await fb.Send(d.FcmToken); return Results.Ok(); }
            catch (Exception e) { return Results.BadRequest(new { error = e.Message }); }
        }).RequireAuthorization(Roles.Admin);

        g.MapPost("/settings/agent-apk", async (HttpRequest request, StoragePaths paths, SettingsStore s, MdmDb db, Audit audit, Firebase fcm, ClaimsPrincipal user) =>
        {
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Choose the agent APK file." });
            var tmp = paths.AgentApk + ".upload";
            await using (var fs = File.Create(tmp)) await file.CopyToAsync(fs);
            // Phones only accept updates signed with the same key, and new phones must never get someone else's app.
            var signer = ApkSignature.SignatureChecksum(tmp);
            var known = await s.Get(SettingKeys.AgentApkSignatureChecksum);
            if (signer == null || (known != null && signer != known))
            {
                File.Delete(tmp);
                audit.Log("agent.upload_refused", AgentInfo.PackageName, signer == null ? "not a signed app file" : "signed with a different key");
                await db.SaveChangesAsync();
                return Results.BadRequest(new { error = signer == null ? "That file is not a signed Android app (.apk)." : "This app is signed with a different key than the one your phones use, so it was not saved." });
            }
            byte[] hash;
            await using (var fs = File.OpenRead(tmp)) hash = await SHA256.HashDataAsync(fs);
            File.Move(tmp, paths.AgentApk, overwrite: true);
            // Android expects the URL-safe base64 SHA-256 of the APK file in the provisioning QR code.
            await s.Set(SettingKeys.AgentApkSha256, Security.Base64Url(hash));
            // Robust device-owner checksum: SHA-256 of the signing certificate (works on
            // modern Android and with v2/v3-only signed APKs). Falls back to file hash if absent.
            await s.Set(SettingKeys.AgentApkSignatureChecksum, ApkSignature.SignatureChecksum(paths.AgentApk));
            var newVersion = form["version"].ToString().Trim() is { Length: > 0 } v ? v : null;
            await s.Set(SettingKeys.AgentApkVersion, newVersion);
            await s.Set(SettingKeys.AgentApkUploadedAt, DateTime.UtcNow.ToString("o"));
            // Feature 7: a fresh APK starts STAGED — only the test devices the admin picks update to it,
            // so a bad build can't reach the whole fleet before it's checked. The admin releases it to all
            // from the rollout panel. Uploading "stage=all" opts straight into the old roll-to-everyone behaviour.
            var stageAll = form["stage"].ToString().Trim().Equals("all", StringComparison.OrdinalIgnoreCase);
            await s.Set(SettingKeys.AgentRolloutStage, stageAll ? "all" : "staged");
            await s.Set(SettingKeys.AgentRolloutStagedVersion, newVersion);
            await s.Set(SettingKeys.AgentRolloutTestDeviceIds, null);
            audit.Log("agent.uploaded", AgentInfo.PackageName, $"{form["version"]} ({(stageAll ? "released to all" : "staged for test")})");
            await SendAgentUpdate(s, db, paths, fcm, user);
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin).DisableAntiforgery().MaxBody(BodyLimits.Apk);

        g.MapPost("/settings/branding-logo", async (HttpRequest request, StoragePaths paths, SettingsStore s, MdmDb db, Audit audit) =>
        {
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Choose a logo image." });
            if (file.Length > 2 * 1024 * 1024) return Results.BadRequest(new { error = "Logo must be under 2 MB." });
            var ct = file.ContentType?.ToLowerInvariant() ?? "";
            if (!ct.StartsWith("image/")) return Results.BadRequest(new { error = "Upload an image file (PNG, JPG or SVG)." });
            await using (var fs = File.Create(paths.BrandLogo)) await file.CopyToAsync(fs);
            await s.Set(SettingKeys.BrandLogoType, ct);
            await s.Set(SettingKeys.BrandLogoAt, DateTime.UtcNow.ToString("o"));
            audit.Log("branding.logo_updated");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin).DisableAntiforgery().MaxBody(BodyLimits.Image);

        g.MapDelete("/settings/branding-logo", async (StoragePaths paths, SettingsStore s, MdmDb db, Audit audit) =>
        {
            if (File.Exists(paths.BrandLogo)) File.Delete(paths.BrandLogo);
            await s.Set(SettingKeys.BrandLogoAt, null);
            audit.Log("branding.logo_removed");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);
    }

    static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    /// <summary>
    /// Queues an "install the agent" command for every phone the rollout covers that is still on an older build,
    /// and wakes those phones. Phones also look for updates by themselves, but builds up to 1.0.40 do that only
    /// once every two hours. Returns how many phones were asked. Saves pending changes.
    /// </summary>
    static async Task<int> SendAgentUpdate(SettingsStore s, MdmDb db, StoragePaths paths, Firebase fcm, ClaimsPrincipal user)
    {
        await db.SaveChangesAsync();
        var target = AgentVersionKey(await s.Get(SettingKeys.AgentApkVersion));
        if (target == 0 || !File.Exists(paths.AgentApk)) return 0;
        var devices = await db.Devices.Where(d => d.Status == DeviceStatus.Active && !d.IsDemo && d.AgentVersion != null).ToListAsync();
        if (await s.Get(SettingKeys.AgentRolloutStage) == "staged")
        {
            var test = (await s.Get(SettingKeys.AgentRolloutTestDeviceIds) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
            devices = devices.Where(d => test.Contains(d.Id.ToString())).ToList();
        }
        // Do not queue a second one while the first is still on its way.
        var waiting = (await db.Commands
            .Where(c => c.Type == CommandTypes.InstallApp && (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Sent)
                && c.PayloadJson != null && c.PayloadJson.Contains("\"agentUpdate\""))
            .Select(c => c.DeviceId).ToListAsync()).ToHashSet();
        devices = devices.Where(d => AgentVersionKey(d.AgentVersion) < target && !waiting.Contains(d.Id)).ToList();
        foreach (var d in devices)
            db.Commands.Add(new Command
            {
                DeviceId = d.Id, Type = CommandTypes.InstallApp, CreatedBy = user.Identity?.Name,
                PayloadJson = new System.Text.Json.Nodes.JsonObject { ["agentUpdate"] = true, ["packageName"] = AgentInfo.PackageName }.ToJsonString()
            });
        await db.SaveChangesAsync();
        fcm.WakeInBackground(devices.Select(d => d.FcmToken));
        return devices.Count;
    }

    /// Sortable key from a version string like "1.0.18" (each numeric segment weighted), so "1.0.18" > "1.0.9".
    internal static long AgentVersionKey(string? v)
    {
        if (string.IsNullOrEmpty(v)) return 0;
        long key = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(v, "\\d+"))
            key = key * 100000 + (long.TryParse(m.Value, out var n) ? Math.Min(n, 99999) : 0);
        return key;
    }

    /// <summary>Returns null when <paramref name="url"/> is empty or a well-formed https URL that
    /// does not resolve to a private, loopback or link-local address; otherwise an error fragment.
    /// This keeps an admin from pointing an outbound webhook/SIEM call at an internal host
    /// (server-side request forgery). A hostname that fails to resolve is allowed, so a transient
    /// DNS hiccup does not block a legitimate external endpoint.</summary>
    static string? PublicHttpsError(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https")
            return "URL must start with https://";
        var addrs = new List<IPAddress>();
        if (IPAddress.TryParse(u.Host, out var literal)) addrs.Add(literal);
        else { try { addrs.AddRange(Dns.GetHostAddresses(u.Host)); } catch { /* unresolvable: allow */ } }
        if (addrs.Any(IsPrivate)) return "URL must point to a public address.";
        return null;
    }

    static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return b[0] is 10 or 127 or 0
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254); // link-local / cloud metadata
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal
                || ip.Equals(IPAddress.IPv6Loopback)
                || (b[0] & 0xfe) == 0xfc; // unique local fc00::/7
        return false;
    }
}
