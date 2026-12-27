using Feeding.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

/// <summary>
/// Snapshot of database health/statistics for the v4 DbAdminScreen.
/// </summary>
public sealed record DbStats(
    int TotalEntries,
    int SoftDeleted,
    string DatabaseSizeLabel,
    DateTime? LastWriteUtc);

/// <summary>
/// Service backing the v4 DbAdminScreen. Owns the destructive ops (purge,
/// clear, reset) and the seed/backup orchestrations.
///
/// PRODUCTION SAFETY:
/// - <see cref="ResetDatabaseAsync"/> throws unless ASPNETCORE_ENVIRONMENT is
///   exactly "Development". Defence-in-depth against accidental prod nukes.
/// - Backup is a stubbed no-op (logs + returns). The real backup script
///   targets production and must NEVER be invoked from this screen.
/// </summary>
public class DatabaseManagementService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IHostEnvironment _env;
    private readonly FeedingService _feedingService;
    private readonly ILogger<DatabaseManagementService> _logger;

    public DatabaseManagementService(
        IDbContextFactory<FeedingContext> contextFactory,
        IHostEnvironment env,
        FeedingService feedingService,
        ILogger<DatabaseManagementService> logger)
    {
        _contextFactory = contextFactory;
        _env = env;
        _feedingService = feedingService;
        _logger = logger;
    }

    /// <summary>
    /// Hard-delete every soft-deleted record across every soft-deletable entity.
    /// Returns the total number of rows purged.
    /// </summary>
    public async Task<int> PurgeSoftDeletedAsync()
    {
        using var context = _contextFactory.CreateDbContext();

        var feedings = await context.FeedingEntries.IgnoreQueryFilters().Where(e => e.IsDeleted).ToListAsync();
        var sleeps = await context.SleepSessions.IgnoreQueryFilters().Where(e => e.IsDeleted).ToListAsync();
        var logs = await context.SolidFoodLogs.IgnoreQueryFilters().Where(e => e.IsDeleted).ToListAsync();
        var doses = await context.MedicationDoses.IgnoreQueryFilters().Where(e => e.IsDeleted).ToListAsync();
        var measurements = await context.Measurements.IgnoreQueryFilters().Where(e => e.IsDeleted).ToListAsync();
        var reactions = await context.FoodReactions.IgnoreQueryFilters().Where(e => e.IsDeleted).ToListAsync();

        context.FeedingEntries.RemoveRange(feedings);
        context.SleepSessions.RemoveRange(sleeps);
        context.SolidFoodLogs.RemoveRange(logs);
        context.MedicationDoses.RemoveRange(doses);
        context.Measurements.RemoveRange(measurements);
        context.FoodReactions.RemoveRange(reactions);

        var total = feedings.Count + sleeps.Count + logs.Count + doses.Count + measurements.Count + reactions.Count;
        await context.SaveChangesAsync();
        _logger.LogInformation("PurgeSoftDeletedAsync removed {Count} rows", total);
        return total;
    }

    /// <summary>
    /// Soft-delete all records across every entity (preserves history).
    /// </summary>
    public async Task<int> ClearAllEntriesAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        var now = DateTime.UtcNow;
        var count = 0;

        foreach (var e in await context.FeedingEntries.Where(e => !e.IsDeleted).ToListAsync())
        {
            e.IsDeleted = true; e.DeletedAt = now; count++;
        }
        foreach (var e in await context.SleepSessions.Where(e => !e.IsDeleted).ToListAsync())
        {
            e.IsDeleted = true; e.DeletedAt = now; count++;
        }
        foreach (var e in await context.SolidFoodLogs.Where(e => !e.IsDeleted).ToListAsync())
        {
            e.IsDeleted = true; e.DeletedAt = now; count++;
        }
        foreach (var e in await context.MedicationDoses.Where(e => !e.IsDeleted).ToListAsync())
        {
            e.IsDeleted = true; e.DeletedAt = now; count++;
        }
        foreach (var e in await context.Measurements.Where(e => !e.IsDeleted).ToListAsync())
        {
            e.IsDeleted = true; e.DeletedAt = now; count++;
        }
        foreach (var e in await context.FoodReactions.Where(e => !e.IsDeleted).ToListAsync())
        {
            e.IsDeleted = true; e.DeletedAt = now; count++;
        }

        await context.SaveChangesAsync();
        _logger.LogWarning("ClearAllEntriesAsync soft-deleted {Count} rows", count);
        return count;
    }

    /// <summary>
    /// Drops and recreates the database schema. DESTRUCTIVE.
    /// Throws unless the host environment is exactly "Development".
    /// </summary>
    public async Task ResetDatabaseAsync()
    {
        AssertDevelopmentOnly(nameof(ResetDatabaseAsync));

        using var context = _contextFactory.CreateDbContext();
        await context.Database.EnsureDeletedAsync();
        await context.Database.EnsureCreatedAsync();
        _logger.LogWarning("ResetDatabaseAsync: database schema recreated");
    }

    /// <summary>
    /// Returns counts and a friendly DB-size label (or "in-memory").
    /// </summary>
    public async Task<DbStats> GetStatsAsync()
    {
        using var context = _contextFactory.CreateDbContext();

        var total = await context.FeedingEntries.IgnoreQueryFilters().CountAsync();
        var deleted = await context.FeedingEntries.IgnoreQueryFilters().CountAsync(e => e.IsDeleted);

        DateTime? lastWrite = null;
        try
        {
            var dates = new List<DateTime>();
            var d1 = await context.FeedingEntries.IgnoreQueryFilters()
                .OrderByDescending(e => e.CreatedAt).Select(e => (DateTime?)e.CreatedAt).FirstOrDefaultAsync();
            if (d1.HasValue) dates.Add(d1.Value);
            var d2 = await context.SleepSessions.IgnoreQueryFilters()
                .OrderByDescending(e => e.CreatedAt).Select(e => (DateTime?)e.CreatedAt).FirstOrDefaultAsync();
            if (d2.HasValue) dates.Add(d2.Value);
            var d3 = await context.SolidFoodLogs.IgnoreQueryFilters()
                .OrderByDescending(e => e.CreatedAt).Select(e => (DateTime?)e.CreatedAt).FirstOrDefaultAsync();
            if (d3.HasValue) dates.Add(d3.Value);
            var d4 = await context.MedicationDoses.IgnoreQueryFilters()
                .OrderByDescending(e => e.CreatedAt).Select(e => (DateTime?)e.CreatedAt).FirstOrDefaultAsync();
            if (d4.HasValue) dates.Add(d4.Value);
            var d5 = await context.Measurements.IgnoreQueryFilters()
                .OrderByDescending(e => e.CreatedAt).Select(e => (DateTime?)e.CreatedAt).FirstOrDefaultAsync();
            if (d5.HasValue) dates.Add(d5.Value);
            if (dates.Count > 0) lastWrite = dates.Max();
        }
        catch { /* silent — last write is a nice-to-have */ }

        string sizeLabel;
        if (!context.Database.IsRelational())
        {
            sizeLabel = "in-memory";
        }
        else
        {
            try
            {
                var conn = context.Database.GetDbConnection();
                await conn.OpenAsync();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT pg_database_size(current_database())";
                var raw = await cmd.ExecuteScalarAsync();
                var bytes = raw is null ? 0L : Convert.ToInt64(raw);
                sizeLabel = FormatBytes(bytes);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "pg_database_size failed");
                sizeLabel = "n/a";
            }
        }

        return new DbStats(total, deleted, sizeLabel, lastWrite);
    }

    /// <summary>
    /// Stubbed. The real backup script targets the production DB and must NOT
    /// be invoked from the in-app admin screen. Wave 7 may wire a properly
    /// scoped backup runner. TODO: implement once a dev-safe path exists.
    /// </summary>
    public Task BackupNowAsync()
    {
        _logger.LogInformation("BackupNowAsync requested — stubbed (no-op). " +
            "Real backups must be triggered via scripts/backup.sh outside the app.");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Seed presets:
    /// - "empty"   → soft-clear everything.
    /// - "1week"   → call <see cref="FeedingService.SeedSampleDataAsync"/>.
    /// - "6months" → seed + add a longer history of entries.
    /// </summary>
    public async Task SeedAsync(string preset)
    {
        switch ((preset ?? string.Empty).ToLowerInvariant())
        {
            case "empty":
                await ClearAllEntriesAsync();
                break;
            case "1week":
            case "1w":
                await _feedingService.SeedSampleDataAsync();
                break;
            case "6months":
            case "6m":
                await _feedingService.SeedSampleDataAsync();
                await SeedSixMonthsAsync();
                break;
            default:
                throw new ArgumentException($"Unknown seed preset '{preset}'", nameof(preset));
        }
    }

    private async Task SeedSixMonthsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        var rand = new Random(42);
        var now = DateTime.UtcNow;
        var entries = new List<Feeding.Models.FeedingEntry>();
        for (int day = 0; day < 180; day++)
        {
            var feedsPerDay = 6 + rand.Next(0, 3);
            for (int f = 0; f < feedsPerDay; f++)
            {
                var dt = now.AddDays(-day).AddHours(-rand.Next(0, 24)).AddMinutes(-rand.Next(0, 60));
                entries.Add(new Feeding.Models.FeedingEntry
                {
                    DateTime = DateTime.SpecifyKind(dt, DateTimeKind.Utc),
                    IsBF = rand.Next(0, 2) == 0,
                    IsEBM = rand.Next(0, 4) == 0,
                    IsIF = rand.Next(0, 5) == 0,
                    CreatedAt = DateTime.UtcNow,
                });
            }
        }
        context.FeedingEntries.AddRange(entries);
        await context.SaveChangesAsync();
        _logger.LogInformation("SeedAsync(6months) inserted {Count} entries", entries.Count);
    }

    private void AssertDevelopmentOnly(string operationName)
    {
        var envName = _env?.EnvironmentName
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? string.Empty;
        if (!string.Equals(envName, "Development", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{operationName} is only permitted in Development (current: '{envName}').");
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / 1024d / 1024 / 1024:0.#} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / 1024d / 1024:0.#} MB";
        if (bytes >= 1024L) return $"{bytes / 1024d:0.#} KB";
        return $"{bytes} B";
    }
}
