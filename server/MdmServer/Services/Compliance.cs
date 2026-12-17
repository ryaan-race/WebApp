using System.Globalization;
using System.Text.Json.Nodes;
using MdmServer.Api;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

public static class ComplianceConditions
{
    public const string NoPasscode = "NO_PASSCODE";
    public const string NotEncrypted = "NOT_ENCRYPTED";
    public const string PatchOlderThanDays = "PATCH_OLD";
    public const string OfflineHours = "OFFLINE_HOURS";
    public const string Rooted = "ROOTED";
    public const string SimChanged = "SIM_CHANGED";
    public const string PolicyFailed = "POLICY_FAILED";
    public const string LowStoragePercent = "LOW_STORAGE";

    public static readonly HashSet<string> All = new() { NoPasscode, NotEncrypted, PatchOlderThanDays, OfflineHours, Rooted, SimChanged, PolicyFailed, LowStoragePercent };
}

public static class ComplianceActions
{
    public const string Alert = "ALERT";
    public const string Message = "MESSAGE";
    public const string Lock = "LOCK";
    public const string LostMode = "LOST_MODE";
    public const string Wipe = "WIPE";

    public static readonly HashSet<string> All = new() { Alert, Message, Lock, LostMode, Wipe };
}

/// <summary>Checks devices against compliance rules, records violations, and runs the rule's action after its grace period.</summary>
public class ComplianceEngine(MdmDb db, Alerts alerts, Firebase firebase, LiveHub live)
{
    /// <summary>Returns a description of the problem, or null if the device passes.</summary>
    public static string? Check(ComplianceRule r, Device d)
    {
        switch (r.Condition)
        {
            case ComplianceConditions.NoPasscode:
                return d.IsDeviceSecure == false ? "No screen lock is set." : null;
            case ComplianceConditions.NotEncrypted:
                return d.IsEncrypted == false ? "Storage is not encrypted." : null;
            case ComplianceConditions.PatchOlderThanDays:
                if (DateTime.TryParseExact(d.SecurityPatch, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var patch)
                    && patch < DateTime.UtcNow.AddDays(-r.Threshold))
                    return $"Security patch {d.SecurityPatch} is older than {r.Threshold} days.";
                return null;
            case ComplianceConditions.OfflineHours:
                return d.LastSeenAt < DateTime.UtcNow.AddHours(-r.Threshold) ? $"Not seen for over {r.Threshold} hours." : null;
            case ComplianceConditions.Rooted:
                return d.IsRooted == true ? $"Device looks rooted ({d.RootReason})." : null;
            case ComplianceConditions.SimChanged:
                return d.SimBaseline != null && d.SimFingerprint != null && d.SimBaseline != d.SimFingerprint
                    ? $"SIM changed. Now: {d.SimInfo ?? "no SIM"}." : null;
            case ComplianceConditions.PolicyFailed:
                return d.PolicyError != null ? $"Policy problem: {d.PolicyError}" : null;
            case ComplianceConditions.LowStoragePercent:
                return d.StorageTotal > 0 && d.StorageFree * 100 / d.StorageTotal < r.Threshold
                    ? $"Less than {r.Threshold}% storage free." : null;
            default:
                return null;
        }
    }

    public async Task EvaluateAll()
    {
        var rules = await db.ComplianceRules.Where(r => r.Enabled).ToListAsync();
        var devices = await db.Devices.Where(d => d.Status == DeviceStatus.Active).ToListAsync();
        foreach (var d in devices) await Evaluate(d, rules);
        await db.SaveChangesAsync();
    }

    /// <summary>Evaluates one device. The caller saves changes.</summary>
    public async Task Evaluate(Device d, List<ComplianceRule>? rules = null)
    {
        rules ??= await db.ComplianceRules.Where(r => r.Enabled).ToListAsync();
        var open = await db.Violations.Where(v => v.DeviceId == d.Id && v.ResolvedAt == null).ToListAsync();
        var wake = false;

        foreach (var rule in rules)
        {
            if (!string.IsNullOrEmpty(rule.Group) && rule.Group != d.Group) continue;
            var problem = Check(rule, d);
            var existing = open.FirstOrDefault(v => v.RuleId == rule.Id);

            if (problem == null)
            {
                if (existing != null)
                {
                    existing.ResolvedAt = DateTime.UtcNow;
                    await alerts.Raise("info", $"Back in compliance: {rule.Name}", null, d);
                }
                continue;
            }

            if (existing == null)
            {
                existing = new ComplianceViolation { DeviceId = d.Id, RuleId = rule.Id, Details = problem };
                db.Violations.Add(existing);
                open.Add(existing);
                await alerts.Raise(rule.Action == ComplianceActions.Wipe ? "critical" : "warning", $"Not compliant: {rule.Name}",
                    problem + (rule.Action != ComplianceActions.Alert ? $" Action {rule.Action} in {rule.GraceMinutes} min if not fixed." : ""), d);
            }
            else existing.Details = problem;

            if (existing.ActionTakenAt == null && rule.Action != ComplianceActions.Alert &&
                DateTime.UtcNow - existing.DetectedAt >= TimeSpan.FromMinutes(rule.GraceMinutes))
            {
                existing.ActionTakenAt = DateTime.UtcNow;
                var (type, payload) = rule.Action switch
                {
                    ComplianceActions.Message => (CommandTypes.Message, new JsonObject { ["title"] = "Action needed", ["text"] = rule.ActionMessage ?? $"Your device is not compliant: {rule.Name}. Please contact IT." }),
                    ComplianceActions.Lock => (CommandTypes.Lock, new JsonObject()),
                    ComplianceActions.LostMode => (CommandTypes.LostModeOn, new JsonObject { ["message"] = rule.ActionMessage ?? $"This device was locked by IT: {rule.Name}." }),
                    ComplianceActions.Wipe => (CommandTypes.Wipe, new JsonObject()),
                    _ => ((string?)null, (JsonObject?)null)
                };
                if (type != null)
                {
                    await DevicesApi.CreateCommand(db, d, type, payload, $"rule: {rule.Name}");
                    db.Audit.Add(new AuditEntry { Actor = "compliance", Action = $"compliance.{rule.Action.ToLowerInvariant()}", Target = d.Name, Details = rule.Name });
                    await alerts.Raise(rule.Action == ComplianceActions.Wipe ? "critical" : "warning", $"Automatic {rule.Action} sent: {rule.Name}", problem, d);
                    wake = true;
                }
            }
        }
        if (wake) firebase.WakeInBackground(new[] { d.FcmToken });
        live.Publish("device", new { id = d.Id }, d.Group);
    }
}

/// <summary>Re-checks every device every 5 minutes, which is what catches devices that went offline.</summary>
public class ComplianceWorker(IServiceScopeFactory scopes, ILogger<ComplianceWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ComplianceEngine>().EvaluateAll();
            }
            catch (Exception e) { log.LogError(e, "Compliance evaluation failed"); }
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }
}
