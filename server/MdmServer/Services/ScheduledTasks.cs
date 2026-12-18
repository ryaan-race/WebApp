using System.Text.Json.Nodes;
using MdmServer.Api;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

public static class SchedulableCommands
{
    /// <summary>Only safe, repeatable commands may be scheduled (never WIPE/RETIRE/app installs).</summary>
    public static readonly HashSet<string> All = new()
    {
        CommandTypes.Sync, CommandTypes.Locate, CommandTypes.Lock, CommandTypes.Reboot,
        CommandTypes.Ring, CommandTypes.Message
    };
}

public static class ScheduleMath
{
    /// <summary>Next due time (UTC) after <paramref name="from"/> for the task's cadence.</summary>
    public static DateTime Next(ScheduledTask t, DateTime from)
    {
        if (t.IntervalMinutes > 0) return from.AddMinutes(t.IntervalMinutes);
        var minutes = Math.Clamp(t.DailyAtMinutes ?? 0, 0, 1439);
        var today = from.Date.AddMinutes(minutes);
        return today > from ? today : today.AddDays(1);
    }
}

/// <summary>Runs due scheduled tasks: enqueues the task's command for every matching device.</summary>
public class ScheduledTaskRunner(MdmDb db, Audit audit, LiveHub live)
{
    public async Task<int> RunDue(DateTime now)
    {
        var due = await db.ScheduledTasks
            .Where(t => t.Enabled && t.NextRunAt != null && t.NextRunAt <= now)
            .ToListAsync();
        var ran = 0;
        foreach (var t in due)
            ran += await Run(t, now);
        if (due.Count > 0) await db.SaveChangesAsync();
        return ran;
    }

    /// <summary>Runs one task now (used by the worker and the "Run now" button). Caller saves.</summary>
    public async Task<int> Run(ScheduledTask t, DateTime now)
    {
        var devices = await db.Devices
            .Where(d => d.Status == DeviceStatus.Active && (t.Group == null || d.Group == t.Group))
            .ToListAsync();
        var payload = string.IsNullOrWhiteSpace(t.PayloadJson) ? null : JsonNode.Parse(t.PayloadJson)!.AsObject();
        var count = 0;
        foreach (var d in devices)
        {
            var (cmd, _) = await DevicesApi.CreateCommand(db, d, t.CommandType, payload?.DeepClone().AsObject(), $"schedule:{t.Name}");
            if (cmd != null) count++;
        }
        t.LastRunAt = now;
        t.LastRunCount = count;
        t.NextRunAt = t.Enabled ? ScheduleMath.Next(t, now) : null;
        audit.Log("schedule.ran", t.Name, $"{t.CommandType} on {count} device(s)", actor: "scheduler");
        if (count > 0) live.Publish("command", new { scheduled = t.Name }, t.Group);
        return count;
    }
}

public class ScheduledTaskWorker(IServiceScopeFactory scopes, ILogger<ScheduledTaskWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(40), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var runner = scope.ServiceProvider.GetRequiredService<ScheduledTaskRunner>();
                await runner.RunDue(DateTime.UtcNow);
            }
            catch (Exception e) { log.LogWarning(e, "Scheduled task run failed"); }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
