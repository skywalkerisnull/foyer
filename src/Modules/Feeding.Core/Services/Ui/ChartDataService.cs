using System.Globalization;
using Feeding.Data;
using Feeding.Helpers;
using Feeding.Models;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services.Ui;

/// <summary>
/// Consolidated aggregation surface for the v4 charts pages. Each method
/// returns chart-ready rows already bucketed by user-local day / week, so
/// chart pages stay declarative ("display this series") and don't reach
/// into raw entities.
///
/// All time-range parameters are UTC; bucketing is performed against the
/// user's local timezone via <see cref="ITimezoneSessionService"/>.
/// </summary>
public class ChartDataService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly ITimezoneSessionService _tz;

    public ChartDataService(
        IDbContextFactory<FeedingContext> contextFactory,
        ITimezoneSessionService tz)
    {
        _contextFactory = contextFactory;
        _tz = tz;
    }

    // ── Records ─────────────────────────────────────────────────────────

    /// <summary>Daily intake mL/day split by source. BF is duration-only,
    /// so the BF column is "minutes nursed" (separate units) — pass to the
    /// effort chart, not the intake chart.</summary>
    public sealed record DailyIntakeRow(DateOnly Day, decimal EbmMl, decimal FormulaMl);

    /// <summary>Daily feed counts by source.</summary>
    public sealed record DailyFeedCountRow(DateOnly Day, int Bf, int Ebm, int Formula);

    /// <summary>Hour-of-day and minute scatter point for a single feed.</summary>
    public sealed record FeedClockPoint(DateOnly Day, double HourOfDay, string Source);

    /// <summary>Interval between consecutive feeds, hours.</summary>
    public sealed record FeedIntervalRow(DateOnly Day, double Hours);

    /// <summary>One BF session (duration in minutes) on a day.</summary>
    public sealed record BfSessionRow(DateOnly Day, double Minutes);

    /// <summary>Daily BF totals — sum of session minutes + session count.</summary>
    public sealed record BfDailyRow(DateOnly Day, double TotalMinutes, int SessionCount);

    /// <summary>Daily sleep totals (minutes) split by day/night. Night is
    /// defined as start-of-session falling between 18:00 and 06:00 local.</summary>
    public sealed record SleepDailyRow(DateOnly Day, double NightMinutes, double NapMinutes);

    /// <summary>Longest continuous sleep stretch per day, hours.</summary>
    public sealed record SleepStretchRow(DateOnly Day, double LongestStretchHours);

    /// <summary>Daily wet + dirty nappy counts.</summary>
    public sealed record NappyDailyRow(DateOnly Day, int Wet, int Dirty);

    /// <summary>Weekly solids variety + allergen exposure count.</summary>
    public sealed record SolidsWeekRow(DateOnly WeekStart, int UniqueFoods, int AllergenExposures, int Reactions);

    /// <summary>Med doses given in the rolling period before that day, plus
    /// the medicine's max-per-period for the reference band.</summary>
    public sealed record MedAdherenceRow(DateOnly Day, int MedicineId, string MedicineName, int DosesInPeriod, int? MaxPerPeriod, int? PeriodHours);

    /// <summary>One feeding event with its mL amount + source. Used by the
    /// per-feed view on the intake chart to show every event as a dot
    /// instead of (or alongside) the daily total stack.</summary>
    public sealed record FeedAmountRow(DateTime UtcDateTime, string Source, decimal Ml);

    /// <summary>One temperature reading. Used by the temperature trend
    /// chart. Method is preserved for the data table.</summary>
    public sealed record TemperatureRow(DateTime UtcDateTime, decimal Celsius, string Method);

    // ── Intake (chart 2) ────────────────────────────────────────────────

    public async Task<List<DailyIntakeRow>> GetDailyIntakeAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var entries = await ctx.FeedingEntries
            .Where(e => e.DateTime >= fromUtc && e.DateTime <= toUtc)
            .Select(e => new { e.DateTime, e.IsEBM, e.IsIF, e.AmountEBM, e.AmountFormula })
            .ToListAsync();

        return entries
            .GroupBy(e => _tz.ToUserDateOnly(e.DateTime))
            .OrderBy(g => g.Key)
            .Select(g => new DailyIntakeRow(
                g.Key,
                EbmMl:     g.Where(x => x.IsEBM).Sum(x => ParseMl(x.AmountEBM)),
                FormulaMl: g.Where(x => x.IsIF).Sum(x => ParseMl(x.AmountFormula))))
            .ToList();
    }

    /// <summary>One row per individual feed event with a parsed mL amount.
    /// Used by the per-feed scatter view on /charts/intake to plot every
    /// feed as its own dot. Filters out BF entries (duration-only, no mL)
    /// and any event whose amount field is empty or unparseable.</summary>
    public async Task<List<FeedAmountRow>> GetPerFeedAmountsAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var entries = await ctx.FeedingEntries
            .Where(e => e.DateTime >= fromUtc && e.DateTime <= toUtc)
            .Where(e => e.IsEBM || e.IsIF)
            .Select(e => new { e.DateTime, e.IsEBM, e.IsIF, e.AmountEBM, e.AmountFormula })
            .ToListAsync();

        var rows = new List<FeedAmountRow>(entries.Count);
        foreach (var e in entries)
        {
            if (e.IsEBM)
            {
                var ml = ParseMl(e.AmountEBM);
                if (ml > 0) rows.Add(new FeedAmountRow(e.DateTime, "ebm", ml));
            }
            if (e.IsIF)
            {
                var ml = ParseMl(e.AmountFormula);
                if (ml > 0) rows.Add(new FeedAmountRow(e.DateTime, "formula", ml));
            }
        }
        return rows.OrderBy(r => r.UtcDateTime).ToList();
    }

    /// <summary>Every temperature reading in the window, ordered oldest
    /// first. Used by /charts/temperature for the line + dots and the
    /// data table.</summary>
    public async Task<List<TemperatureRow>> GetTemperatureSeriesAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var entries = await ctx.TemperatureMeasurements
            .Where(t => t.DateTime >= fromUtc && t.DateTime <= toUtc)
            .OrderBy(t => t.DateTime)
            .Select(t => new { t.DateTime, t.TemperatureCelsius, t.Method })
            .ToListAsync();

        return entries
            .Select(t => new TemperatureRow(t.DateTime, t.TemperatureCelsius, t.Method.ToString()))
            .ToList();
    }

    // ── Feed counts + rhythm (chart 3) ──────────────────────────────────

    public async Task<List<DailyFeedCountRow>> GetDailyFeedCountsAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var entries = await ctx.FeedingEntries
            .Where(e => e.DateTime >= fromUtc && e.DateTime <= toUtc)
            .Where(e => e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null)
            .Select(e => new { e.DateTime, e.IsBF, e.IsEBM, e.IsIF })
            .ToListAsync();

        return entries
            .GroupBy(e => _tz.ToUserDateOnly(e.DateTime))
            .OrderBy(g => g.Key)
            .Select(g => new DailyFeedCountRow(
                g.Key,
                Bf:      g.Count(x => x.IsBF),
                Ebm:     g.Count(x => x.IsEBM),
                Formula: g.Count(x => x.IsIF)))
            .ToList();
    }

    public async Task<List<FeedClockPoint>> GetFeedClockPointsAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var entries = await ctx.FeedingEntries
            .Where(e => e.DateTime >= fromUtc && e.DateTime <= toUtc)
            .Where(e => e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null)
            .Select(e => new { e.DateTime, e.IsBF, e.IsEBM, e.IsIF })
            .ToListAsync();

        var rows = new List<FeedClockPoint>();
        foreach (var e in entries)
        {
            var local = _tz.ConvertUtcToUserLocal(e.DateTime);
            var hour = local.Hour + local.Minute / 60.0;
            var source = e.IsBF ? "bf" : e.IsEBM ? "ebm" : "formula";
            rows.Add(new FeedClockPoint(DateOnly.FromDateTime(local), hour, source));
        }
        return rows;
    }

    public async Task<List<FeedIntervalRow>> GetFeedIntervalsAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var times = await ctx.FeedingEntries
            .Where(e => e.DateTime >= fromUtc && e.DateTime <= toUtc)
            .Where(e => e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null)
            .OrderBy(e => e.DateTime)
            .Select(e => e.DateTime)
            .ToListAsync();

        var rows = new List<FeedIntervalRow>();
        for (var i = 1; i < times.Count; i++)
        {
            var gap = times[i] - times[i - 1];
            rows.Add(new FeedIntervalRow(_tz.ToUserDateOnly(times[i]), gap.TotalHours));
        }
        return rows;
    }

    // ── BF effort (chart 4) ─────────────────────────────────────────────

    public async Task<List<BfSessionRow>> GetBfSessionScatterAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var sessions = await ctx.FeedingEntries
            .Where(e => e.DateTime >= fromUtc && e.DateTime <= toUtc)
            .Where(e => e.IsBF && e.BFDurationMinutes != null && e.BFDurationMinutes > 0)
            .Select(e => new { e.DateTime, e.BFDurationMinutes })
            .ToListAsync();

        return sessions
            .Select(s => new BfSessionRow(_tz.ToUserDateOnly(s.DateTime), s.BFDurationMinutes!.Value))
            .OrderBy(r => r.Day)
            .ToList();
    }

    public async Task<List<BfDailyRow>> GetBfDailyTotalsAsync(DateTime fromUtc, DateTime toUtc)
    {
        var sessions = await GetBfSessionScatterAsync(fromUtc, toUtc);
        return sessions
            .GroupBy(s => s.Day)
            .OrderBy(g => g.Key)
            .Select(g => new BfDailyRow(g.Key, g.Sum(x => x.Minutes), g.Count()))
            .ToList();
    }

    // ── Sleep (chart 5) ────────────────────────────────────────────────

    public async Task<List<SleepDailyRow>> GetSleepDailyTotalsAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var sessions = await ctx.SleepSessions
            .Where(s => s.StartTime <= toUtc && (s.EndTime ?? DateTime.UtcNow) >= fromUtc)
            .Select(s => new { s.StartTime, s.EndTime })
            .ToListAsync();

        var byDay = new Dictionary<DateOnly, (double night, double nap)>();
        foreach (var s in sessions)
        {
            var startLocal = _tz.ConvertUtcToUserLocal(s.StartTime);
            var endLocal = _tz.ConvertUtcToUserLocal(s.EndTime ?? DateTime.UtcNow);
            var startHour = startLocal.Hour;
            // Bucket each session into the day it STARTED in user-local time.
            // Night = start between 18:00 and 06:00.
            var isNight = startHour >= 18 || startHour < 6;
            var minutes = Math.Max(0, (endLocal - startLocal).TotalMinutes);
            var day = DateOnly.FromDateTime(startLocal);
            byDay.TryGetValue(day, out var cur);
            cur = isNight
                ? (cur.night + minutes, cur.nap)
                : (cur.night, cur.nap + minutes);
            byDay[day] = cur;
        }

        return byDay
            .OrderBy(kv => kv.Key)
            .Select(kv => new SleepDailyRow(kv.Key, kv.Value.night, kv.Value.nap))
            .ToList();
    }

    public async Task<List<SleepStretchRow>> GetSleepLongestStretchAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var sessions = await ctx.SleepSessions
            .Where(s => s.StartTime <= toUtc && (s.EndTime ?? DateTime.UtcNow) >= fromUtc)
            .Select(s => new { s.StartTime, s.EndTime })
            .ToListAsync();

        return sessions
            .GroupBy(s => DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(s.StartTime)))
            .OrderBy(g => g.Key)
            .Select(g => new SleepStretchRow(
                g.Key,
                g.Max(s => Math.Max(0,
                    (_tz.ConvertUtcToUserLocal(s.EndTime ?? DateTime.UtcNow)
                     - _tz.ConvertUtcToUserLocal(s.StartTime)).TotalHours))))
            .ToList();
    }

    /// <summary>Heatmap: for each day in range, the fraction (0–1) of each
    /// hour spent asleep. Used by the 24h sleep distribution chart.</summary>
    public async Task<List<(DateOnly Day, double[] HourFractions)>> GetSleepHeatmapAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var sessions = await ctx.SleepSessions
            .Where(s => s.StartTime <= toUtc && (s.EndTime ?? DateTime.UtcNow) >= fromUtc)
            .Select(s => new { s.StartTime, s.EndTime })
            .ToListAsync();

        var minutesByDay = new Dictionary<DateOnly, double[]>();
        DateOnly DayOf(DateTime utc) => DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(utc));

        // Walk the from..to range so empty days still appear (zero row).
        var fromDay = DayOf(fromUtc);
        var toDay = DayOf(toUtc);
        for (var d = fromDay; d <= toDay; d = d.AddDays(1))
        {
            minutesByDay[d] = new double[24];
        }

        foreach (var s in sessions)
        {
            var startLocal = _tz.ConvertUtcToUserLocal(s.StartTime);
            var endLocal = _tz.ConvertUtcToUserLocal(s.EndTime ?? DateTime.UtcNow);

            // Walk minute-by-minute is too slow on a 90d range; advance by
            // hour boundaries instead. Each iteration credits one hour-cell
            // with the minutes that overlapped.
            var cursor = startLocal;
            while (cursor < endLocal)
            {
                var hourEnd = new DateTime(cursor.Year, cursor.Month, cursor.Day, cursor.Hour, 0, 0, DateTimeKind.Local).AddHours(1);
                var sliceEnd = endLocal < hourEnd ? endLocal : hourEnd;
                var sliceMins = (sliceEnd - cursor).TotalMinutes;
                var day = DateOnly.FromDateTime(cursor);
                if (minutesByDay.TryGetValue(day, out var arr))
                {
                    arr[cursor.Hour] += sliceMins;
                }
                cursor = sliceEnd;
            }
        }

        return minutesByDay
            .OrderBy(kv => kv.Key)
            .Select(kv => (kv.Key, kv.Value.Select(m => Math.Clamp(m / 60.0, 0, 1)).ToArray()))
            .ToList();
    }

    // ── Nappies (chart 6) ──────────────────────────────────────────────

    public async Task<List<NappyDailyRow>> GetNappyDailyCountsAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var entries = await ctx.FeedingEntries
            .Where(e => e.DateTime >= fromUtc && e.DateTime <= toUtc)
            .Where(e => e.WetNappies != null || e.DirtyNappies != null)
            .Select(e => new { e.DateTime, e.WetNappies, e.DirtyNappies })
            .ToListAsync();

        return entries
            .GroupBy(e => _tz.ToUserDateOnly(e.DateTime))
            .OrderBy(g => g.Key)
            .Select(g => new NappyDailyRow(
                g.Key,
                Wet:   g.Count(x => x.WetNappies != null),
                Dirty: g.Count(x => x.DirtyNappies != null)))
            .ToList();
    }

    // ── Solids (chart 7) ───────────────────────────────────────────────

    public async Task<List<SolidsWeekRow>> GetSolidsWeeklyAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var fromDate = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(fromUtc));
        var toDate   = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(toUtc));

        var logs = await ctx.SolidFoodLogs
            .Where(l => l.LogDate >= fromDate && l.LogDate <= toDate)
            .Select(l => new { l.FoodId, l.LogDate })
            .ToListAsync();

        var allergenFoodIds = await ctx.SolidFoods
            .Where(f => f.Classifications.Any(c => c.Name == "Allergen"))
            .Select(f => f.Id)
            .ToListAsync();
        var allergenSet = allergenFoodIds.ToHashSet();

        var reactions = await ctx.FoodReactions
            .Where(r => r.ReactionDate >= fromDate && r.ReactionDate <= toDate)
            .Select(r => r.ReactionDate)
            .ToListAsync();

        var weeks = new Dictionary<DateOnly, (HashSet<int> foods, int allergens, int reactions)>();
        DateOnly WeekStart(DateOnly d)
        {
            // ISO Monday-start week. dayOfWeek: Sunday=0..Saturday=6.
            var dow = (int)d.DayOfWeek;
            var offset = dow == 0 ? 6 : dow - 1;
            return d.AddDays(-offset);
        }

        foreach (var l in logs)
        {
            var w = WeekStart(l.LogDate);
            if (!weeks.TryGetValue(w, out var bucket))
            {
                bucket = (new HashSet<int>(), 0, 0);
            }
            bucket.foods.Add(l.FoodId);
            if (allergenSet.Contains(l.FoodId)) bucket.allergens++;
            weeks[w] = bucket;
        }
        foreach (var r in reactions)
        {
            var w = WeekStart(r);
            if (!weeks.TryGetValue(w, out var bucket))
            {
                bucket = (new HashSet<int>(), 0, 0);
            }
            bucket.reactions++;
            weeks[w] = bucket;
        }

        return weeks
            .OrderBy(kv => kv.Key)
            .Select(kv => new SolidsWeekRow(kv.Key, kv.Value.foods.Count, kv.Value.allergens, kv.Value.reactions))
            .ToList();
    }

    // ── Medications (chart 8) ───────────────────────────────────────────

    public async Task<List<MedAdherenceRow>> GetMedAdherenceAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var ctx = _contextFactory.CreateDbContext();
        var given = await ctx.Medicines.Where(m => ctx.MedicinesForBabies.Any(f => f.MedicineId == m.Id && f.Given)).ToListAsync();
        var theirs = await MedicationService.TheirsAsync(ctx);
        var medicines = given.Select(m => (m.Id, m.Name, Limits: MedicineLimits.Of(m, theirs[m.Id]))).Select(m => new { m.Id, m.Name, m.Limits.MaxDosesPerPeriod, m.Limits.PeriodHours }).ToList();

        // Doses across [fromUtc - maxPeriod, toUtc] so the first day's rolling
        // window has lookback coverage. Use the longest period across active
        // meds as the lookback (cheap upper bound).
        var maxPeriodH = medicines.Max(m => m.PeriodHours ?? 24);
        var lookbackFrom = fromUtc.AddHours(-maxPeriodH);

        var doses = await ctx.MedicationDoses
            .Where(d => d.AdministeredAt >= lookbackFrom && d.AdministeredAt <= toUtc)
            .Select(d => new { d.MedicineId, d.AdministeredAt })
            .ToListAsync();

        var fromDay = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(fromUtc));
        var toDay   = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(toUtc));

        var rows = new List<MedAdherenceRow>();
        foreach (var med in medicines)
        {
            var medDoses = doses.Where(d => d.MedicineId == med.Id).Select(d => d.AdministeredAt).ToList();
            for (var day = fromDay; day <= toDay; day = day.AddDays(1))
            {
                // Window is "doses given in the period ending at end-of-day local".
                var endOfDayUtc = _tz.ConvertUserLocalToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue).AddTicks(-1));
                var startOfWindow = med.PeriodHours.HasValue
                    ? endOfDayUtc.AddHours(-med.PeriodHours.Value)
                    : endOfDayUtc.AddHours(-24);
                var count = medDoses.Count(t => t >= startOfWindow && t <= endOfDayUtc);
                rows.Add(new MedAdherenceRow(day, med.Id, med.Name, count, med.MaxDosesPerPeriod, med.PeriodHours));
            }
        }
        return rows;
    }

    // ── Nursery / ambient temperature ───────────────────────────────────

    /// <summary>
    /// Ambient temperature for one sensor channel (the nursery) as a time series
    /// binned into <paramref name="binMinutes"/> averages — a curve through the
    /// day rather than one summary point per day. Bins are floored in UTC (15-min
    /// bins align with local time since AU offsets are whole hours).
    /// </summary>
    public async Task<List<NurseryTempPoint>> GetNurseryTemperatureSeriesAsync(DateTime fromUtc, DateTime toUtc, int channel, int binMinutes)
    {
        if (binMinutes < 1) binMinutes = 15;
        using var ctx = _contextFactory.CreateDbContext();
        var readings = await ctx.EnvironmentReadings
            .Where(r => r.Channel == channel && r.RecordedAt >= fromUtc && r.RecordedAt <= toUtc)
            .Select(r => new { r.RecordedAt, r.TemperatureCelsius })
            .ToListAsync();

        var binTicks = TimeSpan.FromMinutes(binMinutes).Ticks;
        return readings
            .GroupBy(r => new DateTime((r.RecordedAt.Ticks / binTicks) * binTicks, DateTimeKind.Utc))
            .OrderBy(g => g.Key)
            .Select(g => new NurseryTempPoint(
                g.Key,
                Math.Round((double)g.Average(x => x.TemperatureCelsius), 1),
                g.Count()))
            .ToList();
    }

    public sealed record NurseryTempPoint(DateTime BucketStartUtc, double AvgC, int Samples);

    // ── Helpers ─────────────────────────────────────────────────────────

    private static decimal ParseMl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        // Strip trailing units like "mL" / "ml" / "approx" and parse the
        // leading numeric chunk. Free-text fields in the feed form can
        // contain anything.
        var trimmed = raw.Trim();
        var sb = new System.Text.StringBuilder();
        foreach (var c in trimmed)
        {
            if (char.IsDigit(c) || c == '.') sb.Append(c);
            else if (sb.Length > 0) break;
        }
        return decimal.TryParse(sb.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
            ? v : 0m;
    }
}
