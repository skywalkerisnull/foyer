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

/// <summary>What Prospera would like settled while Foyer is being set up (Foyer's ADR-0026). It counts what's there, and never says a name or an amount.</summary>
internal sealed class ShellSetup(ProsperaApiClient api) : ISetup
{
    public string Module => ProsperaModule.Id;

    public async Task<IReadOnlyList<SetupStep>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (!ShellAsker.MayBeTold(user) || !user.May(ProsperaPolicies.Change)) return [];
        // Nothing else can be read until then. It goes on to the accounts, by way of the page that asks.
        if ((await api.GetMeAsync(ct)).Person is null) return [new("prospera.me", "Which one is you?", "So your accounts show as yours", "/prospera/accounts", Must: "Say which one is you, and the rest follows")];
        var (accounts, feeds, budgets) = (api.ListAccountsAsync(ct: ct), api.ListBankFeedsAsync(ct), api.ListBudgetsAsync(ct));
        return Steps((await accounts).Count, (await feeds).Count, (await api.ListEnvelopesOfEachAsync(await budgets, ct: ct)).Count);
    }

    /// <summary>The steps, from what's there. Pure.</summary>
    public static IReadOnlyList<SetupStep> Steps(int accounts, int feeds, int envelopes) =>
    [
        new("prospera.accounts", "Your accounts", accounts == 0 ? "Start with the one you use every day" : accounts == 1 ? "1 is here" : $"{accounts} are here", "/prospera/accounts", accounts > 0),
        new("prospera.payments", "How payments get in", feeds == 0 ? "From your bank once a day, or from files you download" : "From your bank once a day", "/prospera/bank-feeds", feeds > 0, IfYouLike: true),
        new("prospera.week", "What a week has to spend", envelopes == 0 ? "Money set aside for food, bills and the rest, in envelopes" : envelopes == 1 ? "1 envelope" : $"{envelopes} envelopes", "/prospera/week", envelopes > 0),
    ];
}

/// <summary>
/// The money when the household moves (Foyer's ADR-0027): nothing ends by itself. The old home's value, loan, rates and rent are for whoever knows to close, so they're pointed to and never guessed.
/// </summary>
internal sealed class ShellMove(ProsperaApiClient api) : IMovesHome
{
    public string Module => ProsperaModule.Id;

    public Task<MovingLook> LookAsync(HomeMove move, CancellationToken ct) =>
        Task.FromResult(new MovingLook([], ["Every account, loan, bill and budget. You close the old home’s own when they’re finished"]));

    public Task SwitchAsync(HomeMove move, CancellationToken ct) => Task.CompletedTask;
    public Task TakeBackAsync(HomeMove move, CancellationToken ct) => Task.CompletedTask;
    public Task<bool> HasMovedAsync(HomeMove move, CancellationToken ct) => Task.FromResult(move.SwitchedAt is not null);

    public Task<IReadOnlyList<MovingNeed>> NeedsAsync(HomeMove move, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MovingNeed>>([new($"{move.From}’s loan, value, rates or rent", "Close what’s finished. Nothing was changed for you", "/prospera/accounts")]);

    /// <summary>The names of the bills that go on, once each: whoever sends one may need the new address. Never an amount, nor money in or moved between their own accounts.</summary>
    public async Task<IReadOnlyList<WhoToTell>> TellAsync(HomeMove move, ClaimsPrincipal user, CancellationToken ct) =>
        !ShellAsker.MayBeTold(user) || (await api.GetMeAsync(ct)).Person is null ? []
            : [.. (await api.ListRecurringItemsAsync(ct: ct)).Where(i => i.Kind == RecurringKind.Bill).DistinctBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Select(i => new WhoToTell(i.Id, i.Name))];
}
