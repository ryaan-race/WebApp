namespace MdmServer.Data;

public class AdminUser
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    /// <summary>The built-in plan. Users on a custom plan are stored as Viewer, the least access, in case an older release reads the row.</summary>
    public string Role { get; set; } = Roles.Admin;
    /// <summary>Email used to match Microsoft Entra ID (SSO) sign-ins.</summary>
    public string? Email { get; set; }
    /// <summary>Comma-separated device groups this user may see. Empty = all devices.</summary>
    public string? AllowedGroups { get; set; }
    /// <summary>Custom access plan. Null = use the built-in plan named by <see cref="Role"/>.</summary>
    public int? AccessPlanId { get; set; }
    /// <summary>Comma-separated permissions given to this user on top of the plan.</summary>
    public string? AllowPermissions { get; set; }
    /// <summary>Comma-separated permissions taken from this user. Wins over the plan and the allow list.</summary>
    public string? BlockPermissions { get; set; }
    /// <summary>True = cannot sign in. The account and its settings are kept.</summary>
    public bool Disabled { get; set; }
    public string? TotpSecret { get; set; }
    public bool TotpEnabled { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
}

/// <summary>A named set of console permissions. See <see cref="MdmServer.Services.Permissions"/>.</summary>
public class AccessPlan
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>Comma-separated permission keys.</summary>
    public string Permissions { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public static class Roles
{
    public const string Admin = "Admin";
    /// <summary>Day-to-day support: lock, locate, ring, message, passcode reset, lost mode. No wipe, policies, apps or settings.</summary>
    public const string Helpdesk = "Helpdesk";
    public const string Viewer = "Viewer";
    public static readonly string[] All = { Admin, Helpdesk, Viewer };
}

public class Device
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Group { get; set; }
    public string? Notes { get; set; }
    /// <summary>Comma-separated free-form labels for filtering/organizing (e.g. "VIP,warehouse").</summary>
    public string? Tags { get; set; }
    /// <summary>The person this device belongs to / is assigned to.</summary>
    public string? OwnerName { get; set; }
    public string? OwnerEmail { get; set; }
    public string TokenHash { get; set; } = "";
    public string Status { get; set; } = DeviceStatus.Active;

    // Hardware / OS
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? Serial { get; set; }
    public string? Imei { get; set; }
    public string? AndroidVersion { get; set; }
    public int SdkInt { get; set; }
    public string? SecurityPatch { get; set; }
    public string? AgentVersion { get; set; }
    public string? ManagementMode { get; set; }

    // Telemetry
    public int? BatteryLevel { get; set; }
    public bool? Charging { get; set; }
    public double? BatteryTemperatureC { get; set; }
    public int? BatteryVoltageMv { get; set; }
    public string? BatteryHealth { get; set; }
    public long? StorageTotal { get; set; }
    public long? StorageFree { get; set; }
    public long? RamTotal { get; set; }
    public string? WifiSsid { get; set; }
    public string? IpAddress { get; set; }
    public string? NetworkType { get; set; }
    public bool? IsDeviceSecure { get; set; }
    public bool? IsEncrypted { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? LocationAccuracy { get; set; }
    public DateTime? LocationAt { get; set; }
    public string? InstalledAppsJson { get; set; }
    public string? KioskPackage { get; set; }
    /// <summary>JSON array of geofence ids the device is currently inside (for enter/exit detection).</summary>
    public string? InsideGeofencesJson { get; set; }

    // Security signals
    public bool? IsRooted { get; set; }
    public string? RootReason { get; set; }
    public string? SimInfo { get; set; }
    public string? SimFingerprint { get; set; }
    /// <summary>The SIM fingerprint accepted as normal (first one seen, or accepted by an admin).</summary>
    public string? SimBaseline { get; set; }
    /// <summary>The SIM fingerprint theft protection last auto-acted on, so it fires once per new SIM (Feature 2).</summary>
    public string? TheftProtectedSim { get; set; }

    // Lost mode
    public bool LostMode { get; set; }
    public string? LostModeMessage { get; set; }
    public string? LostModePhone { get; set; }
    public DateTime? LostModeSince { get; set; }

    /// <summary>Firebase Cloud Messaging registration token, for instant wake-ups.</summary>
    public string? FcmToken { get; set; }
    public DateTime? FcmTokenAt { get; set; }

    // Policy
    public int? PolicyId { get; set; }
    public Policy? Policy { get; set; }
    public int AppliedPolicyVersion { get; set; }
    public string? PolicyError { get; set; }

    public int CheckInIntervalSeconds { get; set; } = 60;
    public DateTime EnrolledAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeenAt { get; set; }

    /// <summary>Optional end-user self-service code. When set, the holder can look up this
    /// device on the public portal and trigger safe self-help actions (ring, locate, lock, report lost).</summary>
    public string? PortalCode { get; set; }

    /// <summary>True for sample/demo devices created from the console (not a real enrolled phone).
    /// Shown with a "Demo" badge and always deletable, so they can be cleaned up after a demo.</summary>
    public bool IsDemo { get; set; }

    // Asset register (manually entered by admins; not reported by the device)
    /// <summary>Internal asset/inventory number, e.g. "PF-0042".</summary>
    public string? AssetTag { get; set; }
    public DateTime? PurchaseDate { get; set; }
    /// <summary>Free text so any currency/format works, e.g. "₹13,499".</summary>
    public string? PurchasePrice { get; set; }
    public DateTime? WarrantyUntil { get; set; }
    /// <summary>When the current holder (OwnerName) received the device.</summary>
    public DateTime? AssignedSince { get; set; }
    /// <summary>Condition noted when the device was last issued, e.g. "New, no marks".</summary>
    public string? IssueCondition { get; set; }
}

/// <summary>One issue/return of a device to or from a staff member, kept as a handover trail.</summary>
public class HandoverEvent
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    /// <summary>"Issued" or "Returned".</summary>
    public string Type { get; set; } = "Issued";
    public string Person { get; set; } = "";
    public string? Note { get; set; }
    /// <summary>Condition of the device at this handover, e.g. "New, no marks".</summary>
    public string? Condition { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    /// <summary>The admin who recorded this handover.</summary>
    public string? By { get; set; }
}

/// <summary>A saved snapshot of a policy's settings at a point in time, for history and restore.</summary>
public class PolicyVersion
{
    public long Id { get; set; }
    public int PolicyId { get; set; }
    public int Version { get; set; }
    public string Name { get; set; } = "";
    public string SettingsJson { get; set; } = "{}";
    /// <summary>Short human summary of what changed, e.g. "Camera turned off".</summary>
    public string? Summary { get; set; }
    public string? ChangedBy { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}

/// <summary>A risky action waiting for a second admin to approve before it runs.</summary>
public class PendingAction
{
    public long Id { get; set; }
    /// <summary>"command" (one device) or "broadcast" (a group).</summary>
    public string Kind { get; set; } = "command";
    public string CommandType { get; set; } = "";
    public Guid? DeviceId { get; set; }
    /// <summary>Human description of the device or target group.</summary>
    public string Target { get; set; } = "";
    public string? PayloadJson { get; set; }
    /// <summary>For a broadcast: the saved target descriptor, so it can be dispatched on approval.</summary>
    public string? BroadcastJson { get; set; }
    public string? Reason { get; set; }
    public string RequestedBy { get; set; } = "";
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Pending | Approved | Declined | Cancelled.</summary>
    public string Status { get; set; } = "Pending";
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
}

/// <summary>A console sign-in session, so a user can see where they are signed in and sign a device out.</summary>
public class UserSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int UserId { get; set; }
    public string? UserAgent { get; set; }
    public string? Ip { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAt { get; set; }
}

/// <summary>A read-only API key that lets an external system pull device/alert data over HTTP.
/// Only the SHA-256 hash is stored; the plaintext key is shown once at creation.</summary>
public class ApiKey
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string KeyHash { get; set; } = "";
    /// <summary>First few characters of the key, for display (e.g. "mdmk_AbCd").</summary>
    public string Prefix { get; set; } = "";
    public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public static class DeviceStatus
{
    public const string Active = "Active";
    public const string Retired = "Retired";
    public const string Wiped = "Wiped";
}

public class Policy
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>JSON-serialised <see cref="MdmServer.Services.PolicySettings"/>.</summary>
    public string SettingsJson { get; set; } = "{}";
    public int Version { get; set; } = 1;
    public bool IsDefault { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class Command
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public string Type { get; set; } = "";
    public string? PayloadJson { get; set; }
    public string Status { get; set; } = CommandStatus.Pending;
    public string? Result { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    /// <summary>When set, the device user tapped "Acknowledge" on a message that required it (read receipt).</summary>
    public DateTime? AcknowledgedAt { get; set; }
}

public static class CommandStatus
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
}

public class ManagedApp
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string PackageName { get; set; } = "";
    public string? VersionName { get; set; }
    public int? VersionCode { get; set; }
    public string FileName { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A file in the content library that admins can push to devices (documents, images, PDFs, etc.).
/// The device saves it to Downloads and notifies the user — transparent, no silent delivery.</summary>
public class ManagedFile
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string? UploadedBy { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}

public class EnrollmentToken
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Token { get; set; } = "";
    public int? PolicyId { get; set; }
    public string? Group { get; set; }
    public string? WifiSsid { get; set; }
    public string? WifiPassword { get; set; }
    public string? WifiSecurity { get; set; }
    public int? MaxUses { get; set; }
    public int Uses { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool Revoked { get; set; }
}

public class LocationPoint
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? Accuracy { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}

public class ScheduledTask
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Command to run — one of <see cref="MdmServer.Services.CommandTypes"/> in the schedulable set.</summary>
    public string CommandType { get; set; } = "";
    /// <summary>JSON payload for the command (e.g. {"text":"..."} for MESSAGE).</summary>
    public string? PayloadJson { get; set; }
    /// <summary>Only runs on devices in this group; empty = all devices.</summary>
    public string? Group { get; set; }
    /// <summary>When &gt; 0, run every this many minutes. 0 means daily mode.</summary>
    public int IntervalMinutes { get; set; }
    /// <summary>When set, run once a day at this many minutes past midnight UTC.</summary>
    public int? DailyAtMinutes { get; set; }
    /// <summary>Next time (UTC) the task is due; the worker uses this.</summary>
    public DateTime? NextRunAt { get; set; }
    public DateTime? LastRunAt { get; set; }
    public int LastRunCount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Geofence
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    /// <summary>Radius of the circular zone, in metres.</summary>
    public int RadiusMeters { get; set; } = 200;
    public bool Enabled { get; set; } = true;
    public bool AlertOnEnter { get; set; } = true;
    public bool AlertOnExit { get; set; } = true;
    /// <summary>Only applies to devices in this group; empty = all devices.</summary>
    public string? Group { get; set; }
    /// <summary>info | warning | critical — severity of the alert this zone raises.</summary>
    public string Severity { get; set; } = "warning";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class GeofenceEvent
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public int GeofenceId { get; set; }
    /// <summary>ENTER | EXIT</summary>
    public string Type { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}

public static class GeofenceEventTypes
{
    public const string Enter = "ENTER";
    public const string Exit = "EXIT";
}

public class AuditEntry
{
    public long Id { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Target { get; set; }
    public string? Details { get; set; }
    public string? Ip { get; set; }
}

/// <summary>
/// A smart (dynamic) device group: membership is computed from rules evaluated against
/// live device state, not assigned by hand. RulesJson is a JSON array of {field,op,value}.
/// </summary>
public class SmartGroup
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>"all" = every rule must match, "any" = at least one.</summary>
    public string Match { get; set; } = "all";
    /// <summary>JSON array of rules: [{"field":"androidApi","op":"lt","value":"29"}, …].</summary>
    public string RulesJson { get; set; } = "[]";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AppEvent
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    /// <summary>INSTALLED | UNINSTALLED | UPDATED</summary>
    public string Type { get; set; } = "";
    public string PackageName { get; set; } = "";
    public string? Label { get; set; }
    public string? VersionName { get; set; }
    public long? VersionCode { get; set; }
    public bool System { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}

/// <summary>A point-in-time battery reading, for health/charge trend charts.</summary>
public class BatterySample
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public int? Level { get; set; }
    public bool? Charging { get; set; }
    public double? TemperatureC { get; set; }
    public int? VoltageMv { get; set; }
    public string? Health { get; set; }
}

/// <summary>Aggregate daily foreground time for one app on one device. No message content — just how long each app was used.</summary>
public class AppUsageDay
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    /// <summary>Local calendar day on the device, as yyyy-MM-dd.</summary>
    public string Day { get; set; } = "";
    public string PackageName { get; set; } = "";
    public string? Label { get; set; }
    public long ForegroundSeconds { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class Setting
{
    public string Key { get; set; } = "";
    public string? Value { get; set; }
}

public class ComplianceRule
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>See <see cref="MdmServer.Services.ComplianceConditions"/>.</summary>
    public string Condition { get; set; } = "";
    /// <summary>Meaning depends on the condition (days, hours, percent).</summary>
    public int Threshold { get; set; }
    /// <summary>How long a device may stay in violation before the action runs.</summary>
    public int GraceMinutes { get; set; }
    /// <summary>See <see cref="MdmServer.Services.ComplianceActions"/>.</summary>
    public string Action { get; set; } = "ALERT";
    /// <summary>Text for MESSAGE and LOST_MODE actions.</summary>
    public string? ActionMessage { get; set; }
    /// <summary>Only devices in this group; empty = all devices.</summary>
    public string? Group { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class ComplianceViolation
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public int RuleId { get; set; }
    public string Details { get; set; } = "";
    public DateTime DetectedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ActionTakenAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
}

public class Alert
{
    public long Id { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    /// <summary>info | warning | critical</summary>
    public string Severity { get; set; } = "warning";
    public string Title { get; set; } = "";
    public string? Details { get; set; }
    public Guid? DeviceId { get; set; }
    public string? DeviceGroup { get; set; }
    public bool Acknowledged { get; set; }
    public string? AcknowledgedBy { get; set; }
}

// ── Stage 3 new features ───────────────────────────────────────────────

/// <summary>Daily mobile vs Wi-Fi data totals for one device (Feature 3). Bytes since the day began, device-local.</summary>
public class DataUsageDay
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    /// <summary>Local calendar day on the device, as yyyy-MM-dd.</summary>
    public string Day { get; set; } = "";
    public long MobileBytes { get; set; }
    public long WifiBytes { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A help request a staff member raised from the agent app on their phone (Feature 6).</summary>
public class HelpRequest
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    /// <summary>Short reason, e.g. "Can't install an app", chosen on the phone. Free text, never message content.</summary>
    public string Category { get; set; } = "";
    public string? Message { get; set; }
    public string? DeviceName { get; set; }
    public string? OwnerName { get; set; }
    public string? Group { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }
    public string? ResolvedBy { get; set; }
}

/// <summary>A shared work contact pushed to every managed phone's address book (Feature 12).</summary>
public class WorkContact
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string? Email { get; set; }
    public string? Title { get; set; }
    public int Sort { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A login for the client demo at /demo. It never opens the console: see DemoApi.</summary>
public class DemoLogin
{
    public int Id { get; set; }
    /// <summary>Who it is for, e.g. the client company.</summary>
    public string Name { get; set; } = "";
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public bool Stopped { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? CreatedBy { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public int LoginCount { get; set; }
}
