using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>
/// "Remove Roast chicken?": a meal (or a dish of one) that leftovers still to be eaten come from, asked about before they all go. Shown when
/// Remove is refused for them. Built by <see cref="Build"/> (pure) from what the API says would go.
/// </summary>
public sealed record RemoveModel(string WeekStart, MealEntry Entry, IReadOnlyList<MealEntry> Dishes, IReadOnlyList<MealEntry> Leftovers, IReadOnlyList<MealEntry> ServedWithThem)
{
    /// <summary>Said when more was planned from it since the person was asked.</summary>
    public bool Changed { get; init; }

    public string Title => $"Remove {MealText.Title(Entry)}?";

    public string Subtitle => When(Entry);

    /// <summary>"Wednesday's dinner is its leftovers." Those made from a leftovers night's own dishes are only in the list.</summary>
    public string Why => LeftoversRules.WhoseLeftovers([.. Leftovers.Where(l => Dishes.Prepend(Entry).Any(own => own.Id == l.LeftoversOfEntryId))
        .Select(l => (Weeks.TryParse(l.Date, out var d) ? d : default, l.Slot, l.WithEntryId.Length > 0))]);

    /// <summary>The meal, then its leftovers by day.</summary>
    public IEnumerable<MealEntry> Going => Leftovers.Prepend(Entry);

    public string Action => Leftovers.Count switch { 0 => "Remove it", 1 => "Remove both", var n => $"Remove all {n + 1}" };

    public string Keep => Leftovers.Count == 0 ? "Keep it" : "Keep them";

    /// <summary>"Monday's leftovers were eaten, so they stay."; null when none were.</summary>
    public string? Stay
    {
        get
        {
            var days = Dishes.Prepend(Entry).SelectMany(e => e.Leftovers).Where(l => Leftovers.Concat(ServedWithThem).All(g => g.Id != l.EntryId) && Dishes.All(d => d.Id != l.EntryId))
                .Select(l => Weeks.TryParse(l.Date, out var d) ? d : (DateOnly?)null).OfType<DateOnly>().Distinct().Order().Select(d => MealText.DayName(d) + "'s").ToList();
            return days.Count == 0 ? null : $"{HomeText.JoinAnd(days)} leftovers were eaten, so they stay on the plan.";
        }
    }

    /// <summary>"Wednesday 23 dinner", or "Part of Wednesday 23 dinner" for a dish.</summary>
    public static string When(MealEntry meal)
    {
        var when = $"{(Weeks.TryParse(meal.Date, out var d) ? MealText.DayAndDate(d) : meal.Date)} {PlanView.SlotName(meal.Slot).ToLowerInvariant()}";
        return meal.WithEntryId.Length > 0 ? $"Part of {when}" : when;
    }

    /// <summary>"Wednesday 23 dinner, with Green beans".</summary>
    public string Line(MealEntry meal)
    {
        var with = Dishes.Concat(ServedWithThem).Where(d => d.WithEntryId == meal.Id).Select(d => MealText.Title(d)).ToList();
        return When(meal) + (with.Count == 0 ? "" : $", with {HomeText.JoinAnd(with)}");
    }

    public string PostUrl => $"/mise/plan/entries/{Uri.EscapeDataString(Entry.Id)}/delete";

    public string PageUrl => PageOf(Entry.Id, WeekStart);

    public string PlanUrl => $"/mise/plan/{WeekStart}";

    public static string PageOf(string id, string weekStart) => $"/mise/plan/entries/{Uri.EscapeDataString(id)}/remove?week={weekStart}";

    /// <summary>Null when the meal isn't among <paramref name="entries"/>: it has gone.</summary>
    public static RemoveModel? Build(string weekStart, string id, IReadOnlyList<MealEntry> entries)
    {
        if (entries.FirstOrDefault(e => e.Id == id) is not { } entry) return null;
        var dishes = entries.Where(e => e.WithEntryId == id).ToList();
        var others = entries.Where(e => e.Id != id && e.WithEntryId != id).ToList();
        // A dish of one that goes is said with it; a dish by itself is part of a meal that stays.
        var served = others.Where(e => others.Any(o => o.Id == e.WithEntryId)).ToList();
        return new RemoveModel(weekStart, entry, dishes, [.. others.Except(served).OrderBy(e => e.Date, StringComparer.Ordinal).ThenBy(e => e.Slot)], served);
    }

    public static async Task<RemoveModel?> LoadAsync(MiseApiClient api, string id, DateOnly weekStart, CancellationToken ct) =>
        Build(Weeks.ToText(weekStart), id, await api.ListMealEntriesAsync(id, ct, withLeftovers: true));

    /// <summary>Whether the person was told of everything that would go.</summary>
    public bool Said(IReadOnlyCollection<string> also) => Leftovers.All(l => also.Contains(l.Id));
}
