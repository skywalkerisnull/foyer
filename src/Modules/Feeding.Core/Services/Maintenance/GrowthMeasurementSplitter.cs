using Feeding.Data;
using Feeding.Models.Measurements;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services.Maintenance;

/// <summary>
/// One-shot data migration: split every legacy <see cref="GrowthMeasurement"/>
/// row into a <see cref="WeightMeasurement"/> + <see cref="HeightMeasurement"/>
/// (+ <see cref="HeadCircumferenceMeasurement"/> if set) on the same timestamp,
/// then soft-delete the original Growth row.
///
/// The Profile / Measurements UI used to miss the latest height because the
/// "checkup" workflow wrote a Growth row that the per-type query (Height-only)
/// never saw. After this runs, every body measurement is in exactly one
/// per-type TPH bucket and queries against <c>HeightMeasurements</c> /
/// <c>WeightMeasurements</c> return the true latest reading.
///
/// IDEMPOTENT: skips Growth rows that have already been split (detected via
/// matching same-timestamp same-FeedingEntryId rows of the new type). Safe to
/// re-run on every app start.
///
/// SOFT-DELETE: the source Growth row stays in the table with IsDeleted=true
/// so the migration is reversible if a future bug is discovered. A later
/// commit can hard-delete + drop the Growth discriminator once we're
/// confident.
/// </summary>
public class GrowthMeasurementSplitter
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly ILogger<GrowthMeasurementSplitter> _logger;

    public GrowthMeasurementSplitter(
        IDbContextFactory<FeedingContext> contextFactory,
        ILogger<GrowthMeasurementSplitter> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        using var ctx = _contextFactory.CreateDbContext();

        // IgnoreQueryFilters so we also see already-soft-deleted Growth rows
        // (skip those — no point splitting a deleted row).
        var growths = await ctx.GrowthMeasurements
            .Where(g => !g.IsDeleted)
            .ToListAsync(ct);

        if (growths.Count == 0) return 0;

        // Pre-load the existing per-type rows in the affected (timestamp, feeding-entry)
        // space so we can detect rows the splitter already created on a prior run.
        var keys = growths
            .Select(g => new { g.DateTime, g.FeedingEntryId })
            .ToList();
        var datetimes = keys.Select(k => k.DateTime).Distinct().ToList();

        var existingWeights = await ctx.WeightMeasurements
            .Where(w => datetimes.Contains(w.DateTime))
            .Select(w => new { w.DateTime, w.FeedingEntryId })
            .ToListAsync(ct);
        var existingHeights = await ctx.HeightMeasurements
            .Where(h => datetimes.Contains(h.DateTime))
            .Select(h => new { h.DateTime, h.FeedingEntryId })
            .ToListAsync(ct);
        var existingHeads = await ctx.HeadCircumferenceMeasurements
            .Where(h => datetimes.Contains(h.DateTime))
            .Select(h => new { h.DateTime, h.FeedingEntryId })
            .ToListAsync(ct);

        bool WeightExists(DateTime dt, int? feid) =>
            existingWeights.Any(w => w.DateTime == dt && w.FeedingEntryId == feid);
        bool HeightExists(DateTime dt, int? feid) =>
            existingHeights.Any(h => h.DateTime == dt && h.FeedingEntryId == feid);
        bool HeadExists(DateTime dt, int? feid) =>
            existingHeads.Any(h => h.DateTime == dt && h.FeedingEntryId == feid);

        var splitCount = 0;
        foreach (var g in growths)
        {
            var dt = g.DateTime;
            var feid = g.FeedingEntryId;
            var newRows = new List<BaseMeasurement>();

            if (!WeightExists(dt, feid))
            {
                newRows.Add(new WeightMeasurement
                {
                    DateTime = dt,
                    FeedingEntryId = feid,
                    WeightGrams = g.WeightGrams,
                    IsClothed = g.IsClothed,
                    ScaleType = g.ScaleType,
                    HowSaid = g.HowSaid,
                    ClothingWeightGrams = g.ClothingWeightGrams,
                    Notes = g.Notes,
                    CreatedAt = DateTime.UtcNow
                });
            }

            if (!HeightExists(dt, feid))
            {
                newRows.Add(new HeightMeasurement
                {
                    DateTime = dt,
                    FeedingEntryId = feid,
                    HeightCentimetres = g.HeightCentimetres,
                    IsMeasuredLyingDown = g.IsMeasuredLyingDown,
                    Method = g.HeightMethod,
                    HowSaid = g.HowSaid,
                    Notes = g.Notes,
                    CreatedAt = DateTime.UtcNow
                });
            }

            if (g.HeadCircumferenceCm.HasValue && !HeadExists(dt, feid))
            {
                newRows.Add(new HeadCircumferenceMeasurement
                {
                    DateTime = dt,
                    FeedingEntryId = feid,
                    HeadCircumferenceCm = g.HeadCircumferenceCm.Value,
                    Notes = g.Notes,
                    CreatedAt = DateTime.UtcNow
                });
            }

            if (newRows.Count == 0)
            {
                // Already split on a prior run — just retire the Growth row.
                g.IsDeleted = true;
                g.DeletedAt = DateTime.UtcNow;
                continue;
            }

            ctx.AddRange(newRows);
            g.IsDeleted = true;
            g.DeletedAt = DateTime.UtcNow;
            splitCount++;
        }

        if (splitCount > 0 || growths.Count > 0)
        {
            await ctx.SaveChangesAsync(ct);
            _logger.LogInformation(
                "GrowthMeasurementSplitter: processed {Total} Growth rows, created split rows for {Split}",
                growths.Count, splitCount);
        }

        return splitCount;
    }
}
