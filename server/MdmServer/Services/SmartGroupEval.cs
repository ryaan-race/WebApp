using System.Globalization;
using System.Text.Json;
using MdmServer.Api;
using MdmServer.Data;

namespace MdmServer.Services;

/// <summary>
/// Evaluates smart-group rules against live device state. This is the single source of
/// truth for membership; the console rule builder mirrors the field list from Fields().
/// </summary>
public static class SmartGroupEval
{
    public record FieldDef(string Key, string Label, string Type); // type: text | number | bool | select

    public static readonly FieldDef[] Fields =
    [
        new("manufacturer", "Manufacturer", "text"),
        new("model", "Model", "text"),
        new("staticGroup", "Device group", "select"),
        new("androidApi", "Android API level", "number"),
        new("batteryLevel", "Battery %", "number"),
        new("daysSinceSeen", "Days since last seen", "number"),
        new("agentVersion", "Agent version", "text"),
        new("rooted", "Rooted", "bool"),
        new("encrypted", "Encrypted", "bool"),
        new("online", "Online", "bool"),
        new("compliant", "Compliant", "bool"),
        new("lostMode", "Lost mode", "bool"),
    ];

    static readonly Dictionary<string, string> Types = Fields.ToDictionary(f => f.Key, f => f.Type);

    public record Rule(string Field, string Op, string? Value);

    public static List<Rule> Parse(string? rulesJson)
    {
        if (string.IsNullOrWhiteSpace(rulesJson)) return new();
        try { return JsonSerializer.Deserialize<List<Rule>>(rulesJson, Web) ?? new(); }
        catch { return new(); }
    }
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Validate rules; returns an error string or null.</summary>
    public static string? Validate(List<Rule> rules)
    {
        if (rules.Count == 0) return "Add at least one rule.";
        foreach (var r in rules)
        {
            if (!Types.TryGetValue(r.Field, out var t)) return $"Unknown field '{r.Field}'.";
            var ops = OpsFor(t);
            if (!ops.Contains(r.Op)) return $"Operator '{r.Op}' is not valid for {r.Field}.";
            if (t == "number" && !double.TryParse(r.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                return "Number rules need a numeric value.";
            if ((t is "text" or "select") && string.IsNullOrWhiteSpace(r.Value)) return "Fill in a value for every text rule.";
        }
        return null;
    }

    public static string[] OpsFor(string type) => type switch
    {
        "number" => ["eq", "lt", "gt"],
        "bool" => ["isTrue", "isFalse"],
        "select" => ["eq", "neq"],
        _ => ["eq", "neq", "contains"],
    };

    public static bool Matches(SmartGroup group, Device d, bool online, bool compliant)
    {
        var rules = Parse(group.RulesJson);
        if (rules.Count == 0) return false;
        bool any = group.Match == "any";
        foreach (var r in rules)
        {
            var hit = MatchRule(r, d, online, compliant);
            if (any && hit) return true;
            if (!any && !hit) return false;
        }
        return !any; // all matched (or none for "any")
    }

    static bool MatchRule(Rule r, Device d, bool online, bool compliant)
    {
        var type = Types.GetValueOrDefault(r.Field, "text");
        if (type == "bool")
        {
            bool actual = r.Field switch
            {
                "rooted" => d.IsRooted == true,
                "encrypted" => d.IsEncrypted == true,
                "online" => online,
                "compliant" => compliant,
                "lostMode" => d.LostMode,
                _ => false,
            };
            return actual == (r.Op == "isTrue");
        }
        if (type == "number")
        {
            double? actual = r.Field switch
            {
                "androidApi" => d.SdkInt > 0 ? d.SdkInt : (double?)null,
                "batteryLevel" => d.BatteryLevel,
                "daysSinceSeen" => d.LastSeenAt == null ? (double?)null : (DateTime.UtcNow - d.LastSeenAt.Value).TotalDays,
                _ => null,
            };
            if (actual == null || !double.TryParse(r.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var want)) return false;
            return r.Op switch { "lt" => actual < want, "gt" => actual > want, _ => Math.Abs(actual.Value - want) < 0.0001 };
        }
        // text / select
        string? actualStr = r.Field switch
        {
            "manufacturer" => d.Manufacturer,
            "model" => d.Model,
            "staticGroup" => d.Group,
            "agentVersion" => d.AgentVersion,
            _ => null,
        };
        var a = (actualStr ?? "").Trim();
        var v = (r.Value ?? "").Trim();
        return r.Op switch
        {
            "neq" => !a.Equals(v, StringComparison.OrdinalIgnoreCase),
            "contains" => a.Contains(v, StringComparison.OrdinalIgnoreCase),
            _ => a.Equals(v, StringComparison.OrdinalIgnoreCase),
        };
    }
}
