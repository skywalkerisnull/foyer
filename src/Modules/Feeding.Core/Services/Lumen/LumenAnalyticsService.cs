using Feeding.Models.Solids;
using Feeding.Models;
using Feeding.Services.Ui;

namespace Feeding.Services.Lumen;

/// <summary>
/// Server-side analytics for Lumen's compute tools (ADR-0009 Wave 1): per-day
/// rollups, WHO growth centiles, and a health-visit summary. Doing the maths here
/// (deterministically) keeps the model from computing averages/centiles in its
/// head, and returns compact JSON instead of hundreds of raw rows.
/// </summary>
public sealed class LumenAnalyticsService
{
    private readonly FeedingService _feeds;
    private readonly SleepSessionService _sleep;
    private readonly SolidsService _solids;
    private readonly MedicationService _meds;
    private readonly MeasurementService _meas;
    private readonly FoodReactionService _reactions;
    private readonly EventService _events;
    private readonly WhoGrowthChartService _who;
    private readonly BabyProfileService _baby;
    private readonly ITimezoneSessionService _tz;

    public LumenAnalyticsService(
        FeedingService feeds, SleepSessionService sleep, SolidsService solids,
        MedicationService meds, MeasurementService meas, FoodReactionService reactions,
        EventService events, WhoGrowthChartService who, BabyProfileService baby,
        ITimezoneSessionService tz)
    {
        _feeds = feeds; _sleep = sleep; _solids = solids; _meds = meds; _meas = meas;
        _reactions = reactions; _events = events; _who = who; _baby = baby; _tz = tz;
    }

    // ── Per-day rollup ─────────────────────────────────────────────────────────

    public async Task<object> GetDayRollupAsync(DateTime fromUtc, DateTime toUtc)
    {
        var feeds = await _feeds.GetEntriesInRangeAsync(fromUtc, toUtc);
        var sleeps = await _sleep.GetSleepSessionsInRangeAsync(fromUtc, toUtc);
        var fromDate = LocalDate(fromUtc);
        var toDate = LocalDate(toUtc);
        var solids = await _solids.GetLogsInRangeAsync(fromDate, toDate);

        var map = new Dictionary<DateOnly, DayAcc>();
        DayAcc Get(DateOnly d) { if (!map.TryGetValue(d, out var a)) { a = new DayAcc(); map[d] = a; } return a; }

        foreach (var f in feeds)
        {
            var a = Get(LocalDate(f.DateTime));
            a.Feeds++;
            if (f.IsBF) a.Breastfeeds++;
            a.BottleMl += ParseMl(f.AmountEBM) + ParseMl(f.AmountFormula);
        }
        foreach (var s in sleeps)
        {
            var a = Get(LocalDate(s.StartTime));
            a.Naps++;
            var mins = SessionMinutes(s);
            a.SleepMinutes += mins;
            if (mins > a.LongestStretch) a.LongestStretch = mins;
        }
        foreach (var grp in solids.GroupBy(s => (s.LogDate, Key: s.MealLogId.HasValue ? $"m{s.MealLogId}" : $"s{s.Id}")))
            Get(grp.Key.LogDate).SolidMeals++;

        var days = map.OrderBy(kv => kv.Key).Select(kv => new
        {
            date = kv.Key.ToString("dd/MM/yyyy"),
            feeds = kv.Value.Feeds,
            breastfeeds = kv.Value.Breastfeeds,
            bottleMl = kv.Value.BottleMl,
            naps = kv.Value.Naps,
            sleepMinutes = kv.Value.SleepMinutes,
            longestStretchMinutes = kv.Value.LongestStretch,
            solidMeals = kv.Value.SolidMeals,
        }).ToList();

        return new { window = new { from = Fmt(fromUtc), to = Fmt(toUtc) }, dayCount = days.Count, days };
    }

    // ── Growth centiles (WHO) ──────────────────────────────────────────────────

    public async Task<object> GetGrowthPercentilesAsync()
    {
        var dob = (await _baby.GetAsync()).DateOfBirth;
        int AgeMonthsAt(DateTime utc) => dob is { } d
            ? Math.Max(0, (int)((LocalDate(utc).DayNumber - d.DayNumber) / 30.4375))
            : 0;

        object? weight = null, height = null, head = null;

        var w = (await _meas.GetEveryWeightAsync()).FirstOrDefault();
        if (w is not null)
        {
            var am = AgeMonthsAt(w.DateTime);
            var a = _who.AssessWeight(w.NetWeightKilograms, am);
            weight = new { kg = Math.Round(w.NetWeightKilograms, 2), recorded = LocalDateStr(w.DateTime), ageMonths = am, percentile = a.IsOutOfRange ? (double?)null : Math.Round(a.Percentile), display = a.PercentileDisplay };
        }
        var h = (await _meas.GetEveryHeightAsync()).FirstOrDefault();
        if (h is not null)
        {
            var am = AgeMonthsAt(h.DateTime);
            var a = _who.AssessHeight(h.HeightCentimetres, am);
            height = new { cm = Math.Round(h.HeightCentimetres, 1), recorded = LocalDateStr(h.DateTime), ageMonths = am, percentile = a.IsOutOfRange ? (double?)null : Math.Round(a.Percentile), display = a.PercentileDisplay };
        }
        var hc = (await _meas.GetEveryHeadAsync()).FirstOrDefault();
        if (hc is not null)
            head = new { cm = Math.Round(hc.HeadCircumferenceCm, 1), recorded = LocalDateStr(hc.DateTime) };

        return new { note = "WHO centiles", weight, height, head };
    }

    // ── Health-visit summary ───────────────────────────────────────────────────

    public async Task<object> GetHealthSummaryAsync(DateTime fromUtc, DateTime toUtc)
    {
        var fromDate = LocalDate(fromUtc);
        var toDate = LocalDate(toUtc);
        var dayCount = Math.Max(1, toDate.DayNumber - fromDate.DayNumber + 1);

        var feeds = await _feeds.GetEntriesInRangeAsync(fromUtc, toUtc);
        var sleeps = await _sleep.GetSleepSessionsInRangeAsync(fromUtc, toUtc);
        var solids = await _solids.GetLogsInRangeAsync(fromDate, toDate);
        var reactions = await _reactions.GetReactionsInRangeAsync(fromDate, toDate);
        var doses = await _meds.GetDosesInRangeAsync(fromUtc, toUtc);
        var activeMeds = await _meds.GetActiveMedicinesAsync();
        var events = await _events.GetEventsInRangeAsync(fromUtc, toUtc);

        var sleepMins = sleeps.Sum(SessionMinutes);
        var foods = solids.Select(s => s.Food?.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();

        return new
        {
            window = new { from = Fmt(fromUtc), to = Fmt(toUtc), days = dayCount },
            growth = await GetGrowthPercentilesAsync(),
            feeding = new
            {
                total = feeds.Count,
                perDay = Math.Round(feeds.Count / (double)dayCount, 1),
                breastfeeds = feeds.Count(f => f.IsBF),
                bottleMlTotal = feeds.Sum(f => ParseMl(f.AmountEBM) + ParseMl(f.AmountFormula)),
            },
            sleep = new
            {
                naps = sleeps.Count,
                perDayMinutes = (int)Math.Round(sleepMins / (double)dayCount),
                longestStretchMinutes = sleeps.Count > 0 ? sleeps.Max(SessionMinutes) : 0,
            },
            solids = new { foodsIntroduced = foods.Count, foods, meals = solids.Count },
            reactions = reactions.OrderByDescending(r => r.ObservedAt).Select(r => new
            {
                date = LocalDateStr(r.ObservedAt), severity = r.Severity.InWords(),
                foods = r.SuspectedFoods.Select(f => f.Name), suspected = r.SuspectedCause, description = r.Description,
            }),
            medications = new { active = activeMeds.Select(m => m.Name), dosesInWindow = doses.Count },
            milestones = events.OrderBy(e => e.OccurredAt).Select(e => new
            {
                date = LocalDateStr(e.OccurredAt), category = e.Category.ToString(), title = e.Title,
            }),
        };
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private sealed class DayAcc
    {
        public int Feeds, Breastfeeds, BottleMl, Naps, SleepMinutes, LongestStretch, SolidMeals;
    }

    private DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(utc));
    private string LocalDateStr(DateTime utc) => _tz.ConvertUtcToUserLocal(utc).ToString("dd/MM/yyyy");
    private string Fmt(DateTime utc) => _tz.ConvertUtcToUserLocal(utc).ToString("dd/MM/yyyy HH:mm");

    private static int SessionMinutes(SleepSession s)
    {
        if (s.DurationMinutes is > 0) return s.DurationMinutes.Value;
        var mins = (int)Math.Round(((s.EndTime ?? DateTime.UtcNow) - s.StartTime).TotalMinutes);
        return mins < 0 ? 0 : mins;
    }

    private static int ParseMl(string? amount)
    {
        if (string.IsNullOrWhiteSpace(amount)) return 0;
        var digits = new string(amount.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return decimal.TryParse(digits, out var v) ? (int)Math.Round(v) : 0;
    }
}
