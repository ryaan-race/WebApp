using System.Text.Json;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

public static class DbBootstrap
{
    /// <summary>
    /// Brings the database schema up to date. Databases made by the first release (created without
    /// migrations) are recognised and marked as being at the V1 baseline, so upgrading keeps their data.
    /// </summary>
    public static void Upgrade(MdmDb db, string? provider = null)
    {
        var isSqlite = (provider ?? "sqlite").Trim().ToLowerInvariant() is not ("postgres" or "postgresql" or "npgsql");
        if (!isSqlite)
        {
            // PostgreSQL: build the current schema directly on a fresh database.
            db.Database.EnsureCreated();
            Seed(db);
            return;
        }
        var conn = db.Database.GetDbConnection();
        conn.Open();
        try
        {
            bool TableExists(string name)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$n";
                var p = cmd.CreateParameter(); p.ParameterName = "$n"; p.Value = name; cmd.Parameters.Add(p);
                return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
            }
            if (TableExists("Devices") && !TableExists("__EFMigrationsHistory"))
            {
                var baseline = db.Database.GetMigrations().First();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);" +
                                  $"INSERT INTO \"__EFMigrationsHistory\" VALUES ('{baseline}', '8.0.11');";
                cmd.ExecuteNonQuery();
            }
        }
        finally { conn.Close(); }

        db.Database.Migrate();
        // A copy made for a backup (VACUUM INTO) is no longer in WAL mode, so after a restore readers and writers would block each other.
        if (db.Database.IsSqlite()) db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        Seed(db);
    }

    static void Seed(MdmDb db)
    {
        if (!db.Policies.Any())
        {
            db.Policies.Add(new Policy
            {
                Name = "Default",
                Description = "Applied to devices enrolled without a specific policy.",
                IsDefault = true,
                SettingsJson = JsonSerializer.Serialize(new PolicySettings(), Api.PoliciesApi.Json)
            });
        }
        if (!db.ComplianceRules.Any())
        {
            // Sensible starting rules: alert only, so nothing happens to devices until an admin opts in.
            db.ComplianceRules.AddRange(
                new ComplianceRule { Name = "Rooted or tampered device", Condition = ComplianceConditions.Rooted, Action = ComplianceActions.Alert },
                new ComplianceRule { Name = "SIM card changed", Condition = ComplianceConditions.SimChanged, Action = ComplianceActions.Alert },
                new ComplianceRule { Name = "Offline for 3 days", Condition = ComplianceConditions.OfflineHours, Threshold = 72, Action = ComplianceActions.Alert },
                new ComplianceRule { Name = "No screen lock", Condition = ComplianceConditions.NoPasscode, GraceMinutes = 1440, Action = ComplianceActions.Alert, Enabled = false });
        }
        db.SaveChanges();
    }
}

/// <summary>SQLite connections wait a moment for a lock instead of failing at once with "database is locked".</summary>
public class SqliteBusyWait : Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor
{
    public static readonly SqliteBusyWait Instance = new();
    static void Set(System.Data.Common.DbConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=10000;";
        cmd.ExecuteNonQuery();
    }
    public override void ConnectionOpened(System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEndEventData eventData) => Set(connection);
    public override Task ConnectionOpenedAsync(System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Set(connection);
        return Task.CompletedTask;
    }
}
