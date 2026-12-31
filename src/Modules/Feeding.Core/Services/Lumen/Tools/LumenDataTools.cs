using Feeding.Models.Solids;
using System.Text.Json;
using Feeding.Models;
using Feeding.Models.Chat;

namespace Feeding.Services.Lumen.Tools;

/// <summary>Shared base: range parsing (local→UTC) + local formatting + JSON.</summary>
public abstract class LumenToolBase : ILumenTool
{
    protected readonly ITimezoneSessionService Tz;
    protected LumenToolBase(ITimezoneSessionService tz) => Tz = tz;

    public abstract string Name { get; }
    public abstract string Description { get; }
    public virtual string ParametersSchemaJson => RangeSchema;
    public abstract Task<string> ExecuteAsync(JsonElement args, CancellationToken ct);

    protected const string RangeSchema = """
        {"type":"object","properties":{
          "from":{"type":"string","description":"Window start, local date or datetime (e.g. 2026-05-20 or 2026-05-20T08:00). Optional; default 24h ago."},
          "to":{"type":"string","description":"Window end, local date or datetime. Optional; default now."}
        }}
        """;

    protected (DateTime FromUtc, DateTime ToUtc) ParseRange(JsonElement args)
    {
        var toUtc = DateTime.UtcNow;
        var fromUtc = toUtc.AddDays(-1);
        if (args.ValueKind == JsonValueKind.Object)
        {
            if (TryLocalToUtc(args, "from", out var f)) fromUtc = f;
            if (TryLocalToUtc(args, "to", out var t)) toUtc = t;
        }
        return (fromUtc, toUtc);
    }

    private bool TryLocalToUtc(JsonElement args, string prop, out DateTime utc)
    {
        utc = default;
        if (args.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            && DateTime.TryParse(el.GetString(), out var local))
        {
            utc = Tz.ConvertUserLocalToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified));
            return true;
        }
        return false;
    }

    protected string Local(DateTime utc) => Tz.ConvertUtcToUserLocal(utc).ToString("dd/MM HH:mm");

    protected static string J(object o) => JsonSerializer.Serialize(o);

    protected static int ParseMl(string? amount)
    {
        if (string.IsNullOrWhiteSpace(amount)) return 0;
        var digits = new string(amount.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return decimal.TryParse(digits, out var v) ? (int)Math.Round(v) : 0;
    }

    /// <summary>Nappy size as a clear word the model can reason over (S/M/L → small/medium/large).</summary>
    protected static string? NappySize(NappiesType? s) => s switch
    {
        NappiesType.S => "small",
        NappiesType.M => "medium",
        NappiesType.L => "large",
        NappySizes.NotSaid => "yes, size not said",
        _ => null,
    };
}

public sealed class GetFeedsTool : LumenToolBase
{
    private readonly FeedingService _feeds;
    public GetFeedsTool(FeedingService feeds, ITimezoneSessionService tz) : base(tz) => _feeds = feeds;

    public override string Name => "get_feeds";
    public override string Description =>
        "List feeding entries (breast/EBM/formula with volumes in mL, nappies with size/colour/consistency, vitamin D, notes) in a time window.";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        var list = await _feeds.GetEntriesInRangeAsync(f, t);
        var feeds = list.OrderBy(x => x.DateTime).Select(x => new
        {
            time = Local(x.DateTime),
            breastfed = x.IsBF,
            bfMinutes = x.BFDurationMinutes,
            ebmMl = ParseMl(x.AmountEBM),
            formulaMl = ParseMl(x.AmountFormula),
            otherMilk = x.OtherMilkFoodId is null ? null : x.MilkName,
            otherMilkMl = x.OtherMilkMl,
            vitaminD = x.VitaminDAdministered,
            wetNappySize = NappySize(x.WetNappies),
            dirtyNappySize = NappySize(x.DirtyNappies),
            nappyColour = x.NappiesColour,
            bowels = x.Bowels?.ToString(),   // Wet (loose) / Dry (firm)
            notes = x.ClinicalComments,
        });
        return J(new { window = new { from = Local(f), to = Local(t) }, count = list.Count, feeds });
    }
}

public sealed class GetSleepTool : LumenToolBase
{
    private readonly SleepSessionService _sleep;
    public GetSleepTool(SleepSessionService sleep, ITimezoneSessionService tz) : base(tz) => _sleep = sleep;

    public override string Name => "get_sleep";
    public override string Description => "List sleep sessions (start, end, duration in minutes) in a time window.";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        var list = await _sleep.GetSleepSessionsInRangeAsync(f, t);
        var totalMin = 0;
        var sessions = list.OrderBy(s => s.StartTime).Select(s =>
        {
            var mins = s.DurationMinutes is > 0
                ? s.DurationMinutes.Value
                : Math.Max(0, (int)Math.Round(((s.EndTime ?? DateTime.UtcNow) - s.StartTime).TotalMinutes));
            totalMin += mins;
            return new { start = Local(s.StartTime), end = s.EndTime.HasValue ? Local(s.EndTime.Value) : null, minutes = mins };
        }).ToList();
        var durations = sessions.Select(s => s.minutes).ToList();
        return J(new
        {
            window = new { from = Local(f), to = Local(t) },
            count = sessions.Count,
            totalMinutes = totalMin,
            averageMinutes = durations.Count > 0 ? (int)Math.Round(durations.Average()) : 0,
            longestMinutes = durations.Count > 0 ? durations.Max() : 0,
            shortestMinutes = durations.Count > 0 ? durations.Min() : 0,
            sessions,
        });
    }
}

public sealed class GetMedicationsTool : LumenToolBase
{
    private readonly MedicationService _meds;
    public GetMedicationsTool(MedicationService meds, ITimezoneSessionService tz) : base(tz) => _meds = meds;

    public override string Name => "get_medications";
    public override string Description => "List medication doses (time, medicine, notes) in a time window.";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        var list = await _meds.GetDosesInRangeAsync(f, t);
        var doses = list.OrderBy(d => d.AdministeredAt).Select(d => new
        {
            time = Local(d.AdministeredAt),
            medicine = d.Medicine?.Name ?? "medication",
            notes = d.Notes,
        });
        return J(new { window = new { from = Local(f), to = Local(t) }, count = list.Count, doses });
    }
}

public sealed class GetMeasurementsTool : LumenToolBase
{
    private readonly MeasurementService _meas;
    public GetMeasurementsTool(MeasurementService meas, ITimezoneSessionService tz) : base(tz) => _meas = meas;

    public override string Name => "get_measurements";
    public override string Description =>
        "List weight (kg), height (cm) and temperature (°C) measurements in a time window.";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        var temps = await _meas.GetTemperatureMeasurementsAsync(f, t);
        var weights = (await _meas.GetEveryWeightAsync()).Where(m => m.DateTime >= f && m.DateTime <= t);
        var heights = (await _meas.GetEveryHeightAsync()).Where(m => m.DateTime >= f && m.DateTime <= t);
        return J(new
        {
            window = new { from = Local(f), to = Local(t) },
            weights = weights.OrderBy(m => m.DateTime).Select(m => new { time = Local(m.DateTime), kg = Math.Round(m.WeightGrams / 1000m, 2) }),
            heights = heights.OrderBy(m => m.DateTime).Select(m => new { time = Local(m.DateTime), cm = m.HeightCentimetres }),
            temperatures = temps.OrderBy(m => m.DateTime).Select(m => new { time = Local(m.DateTime), celsius = m.TemperatureCelsius }),
        });
    }
}

public sealed class GetSolidsTool : LumenToolBase
{
    private readonly SolidsService _solids;
    public GetSolidsTool(SolidsService solids, ITimezoneSessionService tz) : base(tz) => _solids = solids;

    public override string Name => "get_solids";
    public override string Description =>
        "List solid foods given in a time window, grouped into meals (a meal lists its component food/ingredient names) with the meal type (Breakfast/Lunch/Dinner/Snack).";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        var fromDate = DateOnly.FromDateTime(Tz.ConvertUtcToUserLocal(f));
        var toDate = DateOnly.FromDateTime(Tz.ConvertUtcToUserLocal(t));
        var logs = await _solids.GetLogsInRangeAsync(fromDate, toDate);

        // Components of one meal share a MealLogId → collapse into a single entry
        // that lists the foods; standalone foods stay on their own.
        var meals = logs
            .GroupBy(l => l.MealLogId.HasValue ? $"m{l.MealLogId}" : $"s{l.Id}")
            .Select(g =>
            {
                var first = g.OrderBy(x => x.LoggedAt).First();
                return new
                {
                    time = Local(first.LoggedAt),
                    date = first.LogDate.ToString("dd/MM/yyyy"),
                    meal = first.MealType?.ToString(),
                    isMeal = first.MealLogId.HasValue,
                    foods = g.Select(x => x.Food?.Name)
                        .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList(),
                };
            })
            .OrderBy(x => x.time)
            .ToList();

        return J(new
        {
            window = new { from = Local(f), to = Local(t) },
            count = meals.Count,
            solids = meals,
        });
    }
}

public sealed class GetReactionsTool : LumenToolBase
{
    private readonly FoodReactionService _reactions;
    public GetReactionsTool(FoodReactionService reactions, ITimezoneSessionService tz) : base(tz) => _reactions = reactions;

    public override string Name => "get_reactions";
    public override string Description => "List food reactions (time, severity, description) in a time window.";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        var fromDate = DateOnly.FromDateTime(Tz.ConvertUtcToUserLocal(f));
        var toDate = DateOnly.FromDateTime(Tz.ConvertUtcToUserLocal(t));
        var list = await _reactions.GetReactionsInRangeAsync(fromDate, toDate);
        return J(new
        {
            window = new { from = Local(f), to = Local(t) },
            count = list.Count,
            reactions = list.OrderBy(r => r.ObservedAt).Select(r => new
            {
                time = Local(r.ObservedAt),
                severity = r.Severity.InWords(),
                description = r.Description,
                foods = r.SuspectedFoods.Select(x => x.Name),
                suspected = r.SuspectedCause,
            }),
        });
    }
}

public sealed class GetDailySummaryTool : LumenToolBase
{
    private readonly LumenContextService _context;
    public GetDailySummaryTool(LumenContextService context, ITimezoneSessionService tz) : base(tz) => _context = context;

    public override string Name => "get_daily_summary";
    public override string Description =>
        "Totals (feeds, breastfeeds, bottle mL, nappies, sleep, meds) plus the entry list for a day window. Defaults to the last 24 hours.";

    public override string ParametersSchemaJson => """
        {"type":"object","properties":{
          "date":{"type":"string","description":"Local date yyyy-MM-dd. Optional; default last 24 hours."}
        }}
        """;

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var kind = LumenSourceKind.Today;
        string? rangeKey = null;
        if (args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("date", out var d) && d.ValueKind == JsonValueKind.String)
        {
            kind = LumenSourceKind.TimelineDay;
            rangeKey = d.GetString();
        }

        var c = await _context.BuildAsync(kind, rangeKey, ct);
        return J(new
        {
            window = c.Label,
            totals = c.Stats.ToDictionary(s => s.Key, s => s.Value),
            entries = c.PreviewLines,
        });
    }
}

public sealed class GetEventsTool : LumenToolBase
{
    private readonly EventService _events;
    public GetEventsTool(EventService events, ITimezoneSessionService tz) : base(tz) => _events = events;

    public override string Name => "get_events";
    public override string Description =>
        "List logged life events / 'firsts' in a time window: developmental milestones (first crawl, first word), "
        + "injuries/illness, medical events (vaccinations, appointments), and general notes — each with a category "
        + "(Milestone/Health/Medical/Other), title and optional notes. Events are sparse and span the whole of life, "
        + "so for 'when did the baby first…' / 'has the baby ever…' questions pass a wide window (e.g. from birth).";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        var list = await _events.GetEventsInRangeAsync(f, t);
        var events = list.OrderByDescending(e => e.OccurredAt).Select(e => new
        {
            time = Local(e.OccurredAt),
            category = e.Category.ToString(),
            title = e.Title,
            notes = e.Notes,
        });
        return J(new { window = new { from = Local(f), to = Local(t) }, count = list.Count, events });
    }
}

/// <summary>
/// The baby's baseline + current state, fetched on demand (ADR-0009) so it isn't
/// seeded into every turn's prompt. Returns readable text, not a row dump.
/// </summary>
public sealed class GetStatusTool : LumenToolBase
{
    private readonly LumenContextService _context;
    public GetStatusTool(LumenContextService context, ITimezoneSessionService tz) : base(tz) => _context = context;

    public override string Name => "get_status";
    public override string Description =>
        "The baby's baseline + current state RIGHT NOW: age, current weight, feeding mode, active medications and "
        + "logged reactions; plus whether the baby is asleep (since when), time since last feed, naps so far today, and when "
        + "they last woke. Call this for 'is the baby asleep / when did they last feed / how are they / is this normal' and before "
        + "any prediction. (This is not in the context below — fetch it when you need it.)";

    public override string ParametersSchemaJson => """{"type":"object","properties":{}}""";

    public override Task<string> ExecuteAsync(JsonElement args, CancellationToken ct) => _context.BuildStatusAsync();
}
