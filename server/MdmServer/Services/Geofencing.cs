using System.Text.Json;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>
/// Evaluates a device's new location against the defined circular geofences and
/// raises enter/exit events (and optional alerts). The set of zones a device is
/// currently inside is kept on the device as a small JSON array, so enter vs exit
/// is detected by diffing against the previous set.
/// </summary>
public class Geofencing(MdmDb db, Alerts alerts, LiveHub live)
{
    /// <summary>Distance in metres between two lat/lng points (haversine).</summary>
    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371000; // Earth radius, metres
        double dLat = (lat2 - lat1) * Math.PI / 180;
        double dLon = (lon2 - lon1) * Math.PI / 180;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) *
                   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return R * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    /// <summary>
    /// Call after a new location point is stored. Writes any ENTER/EXIT events and
    /// updates the device's inside-set. Caller is responsible for SaveChanges.
    /// </summary>
    public async Task Evaluate(Device device, double lat, double lng, DateTime at)
    {
        var fences = await db.Geofences
            .Where(f => f.Enabled && (f.Group == null || f.Group == device.Group))
            .ToListAsync();

        var prev = Parse(device.InsideGeofencesJson);
        var now = new HashSet<int>();
        foreach (var f in fences)
            if (DistanceMeters(lat, lng, f.Latitude, f.Longitude) <= f.RadiusMeters)
                now.Add(f.Id);

        if (now.SetEquals(prev)) return;

        var byId = fences.ToDictionary(f => f.Id);
        // Entered: in now, not in prev
        foreach (var id in now.Where(id => !prev.Contains(id)))
        {
            var f = byId[id];
            db.GeofenceEvents.Add(new GeofenceEvent { DeviceId = device.Id, GeofenceId = id, Type = GeofenceEventTypes.Enter, Latitude = lat, Longitude = lng, At = at });
            live.Publish("geofence", new { deviceId = device.Id, geofenceId = id, type = GeofenceEventTypes.Enter }, device.Group);
            if (f.AlertOnEnter)
                await alerts.Raise(f.Severity, $"Entered {f.Name}", $"{device.Name} entered geofence \"{f.Name}\".", device);
        }
        // Exited: in prev, not in now — only for fences that still apply (others are dropped silently)
        foreach (var id in prev.Where(id => !now.Contains(id) && byId.ContainsKey(id)))
        {
            var f = byId[id];
            db.GeofenceEvents.Add(new GeofenceEvent { DeviceId = device.Id, GeofenceId = id, Type = GeofenceEventTypes.Exit, Latitude = lat, Longitude = lng, At = at });
            live.Publish("geofence", new { deviceId = device.Id, geofenceId = id, type = GeofenceEventTypes.Exit }, device.Group);
            if (f.AlertOnExit)
                await alerts.Raise(f.Severity, $"Left {f.Name}", $"{device.Name} left geofence \"{f.Name}\".", device);
        }

        device.InsideGeofencesJson = now.Count == 0 ? null : JsonSerializer.Serialize(now);
    }

    static HashSet<int> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<HashSet<int>>(json) ?? new(); }
        catch { return new(); }
    }
}
