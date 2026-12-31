using Microsoft.EntityFrameworkCore;

namespace MdmServer.Data;

public class MdmDb(DbContextOptions<MdmDb> options) : DbContext(options)
{
    public DbSet<AdminUser> Users => Set<AdminUser>();
    public DbSet<DemoLogin> DemoLogins => Set<DemoLogin>();
    public DbSet<AccessPlan> AccessPlans => Set<AccessPlan>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Policy> Policies => Set<Policy>();
    public DbSet<Command> Commands => Set<Command>();
    public DbSet<ManagedApp> Apps => Set<ManagedApp>();
    public DbSet<ManagedFile> Files => Set<ManagedFile>();
    public DbSet<EnrollmentToken> EnrollmentTokens => Set<EnrollmentToken>();
    public DbSet<LocationPoint> Locations => Set<LocationPoint>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<ComplianceRule> ComplianceRules => Set<ComplianceRule>();
    public DbSet<ComplianceViolation> Violations => Set<ComplianceViolation>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<AppEvent> AppEvents => Set<AppEvent>();
    public DbSet<Geofence> Geofences => Set<Geofence>();
    public DbSet<GeofenceEvent> GeofenceEvents => Set<GeofenceEvent>();
    public DbSet<ScheduledTask> ScheduledTasks => Set<ScheduledTask>();
    public DbSet<AppUsageDay> AppUsage => Set<AppUsageDay>();
    public DbSet<BatterySample> BatterySamples => Set<BatterySample>();
    public DbSet<SmartGroup> SmartGroups => Set<SmartGroup>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<HandoverEvent> Handovers => Set<HandoverEvent>();
    public DbSet<PolicyVersion> PolicyVersions => Set<PolicyVersion>();
    public DbSet<PendingAction> PendingActions => Set<PendingAction>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<DataUsageDay> DataUsage => Set<DataUsageDay>();
    public DbSet<HelpRequest> HelpRequests => Set<HelpRequest>();
    public DbSet<WorkContact> WorkContacts => Set<WorkContact>();

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        // SQLite drops DateTimeKind; everything is stored as UTC, so mark it as UTC when read back.
        c.Properties<DateTime>().HaveConversion<UtcConverter>();
        c.Properties<DateTime?>().HaveConversion<UtcConverter>();
    }

    private class UtcConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<AdminUser>().HasIndex(u => u.Username).IsUnique();
        b.Entity<DemoLogin>().HasIndex(d => d.Username).IsUnique();
        b.Entity<AccessPlan>().HasIndex(p => p.Name).IsUnique();
        b.Entity<Device>().HasIndex(d => d.TokenHash).IsUnique();
        b.Entity<Device>().HasOne(d => d.Policy).WithMany().HasForeignKey(d => d.PolicyId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<Command>().HasIndex(c => new { c.DeviceId, c.Status });
        b.Entity<EnrollmentToken>().HasIndex(t => t.Token).IsUnique();
        b.Entity<LocationPoint>().HasIndex(l => new { l.DeviceId, l.At });
        b.Entity<AuditEntry>().HasIndex(a => a.At);
        b.Entity<Setting>().HasKey(s => s.Key);
        b.Entity<ManagedApp>().HasIndex(a => a.PackageName);
        b.Entity<ManagedFile>().HasIndex(f => f.UploadedAt);
        b.Entity<ComplianceViolation>().HasIndex(v => new { v.DeviceId, v.RuleId, v.ResolvedAt });
        b.Entity<Alert>().HasIndex(a => new { a.Acknowledged, a.At });
        b.Entity<AppEvent>().HasIndex(e => new { e.DeviceId, e.At });
        b.Entity<AppEvent>().HasIndex(e => e.At);
        b.Entity<GeofenceEvent>().HasIndex(e => new { e.DeviceId, e.At });
        b.Entity<GeofenceEvent>().HasIndex(e => e.At);
        b.Entity<AppUsageDay>().HasIndex(u => new { u.DeviceId, u.Day, u.PackageName }).IsUnique();
        b.Entity<AppUsageDay>().HasIndex(u => new { u.DeviceId, u.Day });
        b.Entity<BatterySample>().HasIndex(s => new { s.DeviceId, s.At });
        b.Entity<HandoverEvent>().HasIndex(h => new { h.DeviceId, h.At });
        b.Entity<PolicyVersion>().HasIndex(v => new { v.PolicyId, v.Version });
        b.Entity<PendingAction>().HasIndex(a => new { a.Status, a.RequestedAt });
        b.Entity<UserSession>().HasIndex(s => new { s.UserId, s.RevokedAt });
        b.Entity<DataUsageDay>().HasIndex(u => new { u.DeviceId, u.Day }).IsUnique();
        b.Entity<HelpRequest>().HasIndex(h => new { h.ResolvedAt, h.CreatedAt });
        b.Entity<HelpRequest>().HasIndex(h => h.DeviceId);
    }
}
