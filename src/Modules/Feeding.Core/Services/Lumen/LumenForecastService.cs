using Feeding.Models;
using Feeding.Services.Ui;

namespace Feeding.Services.Lumen;

/// <summary>
/// Deterministic forecasting for Lumen (ADR-0009 Wave 2 / FEAT lumen-forecasting):
/// next feed, next sleep, nap duration, bedtime — computed from the baby's OWN
/// logged history (median + IQR over a recency window, conditioned on time of day),
/// never by the model. When samples are thin it returns no number, just an age norm
/// as labelled context. Read-only.
/// </summary>
public sealed class LumenForecastService
{
    private const int RecencyDays = 28;
    private const int MinSamples = 5;

    private readonly FeedingService _feeds;
    private readonly SleepSessionService _sleep;
    private readonly BabyProfileService _baby;
    private readonly ITimezoneSessionService _tz;

    public LumenForecastService(
        FeedingService feeds, SleepSessionService sleep, BabyProfileService baby, ITimezoneSessionService tz)
    {
        _feeds = feeds; _sleep = sleep; _baby = baby; _tz = tz;
    }

    public async Task<object> ForecastAsync(string? type)
    {
        var t = (type ?? "").Trim().ToLowerInvariant();
        var ageMonths = await AgeMonthsAsync();
        return t switch
        {
            "next_feed" => await NextFeedAsync(ageMonths),
            "sleep_duration" or "wake_time" => await SleepDurationAsync(ageMonths),
            "next_sleep" => await NextSleepAsync(ageMonths),
            "bedtime" => await BedtimeAsync(ageMonths),
            _ => new { error = $"Unknown forecast type '{t}'. Use next_feed, sleep_duration, next_sleep, or bedtime." },
        };
    }

    // ── next_feed ──────────────────────────────────────────────────────────────
    private async Task<object> NextFeedAsync(int? ageMonths)
    {
        var feeds = (await _feeds.GetEntriesInRangeAsync(Now.AddDays(-RecencyDays), Now))
            .Where(f => f.IsBF || f.IsEBM || f.IsIF || f.OtherMilkFoodId != null).OrderBy(f => f.DateTime).ToList();
        var intervals = Gaps(feeds.Select(f => f.DateTime), capMinutes: 720);
        if (feeds.Count == 0 || intervals.Count < MinSamples)
            return Insufficient("next_feed", intervals.Count, AgeNorm("next_feed", ageMonths));

        var (med, q1, q3, n) = Stats(intervals);
        var last = feeds[^1].DateTime;
        var since = (int)Math.Round((Now - last).TotalMinutes);
        return new
        {
            type = "next_feed",
            currentState = new { lastFeed = Local(last), sinceLastMinutes = since },
            prediction = Local(last.AddMinutes(med)),
            window = new[] { Local(last.AddMinutes(q1)), Local(last.AddMinutes(q3)) },
            typicalIntervalMinutes = med,
            status = since >= med ? "due now" : "upcoming",
            basis = new { samples = n, windowDays = RecencyDays },
            ageNorm = AgeNorm("next_feed", ageMonths),
        };
    }

    // ── sleep_duration (+ wake time if asleep now) ───────────────────────────────
    private async Task<object> SleepDurationAsync(int? ageMonths)
    {
        var sleeps = await _sleep.GetSleepSessionsInRangeAsync(Now.AddDays(-RecencyDays), Now);
        var current = await _sleep.GetCurrentSessionAsync();
        var bucketHour = LocalHour(current?.StartTime ?? Now);
        var naps = sleeps.Where(s => s.EndTime.HasValue && Minutes(s) <= 240).ToList();

        // Prefer naps in the same time-of-day bucket; fall back to all naps.
        var sameBucket = naps.Where(s => Bucket(LocalHour(s.StartTime)) == Bucket(bucketHour)).Select(Minutes).ToList();
        var durations = sameBucket.Count >= MinSamples ? sameBucket : naps.Select(Minutes).ToList();
        var conditioned = sameBucket.Count >= MinSamples;
        if (durations.Count < MinSamples)
            return Insufficient("sleep_duration", durations.Count, AgeNorm("sleep_duration", ageMonths));

        var (med, q1, q3, n) = Stats(durations);
        if (current is not null)
        {
            var elapsed = (int)Math.Round((Now - current.StartTime).TotalMinutes);
            return new
            {
                type = "sleep_duration",
                currentState = new { asleepSince = Local(current.StartTime), elapsedMinutes = elapsed },
                predictedDurationMinutes = med,
                predictedWake = Local(current.StartTime.AddMinutes(med)),
                window = new[] { Local(current.StartTime.AddMinutes(q1)), Local(current.StartTime.AddMinutes(q3)) },
                status = elapsed >= med ? "may wake any time (already past their typical length)" : "asleep",
                basis = new { samples = n, conditionedOn = conditioned ? Bucket(bucketHour) : "all naps", windowDays = RecencyDays },
                ageNorm = AgeNorm("sleep_duration", ageMonths),
            };
        }
        return new
        {
            type = "sleep_duration",
            note = "Not asleep now — this is the likely length of the baby's next nap.",
            predictedDurationMinutes = med,
            windowMinutes = new[] { q1, q3 },
            basis = new { samples = n, conditionedOn = conditioned ? Bucket(bucketHour) : "all naps", windowDays = RecencyDays },
            ageNorm = AgeNorm("sleep_duration", ageMonths),
        };
    }

    // ── next_sleep (when should the baby go down) ──────────────────────────────────────
    private async Task<object> NextSleepAsync(int? ageMonths)
    {
        var sleeps = (await _sleep.GetSleepSessionsInRangeAsync(Now.AddDays(-RecencyDays), Now))
            .OrderBy(s => s.StartTime).ToList();
        var windows = WakeWindows(sleeps);
        if (windows.Count < MinSamples)
            return Insufficient("next_sleep", windows.Count, AgeNorm("next_sleep", ageMonths));

        var (med, q1, q3, n) = Stats(windows);
        var current = await _sleep.GetCurrentSessionAsync();
        if (current is not null)
            return new
            {
                type = "next_sleep",
                note = "The baby is asleep now; this is the typical awake window for after they wake.",
                currentState = new { asleepSince = Local(current.StartTime) },
                typicalWakeWindowMinutes = med,
                window = new[] { q1, q3 },
                basis = new { samples = n, windowDays = RecencyDays },
                ageNorm = AgeNorm("next_sleep", ageMonths),
            };

        var lastEnd = sleeps.Where(s => s.EndTime.HasValue).Select(s => s.EndTime!.Value).DefaultIfEmpty(Now).Max();
        var awake = (int)Math.Round((Now - lastEnd).TotalMinutes);
        return new
        {
            type = "next_sleep",
            currentState = new { lastWoke = Local(lastEnd), awakeMinutes = awake },
            prediction = Local(lastEnd.AddMinutes(med)),
            window = new[] { Local(lastEnd.AddMinutes(q1)), Local(lastEnd.AddMinutes(q3)) },
            typicalWakeWindowMinutes = med,
            status = awake >= med ? "due now" : "upcoming",
            basis = new { samples = n, windowDays = RecencyDays },
            ageNorm = AgeNorm("next_sleep", ageMonths),
        };
    }

    // ── bedtime ──────────────────────────────────────────────────────────────────
    private async Task<object> BedtimeAsync(int? ageMonths)
    {
        var sleeps = await _sleep.GetSleepSessionsInRangeAsync(Now.AddDays(-14), Now);
        // First evening (16:00–23:00 local) sleep-start each local day → minutes since midnight.
        var bedtimes = sleeps
            .Select(s => _tz.ConvertUtcToUserLocal(s.StartTime))
            .Where(l => l.Hour is >= 16 and <= 23)
            .GroupBy(l => l.Date)
            .Select(g => g.Min(l => (int)l.TimeOfDay.TotalMinutes))
            .ToList();
        if (bedtimes.Count < 4)
            return Insufficient("bedtime", bedtimes.Count, AgeNorm("bedtime", ageMonths));

        var (med, q1, q3, n) = Stats(bedtimes);
        return new
        {
            type = "bedtime",
            prediction = Hhmm(med),
            window = new[] { Hhmm(q1), Hhmm(q3) },
            basis = new { samples = n, windowDays = 14 },
            ageNorm = AgeNorm("bedtime", ageMonths),
        };
    }

    // ── rhythm (distributions) ───────────────────────────────────────────────────
    public async Task<object> GetRhythmAsync()
    {
        var feeds = (await _feeds.GetEntriesInRangeAsync(Now.AddDays(-RecencyDays), Now))
            .Where(f => f.IsBF || f.IsEBM || f.IsIF || f.OtherMilkFoodId != null).OrderBy(f => f.DateTime).Select(f => f.DateTime);
        var sleeps = (await _sleep.GetSleepSessionsInRangeAsync(Now.AddDays(-RecencyDays), Now))
            .OrderBy(s => s.StartTime).ToList();
        var naps = sleeps.Where(s => s.EndTime.HasValue && Minutes(s) <= 240).Select(Minutes).ToList();
        var nights = sleeps.Where(s => s.EndTime.HasValue && Minutes(s) > 240).Select(Minutes).ToList();
        return new
        {
            windowDays = RecencyDays,
            feedIntervalMinutes = Dist(Gaps(feeds, 720)),
            napDurationMinutes = Dist(naps),
            wakeWindowMinutes = Dist(WakeWindows(sleeps)),
            nightSleepMinutes = Dist(nights),
        };
    }

    // ── helpers ────────────────────────────────────────────────────────────────
    private static DateTime Now => DateTime.UtcNow;
    private string Local(DateTime utc) => _tz.ConvertUtcToUserLocal(utc).ToString("dd/MM HH:mm");
    private int LocalHour(DateTime utc) => _tz.ConvertUtcToUserLocal(utc).Hour;
    private static string Hhmm(int minutesSinceMidnight) => $"{minutesSinceMidnight / 60:00}:{minutesSinceMidnight % 60:00}";

    private static int Minutes(SleepSession s)
    {
        if (s.DurationMinutes is > 0) return s.DurationMinutes.Value;
        var m = (int)Math.Round(((s.EndTime ?? Now) - s.StartTime).TotalMinutes);
        return m < 0 ? 0 : m;
    }

    private static List<int> Gaps(IEnumerable<DateTime> times, int capMinutes)
    {
        var ts = times.OrderBy(x => x).ToList();
        var gaps = new List<int>();
        for (var i = 1; i < ts.Count; i++)
        {
            var g = (int)Math.Round((ts[i] - ts[i - 1]).TotalMinutes);
            if (g > 0 && g <= capMinutes) gaps.Add(g);
        }
        return gaps;
    }

    private static List<int> WakeWindows(List<SleepSession> sleeps)
    {
        var w = new List<int>();
        for (var i = 1; i < sleeps.Count; i++)
        {
            if (!sleeps[i - 1].EndTime.HasValue) continue;
            var g = (int)Math.Round((sleeps[i].StartTime - sleeps[i - 1].EndTime!.Value).TotalMinutes);
            if (g > 0 && g <= 480) w.Add(g);
        }
        return w;
    }

    private static (int Median, int Q1, int Q3, int N) Stats(List<int> xs)
    {
        var s = xs.OrderBy(x => x).ToList();
        return (Pct(s, 0.5), Pct(s, 0.25), Pct(s, 0.75), s.Count);
    }

    private static int Pct(List<int> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        var idx = (int)Math.Round(p * (sorted.Count - 1));
        return sorted[Math.Clamp(idx, 0, sorted.Count - 1)];
    }

    private static object Dist(List<int> xs)
    {
        var (m, q1, q3, n) = Stats(xs);
        return new { median = m, q1, q3, samples = n };
    }

    private static string Bucket(int hour) => hour switch
    {
        >= 5 and < 11 => "morning",
        >= 11 and < 16 => "afternoon",
        >= 16 and < 21 => "evening",
        _ => "night",
    };

    private static object Insufficient(string type, int samples, string ageNorm) => new
    {
        type,
        insufficientData = true,
        samples,
        note = "Not enough of the baby's own logged history yet for a confident forecast.",
        ageNorm,
    };

    private async Task<int?> AgeMonthsAsync()
    {
        try
        {
            var dob = (await _baby.GetAsync()).DateOfBirth;
            if (dob is { } d)
                return Math.Max(0, (int)((DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(Now)).DayNumber - d.DayNumber) / 30.4375));
        }
        catch (Exception ex) { _ = ex; }
        return null;
    }

    /// <summary>General age guidance — surfaced as CONTEXT only, never blended into the number.</summary>
    private static string AgeNorm(string type, int? ageMonths)
    {
        var m = ageMonths ?? -1;
        string ww = m < 0 ? "varies" : m <= 3 ? "~45–90 min" : m <= 6 ? "~2–2.5 h" : m <= 9 ? "~2.5–3.5 h" : m <= 12 ? "~3–4 h" : "~4–5 h";
        string fi = m < 0 ? "varies" : m <= 3 ? "~2–3 h" : m <= 6 ? "~3–4 h" : "~4 h (plus solids)";
        return type switch
        {
            "next_feed" => $"Typical feed spacing around this age is {fi} (general guidance — talk to your child-health nurse).",
            "next_sleep" => $"Typical awake window around this age is {ww} (general guidance — talk to your child-health nurse).",
            "sleep_duration" => "Day naps at this age vary widely (~30 min to ~2 h) (general guidance).",
            "bedtime" => "Settled bedtimes around this age are commonly ~18:00–20:00 (general guidance).",
            _ => "",
        };
    }
}
