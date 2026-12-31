using Feeding.Models.Solids;
using Feeding.Helpers;
using Feeding.Models;
using Feeding.Models.Chat;
using Feeding.Services.Ui;

namespace Feeding.Services.Lumen;

/// <summary>The server-built context for a Lumen turn: stats, the exact preview
/// rows shown under "Review N entries", and the seed text embedded in the system
/// prompt. Built server-side so the previewed payload == the sent payload
/// (docs/features/lumen-entry-points-and-handoffs.md).</summary>
public sealed record LumenContext(
    string Label,
    string RangeKey,
    DateTime FromUtc,
    DateTime ToUtc,
    IReadOnlyList<(string Key, int Value)> Stats,
    IReadOnlyList<string> PreviewLines,
    string SeedText)
{
    /// <summary>How many records there were beyond those in <see cref="PreviewLines"/>.</summary>
    public int More { get; init; }
}

/// <summary>Which kinds of record go in it: none of what's turned off, and for a chart only its own.</summary>
public sealed record LumenKinds(bool Feeds = true, bool Nappies = true, bool Sleep = true, bool Medicines = true, bool VitaminD = true, bool Measurements = true, bool Solids = true, bool Events = true);

/// <summary>
/// Builds the read-only data context for a Lumen conversation from the existing
/// domain services, formatted metric / 24h / local time. Default window is the
/// last 24 hours (ADR-0002); an explicit range/day overrides it.
/// </summary>
public sealed class LumenContextService
{
    private const int MaxPreviewRows = 40;

    private readonly FeedingService _feeds;
    private readonly SleepSessionService _sleep;
    private readonly MedicationService _meds;
    private readonly MeasurementService _meas;
    private readonly SolidsService _solids;
    private readonly FoodReactionService _reactions;
    private readonly EventService _events;
    private readonly ITimezoneSessionService _tz;
    private readonly BabyProfileService _baby;
    private readonly FeatureFlags.IChatbotCapabilities _caps;

    public LumenContextService(
        FeedingService feeds,
        SleepSessionService sleep,
        MedicationService meds,
        MeasurementService meas,
        SolidsService solids,
        FoodReactionService reactions,
        EventService events,
        ITimezoneSessionService tz,
        BabyProfileService baby,
        FeatureFlags.IChatbotCapabilities caps)
    {
        _feeds = feeds;
        _sleep = sleep;
        _meds = meds;
        _meas = meas;
        _solids = solids;
        _reactions = reactions;
        _events = events;
        _tz = tz;
        _baby = baby;
        _caps = caps;
    }

    /// <summary>Resolve a (sourceKind, rangeKey) into a UTC window + human label.</summary>
    public (DateTime FromUtc, DateTime ToUtc, string Label, string RangeKey) ResolveWindow(
        LumenSourceKind kind, string? rangeKey)
    {
        var nowUtc = DateTime.UtcNow;

        // A timeline day carries an explicit local date in rangeKey (yyyy-MM-dd).
        if (kind == LumenSourceKind.TimelineDay
            && DateTime.TryParse(rangeKey, out var localDay))
        {
            var startUtc = _tz.ConvertUserLocalToUtc(localDay.Date);
            var endUtc = _tz.ConvertUserLocalToUtc(localDay.Date.AddDays(1));
            return (startUtc, endUtc, $"Timeline · {localDay:dd/MM/yyyy}", rangeKey!);
        }

        // The first and last of some days somebody chose.
        if (kind == LumenSourceKind.TimelineDay && rangeKey?.Split("..") is [var first, var last]
            && DateTime.TryParse(first, out var from) && DateTime.TryParse(last, out var to))
        {
            return (_tz.ConvertUserLocalToUtc(from.Date), _tz.ConvertUserLocalToUtc(to.Date.AddDays(1)), $"{from:dd/MM/yyyy} to {to:dd/MM/yyyy}", rangeKey);
        }

        if (rangeKey == "Today" || (kind == LumenSourceKind.Today && rangeKey is not ("Last7Days" or "Last30Days" or "Last90Days" or "AllTime")))
        {
            return (_tz.ConvertUserLocalToUtc(_tz.ConvertUtcToUserLocal(nowUtc).Date), nowUtc, "today so far", "Today");
        }

        var (days, label, key) = rangeKey switch
        {
            "Last7Days" => (7, "last 7 days", "Last7Days"),
            "Last30Days" => (30, "last 30 days", "Last30Days"),
            "Last90Days" => (90, "last 90 days", "Last90Days"),
            "AllTime" => (3650, "all time", "AllTime"),
            _ => (1, "last 24 hours", "Last24h"),
        };
        return (nowUtc.AddDays(-days), nowUtc, label, key);
    }

    public async Task<LumenContext> BuildAsync(LumenSourceKind kind, string? rangeKey, CancellationToken ct = default, LumenKinds? of = null)
    {
        of ??= new();
        var (fromUtc, toUtc, label, key) = ResolveWindow(kind, rangeKey);

        // A feed and a nappy are one row, so each is told of by itself.
        var feeds = (await _feeds.GetEntriesInRangeAsync(fromUtc, toUtc)).Where(f => DescribeFeed(f, of) is not "logged" || (of.Feeds && of.Nappies)).ToList();
        var sleeps = of.Sleep ? await _sleep.GetSleepSessionsInRangeAsync(fromUtc, toUtc) : [];
        var doses = of.Medicines ? await _meds.GetDosesInRangeAsync(fromUtc, toUtc) : [];
        var temps = of.Measurements ? await _meas.GetTemperatureMeasurementsAsync(fromUtc, toUtc) : [];
        var weights = (await _meas.GetEveryWeightAsync())
            .Where(m => of.Measurements && m.DateTime >= fromUtc && m.DateTime <= toUtc).ToList();
        var heights = (await _meas.GetEveryHeightAsync())
            .Where(m => of.Measurements && m.DateTime >= fromUtc && m.DateTime <= toUtc).ToList();
        var fromDate = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(fromUtc));
        var toDate = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(toUtc));
        var solids = of.Solids ? await _solids.GetLogsInRangeAsync(fromDate, toDate, milk: false) : [];
        var reactions = of.Solids ? await _reactions.GetReactionsInRangeAsync(fromDate, toDate) : [];
        var events = of.Events ? await _events.GetEventsInRangeAsync(fromUtc, toUtc) : [];

        // ── Stats ────────────────────────────────────────────────────────────
        var bfCount = feeds.Count(f => of.Feeds && f.IsBF);
        var bottleMl = !of.Feeds ? 0 : feeds.Sum(f => ParseMl(f.AmountFormula) + ParseMl(f.AmountEBM));
        var wet = feeds.Count(f => of.Nappies && IsLogged(f.WetNappies));
        var dirty = feeds.Count(f => of.Nappies && IsLogged(f.DirtyNappies));
        var sleepMins = sleeps.Sum(s => SessionMinutes(s));

        var stats = new List<(string, int)>
        {
            ("feeds", of.Feeds ? feeds.Count : 0),
            ("breastfeeds", bfCount),
            ("bottle mL", bottleMl),
            ("wet nappies", wet),
            ("dirty nappies", dirty),
            ("sleep min", sleepMins),
            ("naps", sleeps.Count),
            ("meds", doses.Count),
            ("measurements", temps.Count + weights.Count + heights.Count),
            ("solids", solids.Count),
            ("reactions", reactions.Count),
            ("events", events.Count),
        };

        // ── Preview rows (the exact lines that will be sent) ──────────────────
        // Over more than a day a time alone could be any of them.
        var days = (toUtc - fromUtc).TotalHours > 25;
        string When(DateTime utc) => days ? $"{LocalDate(utc)} {LocalTime(utc)}" : LocalTime(utc);
        var rows = new List<(DateTime WhenUtc, string Line)>();
        foreach (var f in feeds) rows.Add((f.DateTime, $"{When(f.DateTime)} — {(of.Feeds ? "Feed" : "Nappy")}: {DescribeFeed(f, of)}"));
        foreach (var s in sleeps)
        {
            var dur = SessionMinutes(s);
            var endLabel = s.EndTime.HasValue ? LocalTime(s.EndTime.Value) : "ongoing";
            rows.Add((s.StartTime, $"{When(s.StartTime)}–{endLabel} — Sleep: {FmtDuration(dur)}"));
        }
        foreach (var d in doses)
            rows.Add((d.AdministeredAt, $"{When(d.AdministeredAt)} — Med: {d.Medicine?.Name ?? "medication"}"));
        foreach (var m in weights)
            rows.Add((m.DateTime, $"{When(m.DateTime)} — Weight: {Math.Round(m.WeightGrams / 1000m, 2)} kg"));
        foreach (var m in heights)
            rows.Add((m.DateTime, $"{When(m.DateTime)} — Height: {m.HeightCentimetres} cm"));
        foreach (var m in temps)
            rows.Add((m.DateTime, $"{When(m.DateTime)} — Temp: {Math.Round(m.TemperatureCelsius, 1)}°C"));
        // Group a meal's components (shared MealLogId) into one row with the food
        // names; standalone foods stay individual. Avoids ten duplicate "Breakfast"
        // rows and tells the model WHAT was actually eaten.
        foreach (var g in solids.GroupBy(s => s.MealLogId.HasValue ? $"m{s.MealLogId}" : $"s{s.Id}"))
        {
            var first = g.OrderBy(x => x.LoggedAt).First();
            var meal = first.MealType?.ToString() ?? "meal";
            var foods = string.Join(", ", g.Select(x => x.Food?.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct());
            rows.Add((first.LoggedAt,
                $"{When(first.LoggedAt)} — Solids ({meal}): {(foods.Length > 0 ? foods : "logged")}"));
        }
        foreach (var r in reactions)
            rows.Add((r.ObservedAt, $"{When(r.ObservedAt)} — Reaction: {r.Severity.InWords()}: {ClampText(r.Description)}"));
        foreach (var ev in events)
            rows.Add((ev.OccurredAt, $"{When(ev.OccurredAt)} — Event ({ev.Category}): {ev.Title}"
                + (string.IsNullOrWhiteSpace(ev.Notes) ? "" : $" — {ClampText(ev.Notes, 60)}")));

        var previewLines = rows
            .OrderByDescending(r => r.WhenUtc)
            .Take(MaxPreviewRows)
            .Select(r => r.Line)
            .ToList();

        // ── Seed text (embedded in the system prompt) ─────────────────────────
        // The baby profile + current-state grounding are NOT seeded every turn (token
        // economy) — the model pulls them via get_status only when a question needs
        // them. The seed is just the opened-window data context.
        var statLine = string.Join(", ", stats.Where(s => s.Item2 != 0).Select(s => $"{s.Item2} {s.Item1}"));
        var seed =
            $"Data context — {label} ({LocalTime(fromUtc)} {LocalDate(fromUtc)[..5]} to {LocalTime(toUtc)} {LocalDate(toUtc)[..5]}, local time).\n" +
            $"Totals: {(string.IsNullOrEmpty(statLine) ? "no records in this window" : statLine)}.\n" +
            (previewLines.Count > 0
                ? "Entries (newest first):\n" + string.Join("\n", previewLines)
                : "No individual entries in this window.");

        return new LumenContext(label, key, fromUtc, toUtc, stats, previewLines, seed) { More = rows.Count - previewLines.Count };
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private string LocalTime(DateTime utc) => _tz.ConvertUtcToUserLocal(utc).ToString("HH:mm");
    private string LocalDate(DateTime utc) => _tz.ConvertUtcToUserLocal(utc).ToString("dd/MM/yyyy");

    /// <summary>Profile + current state, fetched ON DEMAND by the get_status tool —
    /// kept OUT of the always-sent seed so we only spend tokens when a question needs it.</summary>
    public async Task<string> BuildStatusAsync()
    {
        var lines = new List<string>();
        var profile = await BuildProfileAsync();
        if (profile.Length > 0) lines.Add(profile);

        var current = await _sleep.GetCurrentSessionAsync();
        var nowParts = new List<string>
        {
            current is not null
                ? $"ASLEEP since {LocalTime(current.StartTime)} ({FmtDuration((int)Math.Round((DateTime.UtcNow - current.StartTime).TotalMinutes))} so far)"
                : "awake",
        };
        try
        {
            var lastFeed = (await _feeds.GetEntriesInRangeAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow))
                .Where(f => f.IsBF || f.IsEBM || f.IsIF || f.OtherMilkFoodId != null).OrderByDescending(f => f.DateTime).FirstOrDefault();
            if (lastFeed is not null)
                nowParts.Add($"last fed {FmtDuration((int)Math.Round((DateTime.UtcNow - lastFeed.DateTime).TotalMinutes))} ago (at {LocalTime(lastFeed.DateTime)})");
        }
        catch (Exception ex) { _ = ex; }
        try
        {
            var dayStart = _tz.ConvertUserLocalToUtc(_tz.ConvertUtcToUserLocal(DateTime.UtcNow).Date);
            var todaySleeps = await _sleep.GetSleepSessionsInRangeAsync(dayStart, DateTime.UtcNow);
            if (todaySleeps.Count > 0)
            {
                var part = $"{todaySleeps.Count} sleep{(todaySleeps.Count == 1 ? "" : "s")} so far today";
                var lastWoke = todaySleeps.Where(s => s.EndTime.HasValue).Select(s => s.EndTime!.Value)
                    .DefaultIfEmpty().Max();
                if (current is null && lastWoke != default) part += $" (last woke {LocalTime(lastWoke)})";
                nowParts.Add(part);
            }
        }
        catch (Exception ex) { _ = ex; }
        lines.Add("Right now: " + string.Join("; ", nowParts) + ".");
        return string.Join("\n", lines);
    }

    /// <summary>A stable "who is this baby" block so the model has baseline grounding
    /// (age, current weight, feeding mode, reactions, meds). Surfaced via get_status. Wave 1.</summary>
    private async Task<string> BuildProfileAsync()
    {
        var parts = new List<string>();

        var name = "the baby";
        try
        {
            var p = await _baby.GetAsync();
            if (_caps.NamesTheBaby && !string.IsNullOrWhiteSpace(p.Name)) name = p.Name;
            var localNow = _tz.ConvertUtcToUserLocal(DateTime.UtcNow);
            var age = p.DateOfBirth is { } dob ? AgeFormatter.FmtAge(dob, DateOnly.FromDateTime(localNow)) : null;
            parts.Add(age is null ? $"{name}." : $"{name} is {age}.");
        }
        catch (Exception ex) { _ = ex; parts.Add($"{name}."); }

        try
        {
            var w = (await _meas.GetEveryWeightAsync()).FirstOrDefault();
            if (w is not null)
                parts.Add($"Current weight {Math.Round(w.NetWeightKilograms, 2)} kg (recorded {LocalDate(w.DateTime)}).");
        }
        catch (Exception ex) { _ = ex; }

        try
        {
            var recent = await _feeds.GetEntriesInRangeAsync(DateTime.UtcNow.AddDays(-14), DateTime.UtcNow);
            var mode = DescribeFeedingMode(recent.Count(f => f.IsBF), recent.Count(f => f.IsEBM), recent.Count(f => f.IsIF), recent.Count(f => f.OtherMilkFoodId != null));
            if (mode is not null) parts.Add($"Feeding: {mode}.");
        }
        catch (Exception ex) { _ = ex; }

        try
        {
            var meds = await _meds.GetActiveMedicinesAsync();
            if (meds.Count > 0) parts.Add($"Active medications: {string.Join(", ", meds.Select(m => m.Name))}.");
        }
        catch (Exception ex) { _ = ex; }

        try
        {
            var from = DateOnly.MinValue; // A reaction doesn't lapse.
            var to = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(DateTime.UtcNow));
            var reactions = await _reactions.GetReactionsInRangeAsync(from, to);
            if (reactions.Count > 0)
            {
                var causes = reactions.SelectMany(r => r.SuspectedFoods.Select(f => (string?)f.Name).Append(r.SuspectedCause))
                    .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var causeStr = causes.Count > 0 ? $" (suspected: {string.Join(", ", causes)})" : "";
                parts.Add($"Logged reactions: {reactions.Count}{causeStr}.");
            }
        }
        catch (Exception ex) { _ = ex; }

        return parts.Count > 0 ? "Profile — " + string.Join(" ", parts) : "";
    }

    private static string? DescribeFeedingMode(int bf, int ebm, int formula, int other)
    {
        if (bf + ebm + formula + other == 0) return null;
        var kinds = new List<(string Label, int N)>();
        if (bf > 0) kinds.Add(("breast", bf));
        if (ebm > 0) kinds.Add(("expressed milk", ebm));
        if (formula > 0) kinds.Add(("formula", formula));
        if (other > 0) kinds.Add(("other milk", other));
        if (kinds.Count == 1) return kinds[0].Label + " only";
        var top = kinds.OrderByDescending(k => k.N).First().Label;
        return $"mixed ({string.Join(" + ", kinds.Select(k => k.Label))}, mostly {top})";
    }

    private static bool IsLogged(NappiesType? n) => n is not null;

    private static int SessionMinutes(SleepSession s)
    {
        if (s.DurationMinutes is > 0) return s.DurationMinutes.Value;
        var end = s.EndTime ?? DateTime.UtcNow;
        var mins = (int)Math.Round((end - s.StartTime).TotalMinutes);
        return mins < 0 ? 0 : mins;
    }

    private static string DescribeFeed(FeedingEntry f, LumenKinds of)
    {
        var parts = new List<string>();
        if (of.Feeds && f.IsBF) parts.Add(f.BFDurationMinutes is > 0 ? $"breast {f.BFDurationMinutes}m" : "breast");
        var ebm = ParseMl(f.AmountEBM);
        if (of.Feeds && ebm > 0) parts.Add($"EBM {ebm} mL");
        var formula = ParseMl(f.AmountFormula);
        if (of.Feeds && formula > 0) parts.Add($"formula {formula} mL");
        if (of.Feeds && f.OtherMilkFoodId != null) parts.Add($"{f.MilkName ?? "other milk"}{(f.OtherMilkMl is { } poured ? $" {poured} mL" : "")} (not formula or breast milk)");
        if (of.VitaminD && f.VitaminDAdministered) parts.Add("vitamin D");
        // Colour + bowels describe the stool → attach to the dirty nappy when present,
        // otherwise to the wet one, so no detail is silently dropped.
        var dirty = of.Nappies && IsLogged(f.DirtyNappies);
        if (of.Nappies && IsLogged(f.WetNappies))
            parts.Add(DescribeNappy("wet nappy", f.WetNappies, dirty ? null : f.NappiesColour, dirty ? null : f.Bowels));
        if (dirty)
            parts.Add(DescribeNappy("dirty nappy", f.DirtyNappies, f.NappiesColour, f.Bowels));
        return parts.Count > 0 ? string.Join(", ", parts) : "logged";
    }

    private static string DescribeNappy(string label, NappiesType? size, string? colour, BowelsType? bowels)
    {
        var d = new List<string>();
        if (SizeWord(size) is { } sz) d.Add(sz);
        if (!string.IsNullOrWhiteSpace(colour)) d.Add(colour.Trim());
        if (bowels.HasValue) d.Add(bowels.Value.ToString().ToLowerInvariant());
        return d.Count > 0 ? $"{label} ({string.Join(", ", d)})" : label;
    }

    private static string? SizeWord(NappiesType? s) => s switch
    {
        NappiesType.S => "small",
        NappiesType.M => "medium",
        NappiesType.L => "large",
        _ => null,
    };

    private static int ParseMl(string? amount)
    {
        if (string.IsNullOrWhiteSpace(amount)) return 0;
        var digits = new string(amount.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return decimal.TryParse(digits, out var v) ? (int)Math.Round(v) : 0;
    }

    private static string FmtDuration(int mins)
    {
        if (mins <= 0) return "0m";
        var h = mins / 60;
        var m = mins % 60;
        return h == 0 ? $"{m}m" : (m == 0 ? $"{h}h" : $"{h}h {m}m");
    }

    private static string ClampText(string? s, int max = 40)
        => string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)] + "…");
}
