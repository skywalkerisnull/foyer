using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;
using Mise.Server.Web.Components.Ui;

namespace Mise.Server.Web;

/// <summary>
/// The weeks a move panel looks at, loaded once each. A panel finds its entry in the week it was opened from
/// (<c>?week=</c>), or the week before (a week's first morning asks about yesterday, which is last week).
/// </summary>
internal sealed class WeekCache(MiseApiClient api, DateOnly today, CancellationToken ct)
{
    private readonly Dictionary<DateOnly, Week> weeks = [];

    public async Task<Week> GetAsync(DateOnly date)
    {
        if (weeks.FirstOrDefault(w => date >= w.Key && date <= w.Key.AddDays(6)).Value is { } known) return known;
        var week = await api.GetWeekAsync(Weeks.ToText(date), ct);
        return weeks[Weeks.TryParse(week.WeekStart, out var start) ? start : date] = week;
    }

    /// <summary>The entry, searched in <paramref name="weekStart"/>'s week and then the week before.</summary>
    public async Task<MealEntry?> FindAsync(string id, DateOnly weekStart)
    {
        foreach (var start in new[] { weekStart, weekStart.AddDays(-7) })
        {
            var found = (await GetAsync(start)).Entries.FirstOrDefault(e => e.Id == id);
            if (found is not null) return found;
        }

        return null;
    }

    /// <summary>The first day of the week asked for, or of today's.</summary>
    public async Task<DateOnly> StartAsync(string? weekText)
    {
        var asked = Weeks.TryParse(weekText, out var w) ? w : today;
        return Weeks.TryParse((await GetAsync(asked)).WeekStart, out var start) ? start : asked;
    }

    /// <summary>The days of every week loaded so far.</summary>
    public IReadOnlyList<DayPlan> Days() =>
        weeks.Values.SelectMany(w => PlanView.Build(w, null, today, true, [], null).Days).OrderBy(d => d.Date).ToList();
}

/// <summary>
/// The "didn't happen" panel: move the meal to another night (or swap), turn it into leftovers, or skip it. Built by
/// <see cref="Build"/> (pure) from the days around the meal; <see cref="LoadAsync"/> fetches them.
/// </summary>
public sealed record DidntHappenModel(
    string WeekStart,
    MealEntry Entry,
    string What,
    DateOnly? To,
    IReadOnlyList<NightOption> Nights,
    MealEntry? SwapWith,
    DateOnly? SwapTo,
    string? SwapNote,
    bool ClosesVote,
    IReadOnlyList<MealEntry> Leftovers,
    IReadOnlyList<(AlertTone Tone, string Text)> Consequences,
    bool Refused,
    DateOnly Today)
{
    public const string Move = "move";
    public const string TurnIntoLeftovers = "leftovers";
    public const string Skip = "skip";
    public const string Reason = "Didn't happen";

    public DateOnly Date => Weeks.TryParse(Entry.Date, out var d) ? d : Today;

    public string Title => MoveText.Title(Entry);

    /// <summary>"Rolled rib eye roast · Sunday 20 dinner".</summary>
    public string Subtitle => $"{MealText.Title(Entry)} · {MealText.DayAndDate(Date)} {PlanView.SlotName(Entry.Slot).ToLowerInvariant()}";

    /// <summary>Only a recipe meal can be cooked and not eaten.</summary>
    /// <summary>Leftovers mark the meal cooked too, so they need both.</summary>
    public bool CanMarkCooked { get; init; } = true;

    public bool CanTurnIntoLeftovers => CanMarkCooked && Entry.Kind is MealKind.Recipe or MealKind.Unspecified;

    public string PageUrl => $"/mise/plan/entries/{Uri.EscapeDataString(Entry.Id)}/didnt-happen";

    public const string FragmentUrl = "/mise/plan/entries/_didnt-happen";

    /// <summary>For a skip: what the API says would come off the plan with it, which it leaves none of.</summary>
    public RemoveModel? Removal { get; init; }

    public IReadOnlyList<MealEntry> Uneaten => What == Skip ? Removal?.Leftovers ?? [] : [];

    public string PlanUrl => $"/mise/plan/{WeekStart}";

    public string PostUrl => $"/mise/plan/entries/{Uri.EscapeDataString(Entry.Id)}/{(What == Move ? "move" : What == Skip ? "skip" : "leftovers")}";

    /// <summary>The days leftovers may still be planned in: as long as the fridge keeps them.</summary>
    public int Keeps { get; init; } = LeftoversRules.FridgeDays;

    public NightOption? Selected => Nights.FirstOrDefault(n => n.Date == To);

    /// <summary>Whether the main button can be pressed: a skip needs nothing, a move or leftovers a night.</summary>
    public bool Ready => What == Skip || To is not null && !Refused;

    /// <summary>"Move roast to Thursday 24", "Swap roast and bolognese", "Plan leftovers for Monday 21" or "Skip Rolled rib eye roast".</summary>
    public string Action => What switch
    {
        Skip => Uneaten.Count == 0 ? $"Skip {MealText.Title(Entry)}" : "Skip it and remove its leftovers",
        TurnIntoLeftovers => To is { } d ? $"Plan leftovers for {MealText.DayAndDate(d)}" : "Plan leftovers",
        _ => To is { } to ? MoveText.MoveButton(Entry, to, SwapWith) : "Move it",
    };

    public static DidntHappenModel Build(string weekStart, MealEntry entry, IReadOnlyList<DayPlan> days, string? what, DateOnly? to, DateOnly today, bool weekShopped, PlanWays? ways = null)
    {
        ways ??= PlanWays.Usual;
        var from = Weeks.TryParse(entry.Date, out var d) ? d : today;
        var canLeftovers = entry.Kind is MealKind.Recipe or MealKind.Unspecified;
        var chosen = what switch
        {
            TurnIntoLeftovers when canLeftovers => TurnIntoLeftovers,
            Skip => Skip,
            _ => Move,
        };

        var nights = MoveText.Nights(days, from, today, entry.Slot, entry.Id);
        var keeps = ways.Keeps;
        if (chosen == TurnIntoLeftovers)
        {
            nights = nights.Where(n => n.Date.DayNumber - from.DayNumber <= keeps).ToList();
        }
        else if (chosen == Skip)
        {
            nights = [];
        }

        var selected = nights.FirstOrDefault(n => n.Date == to);
        var leftovers = days.SelectMany(x => x.Entries)
            .Where(e => e.LeftoversOfEntryId == entry.Id && e.Kind == MealKind.Leftovers && e.Status == MealEntryStatus.Planned)
            .ToList();

        MealEntry? swapWith = null;
        DateOnly? swapTo = null;
        string? swapNote = null;
        var closesVote = false;
        string? refusal = null;
        IReadOnlyList<(AlertTone, string)> consequences = [];
        if (chosen == Move && selected is not null)
        {
            var day = days.FirstOrDefault(x => x.Date == selected.Date);
            if (selected.State == MoveText.Swap)
            {
                swapWith = day?.Planned(entry.Slot).FirstOrDefault(e => e.Id != entry.Id && e.LeftoversOfEntryId != entry.Id);
            }

            // Ask the planner the server moves with, so the panel names the night a swapped meal really goes to
            // and every vote the move closes, there as well as on the chosen night.
            var (plan, keys, refused) = PlanMove(entry, selected.Date, swapWith is not null, days, today, ways);
            refusal = refused;
            var closedOn = plan is null
                ? (day is not null && day.Options(entry.Slot).Count > 0 ? [selected.Date] : new HashSet<DateOnly>())
                : days.Where(x => x.Entries.Any(e => plan.ClosedCandidates.Contains(keys(e.Id)))).Select(x => x.Date).ToHashSet();
            closesVote = closedOn.Contains(selected.Date);

            if (swapWith is not null && plan is not null)
            {
                swapTo = plan.Moves.FirstOrDefault(m => m.Id == keys(swapWith.Id))?.Date;
                if (swapTo is { } night && from < today)
                {
                    swapNote = $"{MealText.DayName(from)} has passed, so the {MoveText.Short(swapWith)} goes to the next night with no dinner planned."
                        + (night != selected.Date && closedOn.Contains(night) ? $" {MealText.DayName(night)}'s vote closes." : "");
                }
            }

            var lines = MoveText.Consequences(entry, selected.Date, leftovers, weekShopped, closesVote, ways.WeekStarts).ToList();
            if (refusal is not null) lines.Add((AlertTone.Warn, refusal));
            consequences = lines;
        }

        return new DidntHappenModel(weekStart, entry, chosen, selected?.Date, nights, swapWith, swapTo, swapNote, closesVote, leftovers, consequences,
            refusal is not null, today) { Keeps = keeps };
    }

    /// <summary>
    /// What <see cref="MovePlanner"/> makes of the move over <paramref name="days"/>, with the key it gave each entry id
    /// (ids that aren't GUIDs get one); or the reason it refuses.
    /// </summary>
    private static (MovePlan? Plan, Func<string, Guid> Key, string? Refusal) PlanMove(MealEntry entry, DateOnly to, bool swap,
        IReadOnlyList<DayPlan> days, DateOnly today, PlanWays ways)
    {
        var made = new Dictionary<string, Guid>(StringComparer.Ordinal);
        Guid Key(string id)
        {
            if (Guid.TryParse(id, out var g)) return g;
            if (!made.TryGetValue(id, out g)) made[id] = g = Guid.NewGuid();
            return g;
        }

        var items = days.SelectMany(d => d.Entries)
            .Where(e => e.Status is MealEntryStatus.Planned or MealEntryStatus.Candidate && e.WithEntryId.Length == 0)
            .DistinctBy(e => e.Id)
            .Where(e => Weeks.TryParse(e.Date, out _))
            .Select(e => new PlanItem(Key(e.Id), Weeks.TryParse(e.Date, out var d) ? d : default, e.Slot, e.Kind, e.Status,
                string.IsNullOrEmpty(e.LeftoversOfEntryId) ? null : Key(e.LeftoversOfEntryId)))
            .ToList();
        var titles = days.SelectMany(d => d.Entries).DistinctBy(e => e.Id).ToDictionary(e => Key(e.Id), e => MealText.Title(e));
        try
        {
            return (MovePlanner.Plan(Key(entry.Id), to, entry.Slot, swap, items, today, ways.LeftoversLatest, ways.FreeNightReach, titles), Key, null);
        }
        catch (MoveRefusedException refused)
        {
            return (null, Key, refused.Message);
        }
    }

    /// <summary>Null when the entry is not a planned meal in the week of <paramref name="weekText"/> or the one before.</summary>
    public static async Task<DidntHappenModel?> LoadAsync(MiseApiClient api, string id, string? weekText, string? what, string? toText, DateOnly today,
        bool canMarkCooked, PlanWays ways, CancellationToken ct)
    {
        if (!canMarkCooked && what == TurnIntoLeftovers) what = null;
        var cache = new WeekCache(api, today, ct);
        var weekStart = await cache.StartAsync(weekText);
        var entry = await cache.FindAsync(id, weekStart);
        if (entry is not { Status: MealEntryStatus.Planned } || !Weeks.TryParse(entry.Date, out var from)) return null;

        // Every day the nights or the meal's leftovers can fall on.
        var first = from.AddDays(1) > today ? from.AddDays(1) : today;
        await cache.GetAsync(from);
        await cache.GetAsync(from.AddDays(ways.Keeps));
        await cache.GetAsync(first);
        await cache.GetAsync(first.AddDays(6));
        // A swap from a night that has passed sends the other meal to the first free night there is.
        for (var night = today; night < today.AddDays(ways.FreeNightReach); night = night.AddDays(7)) await cache.GetAsync(night);
        await cache.GetAsync(today.AddDays(ways.FreeNightReach - 1));
        var shopped = Weeks.TryParse(entry.ShoppingWeek, out var shoppingWeek) && (await cache.GetAsync(shoppingWeek)).ShoppedTime is not null;

        return Build(Weeks.ToText(weekStart), entry, cache.Days(), what, Weeks.TryParse(toText, out var to) ? to : null, today, shopped, ways) with
        {
            CanMarkCooked = canMarkCooked,
            Removal = what == Skip ? await RemoveModel.LoadAsync(api, id, weekStart, ct) : null,
        };
    }
}

/// <summary>
/// "Move to…": any day of a week (browsed with <see cref="On"/>), any slot, and whether to swap with what's there.
/// The no-JS form of dragging a meal on the board.
/// </summary>
public sealed record MoveToModel(string WeekStart, MealEntry Entry, DateOnly On, DateOnly? Date, MealSlot Slot, IReadOnlyList<NightOption> Nights, DateOnly Today)
{
    public string Title => $"Move {MealText.Title(Entry)}";

    public string Subtitle => Weeks.TryParse(Entry.Date, out var d)
        ? $"{MealText.DayAndDate(d)} {PlanView.SlotName(Entry.Slot).ToLowerInvariant()}"
        : Entry.Date;

    public string PostUrl => $"/mise/plan/entries/{Uri.EscapeDataString(Entry.Id)}/move";

    public string PlanUrl => $"/mise/plan/{WeekStart}";

    /// <summary>The week of days shown: "19 – 25 December".</summary>
    public string WeekRange => PlanView.WeekRange(On);

    public string PageUrl(int weeks) =>
        $"/mise/plan/entries/{Uri.EscapeDataString(Entry.Id)}/move-to?week={WeekStart}&on={Weeks.ToText(On.AddDays(7 * weeks))}&slot={(int)Slot}";

    public string FragmentUrl(int weeks) =>
        $"/mise/plan/entries/_move-to?id={Uri.EscapeDataString(Entry.Id)}&week={WeekStart}&on={Weeks.ToText(On.AddDays(7 * weeks))}&slot={(int)Slot}";

    public static MoveToModel Build(string weekStart, MealEntry entry, IReadOnlyList<DayPlan> days, DateOnly? on, DateOnly? date, MealSlot? slot, DateOnly today)
    {
        var from = Weeks.TryParse(entry.Date, out var d) ? d : today;
        var shown = Weeks.StartOf(on ?? date ?? from, Weeks.TryParse(weekStart, out var first) ? first.DayOfWeek : DayOfWeek.Saturday);
        var chosenSlot = slot is { } asked && MealSlots.IsSlot(asked) ? asked : entry.Slot;
        var selected = date is { } x && x >= shown && x <= shown.AddDays(6) ? x : (DateOnly?)null;
        return new MoveToModel(weekStart, entry, shown, selected, chosenSlot, MoveText.Week(days, shown, today, chosenSlot, entry.Id), today);
    }

    /// <summary>Null when the entry is not a planned meal or an option in the week of <paramref name="weekText"/> or the one before.</summary>
    public static async Task<MoveToModel?> LoadAsync(MiseApiClient api, string id, string? weekText, string? onText, string? dateText, int? slot,
        DateOnly today, CancellationToken ct)
    {
        var cache = new WeekCache(api, today, ct);
        var weekStart = await cache.StartAsync(weekText);
        var entry = await cache.FindAsync(id, weekStart);
        if (entry is not { Status: MealEntryStatus.Planned or MealEntryStatus.Candidate } || !Weeks.TryParse(entry.Date, out var from)) return null;

        DateOnly? on = Weeks.TryParse(onText, out var o) ? o : null;
        DateOnly? date = Weeks.TryParse(dateText, out var t) ? t : null;
        await cache.GetAsync(on ?? date ?? from);
        return Build(Weeks.ToText(weekStart), entry, cache.Days(), on, date, MealSlots.Parse(slot), today);
    }
}

/// <summary>Where a move panel goes when its meal is no longer there to move.</summary>
public static class PlanPanels
{
    public const string GoneMessage = "That meal is no longer planned: someone else may have changed it.";

    public static string Gone(string? weekText, DateOnly today) =>
        $"/mise/plan/{Weeks.ToText(Weeks.TryParse(weekText, out var w) ? w : today)}?error={Uri.EscapeDataString(GoneMessage)}";
}
