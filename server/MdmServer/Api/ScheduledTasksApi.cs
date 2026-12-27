using System.Security.Claims;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class ScheduledTasksApi
{
    public record TaskRequest(string Name, bool Enabled, string CommandType, string? MessageText,
        string? Group, int IntervalMinutes, int? DailyAtMinutes);

    static string? Validate(TaskRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return "Name is required.";
        if (!SchedulableCommands.All.Contains((r.CommandType ?? "").ToUpperInvariant()))
            return "That command cannot be scheduled.";
        if (r.CommandType.ToUpperInvariant() == CommandTypes.Message && string.IsNullOrWhiteSpace(r.MessageText))
            return "Message text is required.";
        var interval = r.IntervalMinutes > 0;
        if (interval && r.IntervalMinutes is < 5 or > 10080) return "Interval must be 5 minutes to 7 days.";
        if (!interval && r.DailyAtMinutes is null) return "Choose how often to run.";
        if (!interval && r.DailyAtMinutes is < 0 or > 1439) return "Daily time is out of range.";
        return null;
    }

    static IResult NotAllowed() => Results.Json(new { error = "You are not allowed to schedule that command." }, statusCode: 403);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapGet("/schedules", async (MdmDb db) =>
            (await db.ScheduledTasks.OrderBy(t => t.Name).ToListAsync()).Select(Dto)).RequireAuthorization(Permissions.Schedules);

        g.MapPost("/schedules", async (TaskRequest req, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            if (!user.MaySend(req.CommandType)) return NotAllowed();
            var t = new ScheduledTask();
            Copy(req, t);
            t.NextRunAt = t.Enabled ? ScheduleMath.Next(t, DateTime.UtcNow) : null;
            db.ScheduledTasks.Add(t);
            audit.Log("schedule.created", t.Name, Cadence(t));
            await db.SaveChangesAsync();
            return Results.Ok(new { t.Id });
        }).RequireAuthorization(Permissions.SchedulesManage);

        g.MapPut("/schedules/{id:int}", async (int id, TaskRequest req, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var t = await db.ScheduledTasks.FindAsync(id);
            if (t == null) return Results.NotFound();
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            if (!user.MaySend(req.CommandType) || !user.MaySend(t.CommandType)) return NotAllowed();
            Copy(req, t);
            t.NextRunAt = t.Enabled ? ScheduleMath.Next(t, DateTime.UtcNow) : null;
            audit.Log("schedule.updated", t.Name, $"{Cadence(t)}, {(t.Enabled ? "on" : "off")}");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.SchedulesManage);

        g.MapDelete("/schedules/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var t = await db.ScheduledTasks.FindAsync(id);
            if (t == null) return Results.NotFound();
            db.ScheduledTasks.Remove(t);
            audit.Log("schedule.deleted", t.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.SchedulesManage);

        g.MapPost("/schedules/{id:int}/run", async (int id, MdmDb db, ScheduledTaskRunner runner, ClaimsPrincipal user) =>
        {
            var t = await db.ScheduledTasks.FindAsync(id);
            if (t == null) return Results.NotFound();
            if (!user.MaySend(t.CommandType)) return NotAllowed();
            var n = await runner.Run(t, DateTime.UtcNow);
            await db.SaveChangesAsync();
            return Results.Ok(new { queued = n });
        }).RequireAuthorization(Permissions.SchedulesManage);
    }

    static object Dto(ScheduledTask t) => new
    {
        t.Id, t.Name, t.Enabled, t.CommandType,
        MessageText = GetText(t), t.Group, t.IntervalMinutes, t.DailyAtMinutes,
        t.NextRunAt, t.LastRunAt, t.LastRunCount, t.CreatedAt
    };

    static string? GetText(ScheduledTask t)
    {
        if (string.IsNullOrWhiteSpace(t.PayloadJson)) return null;
        try { return System.Text.Json.Nodes.JsonNode.Parse(t.PayloadJson)?["text"]?.GetValue<string>(); }
        catch { return null; }
    }

    static string Cadence(ScheduledTask t) =>
        t.IntervalMinutes > 0 ? $"every {t.IntervalMinutes} min" : $"daily @ {t.DailyAtMinutes / 60:D2}:{t.DailyAtMinutes % 60:D2} UTC";

    static void Copy(TaskRequest req, ScheduledTask t)
    {
        t.Name = req.Name.Trim();
        t.Enabled = req.Enabled;
        t.CommandType = req.CommandType.ToUpperInvariant();
        t.Group = string.IsNullOrWhiteSpace(req.Group) ? null : req.Group.Trim();
        t.PayloadJson = t.CommandType == CommandTypes.Message && !string.IsNullOrWhiteSpace(req.MessageText)
            ? new System.Text.Json.Nodes.JsonObject { ["text"] = req.MessageText.Trim() }.ToJsonString()
            : null;
        if (req.IntervalMinutes > 0) { t.IntervalMinutes = req.IntervalMinutes; t.DailyAtMinutes = null; }
        else { t.IntervalMinutes = 0; t.DailyAtMinutes = req.DailyAtMinutes; }
    }
}
