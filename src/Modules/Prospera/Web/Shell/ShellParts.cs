using System.Security.Claims;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;
using Occurrence = Prospera.Contracts.V1.Occurrence;
using OccurrenceState = Prospera.Contracts.V1.OccurrenceState;
using RecurringKind = Prospera.Contracts.V1.RecurringKind;

namespace Prospera.Server.Web.Shell;

/// <summary>
/// Whom Prospera answers when Foyer asks every part. Never a child, whatever Settings says, and never an assistant: what is found has single transactions and
/// shares in it, which people were told aren't sent. So no class here has an <see cref="RpcAttribute"/>.
/// </summary>
internal static class ShellAsker
{
    public static bool MayBeTold(ClaimsPrincipal? user) => user is not null && user.IsAdult() && !user.IsAssistant();
}

/// <summary>What needs a look, in Foyer's list.</summary>
internal sealed class ShellAttention(Attention attention) : IAttention
{
    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<Foyer.AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
        ShellAsker.MayBeTold(user) ? [.. (await attention.ListAsync(ct)).Select(i => new Foyer.AttentionItem(i.Title, i.More ?? "", i.Href, i.Action, i.Occasion))] : [];
}

/// <summary>The household's own records, from Foyer's search.</summary>
internal sealed class ShellSearch(ProsperaApiClient api) : ISearch
{
    private const int FewOfEach = 4;

    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        ShellAsker.MayBeTold(user)
            ? [.. (await SearchView.ForAsync(api, words, user.May(ProsperaPolicies.Change), ct)).Sections.SelectMany(s => s.Rows.Take(FewOfEach).Select(r => new SearchHit(r.Title, r.What.Length > 0 ? r.What : s.Title, r.Href)))]
            : [];
}

/// <summary>
/// Bills, pays and transfers that come again, on the day each is due, for Foyer's calendar. By name and never with an amount: a calendar is often open where others see it.
/// </summary>
internal sealed class ShellDates(ProsperaApiClient api, HouseholdClock home, PersonClock theirs) : IDates
{
    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!ShellAsker.MayBeTold(user)) return [];
        // As much as Foyer ever asks for, and no further ahead than anything can be planned.
        last = Earliest(last, first.AddDays(IDates.MostDays - 1), home.Today().AddYears(Fields.PlanYears));
        if (last < first || (await api.GetMeAsync(ct)).Person is null) return [];
        await theirs.FindAsync(ct);
        return [.. (await api.ListOccurrencesAsync(new Contracts.V1.ListOccurrencesRequest { From = first.ToProto(), To = last.ToProto(), OnMyCalendar = true }, ct)).Select(o => o.For(theirs))
            .Select(o => new DatedItem(o.Due.ToDay(), null, o.Name, Detail(o), RecurringForms.OccurrencePage(o.ItemId, o.Due.ToDay()), Kinds: Kinds(o)))];
    }

    public async Task<IReadOnlyDictionary<string, string>> ChosenAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var words = new Dictionary<string, string>();
        if (!ShellAsker.MayBeTold(user) || (await api.GetMeAsync(ct)).Person is null) return words;
        if ((await api.ListCalendarCategoriesAsync(ct)).Count(c => c.Hidden) is > 0 and var hidden) words[ProsperaSettings.CalendarBills.Id] = hidden == 1 ? "1 category hidden" : $"{hidden} categories hidden";
        return words;
    }

    /// <summary>What someone may have turned off of their calendar. A late one is still to be paid, so it's a bill like any other.</summary>
    internal static IReadOnlyList<string> Kinds(Occurrence due) => due.Kind switch
    {
        RecurringKind.Income => [ProsperaSettings.CalendarIncome.Id],
        RecurringKind.Transfer => [ProsperaSettings.CalendarTransfers.Id],
        _ when due.State == OccurrenceState.Paid => [ProsperaSettings.CalendarBills.Id, ProsperaSettings.CalendarPaid.Id],
        _ => [ProsperaSettings.CalendarBills.Id],
    };

    private static DateOnly Earliest(params DateOnly[] days) => days.Min();

    /// <summary>"Bill · Paid". Its day says the rest of one that is still to come.</summary>
    private string Detail(Occurrence due)
    {
        var kind = due.Kind switch { RecurringKind.Income => "Money in", RecurringKind.Transfer => "Transfer", _ => "Bill" };
        var became = due.State switch
        {
            OccurrenceState.Paid => due.Kind == RecurringKind.Income ? "Arrived" : "Paid",
            OccurrenceState.Skipped => "Skipped",
            OccurrenceState.Missed => "Missed",
            OccurrenceState.Late => $"Late, {DueText.DaysLate(due.Due, due.TimeZone, theirs)}",
            _ => DueText.Entered(due.EnteredOn, theirs) ?? (DueText.IsToday(due.Due, due.TimeZone, theirs) ? "Due today" : null),
        };
        return became is null ? kind : $"{kind} · {became}";
    }
}

/// <summary>Which day budget weeks start on, for Foyer's settings page: it's kept with the budgets, and changed on a page of Prospera's own.</summary>
internal sealed class ShellSettings(ProsperaApiClient api) : IKeepsSettings
{
    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<KeptByPart>> GetAsync(ClaimsPrincipal user, CancellationToken ct) => ShellAsker.MayBeTold(user) && await api.GetWeekStartAsync(ct) is var now
        ? [new(ProsperaSettings.WeekStarts.Id, now.Starts.ToDay().ToString(), BudgetForms.WeekStartsPage, now.ChangeTime?.ToDateTimeOffset())] : [];
}
