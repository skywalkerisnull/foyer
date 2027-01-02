using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Which area something belongs to, so that its pages can point to their own.</summary>
public enum AttentionAbout { Budget, Accounts, Plan, Activity, Everything }

/// <summary>One thing that needs a look: an icon, a sentence, perhaps a figure, and one place to do something about it.</summary>
/// <param name="About">Whose it is.</param>
/// <param name="Urgent">Money is short or over. The rest can wait.</param>
/// <param name="Icon">From IconSprite.</param>
/// <param name="Title">What is so, as one sentence without its full stop.</param>
/// <param name="More">What makes it worth knowing.</param>
/// <param name="Href">Where to do something about it. It may be a panel.</param>
/// <param name="Action">What that is, in a word or two.</param>
/// <param name="Occasion">Which of them it is, for Foyer to know a new one from one somebody cleared (<see cref="Foyer.AttentionItem"/>), where the title and <paramref name="More"/> could be the same for both.</param>
public sealed record AttentionItem(AttentionAbout About, bool Urgent, string Icon, string Title, string? More, string Href, string Action, string? Occasion = null);

/// <summary>What was found that is the same for everyone. Whether something due reads as late depends on where whoever looks is, so what is due is kept as the API gave it.</summary>
/// <param name="Before">What goes before what wasn't seen.</param>
/// <param name="Dues">What came due lately, or does in the next days.</param>
/// <param name="After">What goes after it.</param>
/// <param name="IsKept">Whether something that was cleared can be put back. Everyone is told but whoever did it, so who did is asked for each.</param>
internal sealed record AttentionFound(IReadOnlyList<AttentionItem> Before, IReadOnlyList<Occurrence> Dues, IReadOnlyList<AttentionItem> After, bool IsKept);

/// <summary>What <see cref="Attention"/> found last, for everyone: both people see the same household.</summary>
internal sealed class AttentionMemory
{
    private const string What = "prospera.attention";

    /// <summary>One at a time: after a change every open page asks at once.</summary>
    public SemaphoreSlim Turn { get; } = new(1);

    public (HouseholdMoment Moment, AttentionFound Found)? Last { get; private set; }

    /// <summary>This home's.</summary>
    public static AttentionMemory Of(HomeMemory memory) => memory.Of(What, () => new AttentionMemory());

    public void Keep(HomeMemory memory, HouseholdMoment moment, AttentionFound found)
    {
        Last = (moment, found);
        memory.Weighs(What, this, 1_000L * (found.Before.Count + found.Dues.Count + found.After.Count));
    }
}

/// <summary>
/// "Needs a look": the one list of what waits for a person, from what the pages say already. It is worked out when somebody asks and kept
/// until any record, the date or a setting changes. It never waits for a forecast: what that warns of is <c>AttentionForecast</c>, and isn't counted.
/// </summary>
internal sealed class Attention(ProsperaApiClient api, HomeMemory homes, HouseholdMoments moments, PersonClock theirs, HouseholdClock household, IHttpContextAccessor accessor, HomeChoices home)
{
    /// <summary>How many days ahead of the household's a person's date, or a bill's, can be: a day in one zone begins up to 26 hours before it does in another.</summary>
    private const int DaysAhead = 2;

    /// <summary>Everything, what is urgent first. For someone who may not change records, only what is short or over: they can do nothing about the rest. For a child or an assistant, nothing.</summary>
    public async Task<IReadOnlyList<AttentionItem>> ListAsync(CancellationToken ct = default)
    {
        // Before anything remembered: it may be from somebody else's visit.
        var user = accessor.HttpContext?.User;
        if (!Shell.ShellAsker.MayBeTold(user)) return [];
        var found = await EverythingAsync(ct);
        await theirs.FindAsync(ct);
        IReadOnlyList<AttentionItem> all = [.. found.Before.Concat(NotSeen(found.Dues)).Concat(found.After).OrderByDescending(i => i.Urgent)];
        if (!user!.May(ProsperaPolicies.Change)) all = [.. all.Where(i => i.Urgent)];
        return found.IsKept ? [.. await ClearedAsync(ct), .. all] : all;
    }

    private async Task<AttentionFound> EverythingAsync(CancellationToken ct)
    {
        var (now, memory) = (await moments.NowAsync(ct), AttentionMemory.Of(homes));
        if (memory.Last is { } last && last.Moment == now) return last.Found;
        await memory.Turn.WaitAsync(ct);
        try
        {
            if (memory.Last is { } meanwhile && meanwhile.Moment == now) return meanwhile.Found;
            var found = await FindAsync(now.Today, ct);
            // Kept with the version from before it was read: a change since then has it worked out again.
            memory.Keep(homes, now, found);
            return found;
        }
        finally
        {
            memory.Turn.Release();
        }
    }

    private async Task<AttentionFound> FindAsync(DateOnly today, CancellationToken ct)
    {
        var names = await HouseholdNames.LoadAsync(api, ct);
        var periods = Task.WhenAll(names.Budgets.Select(b => api.GetBudgetPeriodAsync(new() { BudgetId = b.Id, View = BudgetView.Week }, ct)));
        // /recurring has the older ones.
        var occurrences = api.ListOccurrencesAsync(new() { From = today.AddDays(-home.Get(ProsperaSettings.MissedFor)).ToProto(), To = today.AddDays(DaysAhead).ToProto() }, ct);
        var shortfalls = api.ListAccountShortfallsAsync(ct);
        var unlinked = api.ListTransferSuggestionsAsync(ct);
        var straight = api.ListStraightThroughAsync(ct);
        var missing = api.ListMissingSidesAsync(ct);
        var uncategorised = api.ListTransactionsAsync(new() { Uncategorised = true, PageSize = 1 }, ct);
        var payments = api.ListCardPaymentsAsync(countOnly: true, ct);
        var imports = api.ListImportsAsync(ct: ct);
        var reports = api.ListShareReportsAsync(ct);
        var feeds = api.ListBankFeedsAsync(ct);
        var worth = api.GetNetWorthAsync(ct);
        var statements = api.ListReconcileAccountsAsync(ct);
        var noted = api.ListNotedTermsAsync(ct);
        var paid = api.ListPaidRatesAsync(ct);
        var recurring = api.ListRecurringSuggestionsAsync(ct);
        var cleared = api.GetStartAgainAsync(ct);
        await Task.WhenAll(noted, paid, cleared, recurring, periods, occurrences, shortfalls, unlinked, straight, missing, uncategorised, payments, imports, reports, feeds, worth, statements);

        var found = new List<AttentionItem>();
        foreach (var each in await shortfalls)
        {
            found.Add(new(AttentionAbout.Budget, true, "alert", CoverText.Short(each, names.AccountName(each.AccountId)).TrimEnd('.'), CoverText.TopUp(each, home.Get(ProsperaSettings.SafeWindow)), "/prospera/recurring#due", "See what is due"));
        }

        foreach (var period in await periods)
        {
            foreach (var line in period.Envelopes.Where(e => e.OverCents > 0))
            {
                found.Add(new(AttentionAbout.Budget, true, "alert", $"{line.Name} is over by {MoneyText.Format(line.OverCents)}", $"In {BudgetWords(names, period.BudgetId)}, this week.", $"/prospera/week/envelopes/{line.EnvelopeId}", "Open it", DayText.ForInput(period.From.ToDay())));
            }

            foreach (var line in period.Envelopes.Where(e => e.OverCents == 0 && e.Shortfall is not null))
            {
                found.Add(new(AttentionAbout.Budget, true, "alert", $"{line.Name} will be short by {MoneyText.Format(line.Shortfall.Cents)}",
                    $"For {line.Shortfall.Bill.Name} on {BudgetText.Day(line.Shortfall.Bill.Due.ToDay())}.", $"/prospera/week/envelopes/{line.EnvelopeId}", "Open it"));
            }
        }

        var before = found;
        found = [];
        if ((await payments).WaitingCount is > 0 and var waiting)
        {
            found.Add(new(AttentionAbout.Budget, false, "people", waiting == 1 ? "1 card payment waits for you to say what it paid for" : $"{waiting} card payments wait for you to say what they paid for", null, "/prospera/settle", "Settle", (await payments).NewestWaitingId));
        }

        if ((await recurring).Count is > 0 and var likely)
        {
            found.Add(new(AttentionAbout.Budget, false, "repeat", likely == 1 ? "1 likely bill or pay found in your transactions" : $"{likely} likely bills and pays found in your transactions", null, "/prospera/recurring/found", "Look", Which((await recurring).Select(l => $"{l.AccountId} {l.Key}"))));
        }

        if ((await unlinked).Count is > 0 and var pairs)
        {
            found.Add(new(AttentionAbout.Activity, false, "transfer", TransferText.Unlinked(pairs), "Until they are, a budget may count them as spending.", "/prospera/transfers", "Check", Which((await unlinked).Select(p => $"{p.Outgoing.Id} {p.Incoming.Id}"))));
        }

        // One line for them all. What someone undid is on the page, and nobody is told of it again.
        if ((await straight).Where(p => p.Doubt != StraightThroughDoubt.Undone).ToList() is { Count: > 0 } went)
        {
            found.Add(new(AttentionAbout.Activity, false, "transfer", TransferText.WentStraightOut(went.Count), "Until you zero them out, they count as income and spending.", "/prospera/transfers#straight", "Check", Which(went.Select(p => $"{p.Outgoing.Id} {p.Incoming.Id}"))));
        }

        if ((await missing).Count is > 0 and var sides) found.Add(new(AttentionAbout.Activity, false, "transfer", TransferText.Missing(sides), null, "/prospera/transfers#missing", "Check", Which((await missing).Select(m => m.TransactionId))));

        if ((await uncategorised).UncategorisedCount is > 0 and var without)
        {
            found.Add(new(AttentionAbout.Activity, false, "tag", FormattableString.Invariant($"{without:N0} {(without == 1 ? "transaction has" : "transactions have")} no category"), null, "/prospera/transactions?uncategorised=true", "Choose", (await uncategorised).Transactions.FirstOrDefault()?.Id));
        }

        found.AddRange((await imports).Where(i => i.State == ImportState.Draft && i.Format != ImportFileFormat.Feed)
            .Select(i => new AttentionItem(AttentionAbout.Activity, false, "import", $"{i.FileName} isn't imported yet", "It waits for you to check it.", $"/prospera/import/{i.Id}", "Check")));

        found.AddRange((await reports).Where(r => r.State == ImportState.Draft)
            .Select(r => new AttentionItem(AttentionAbout.Activity, false, "import", $"{r.FileName} isn't imported yet", "It waits for you to check it.", ShareReportForms.Address(r.Id), "Check")));

        found.AddRange((await feeds).SelectMany(f => OfFeed(f, names, today)));

        found.AddRange((await statements).Where(s => s.DisagreesOn is not null)
            .Select(s => new AttentionItem(AttentionAbout.Accounts, false, "equal", $"{names.AccountName(s.AccountId)} no longer agrees with its statement of {DayText.Short(s.DisagreesOn)}",
                $"It is out by {MoneyText.Format(Math.Abs(s.DisagreesCents))}.", $"/prospera/accounts/{s.AccountId}/reconcile", "Reconcile")));

        // Those that only differ from what somebody entered are on the loan's own page.
        found.AddRange((await noted).Where(n => NotedText.HasAdded(n))
            .Select(n => new AttentionItem(AttentionAbout.Accounts, false, "loan", $"{names.AccountName(n.AccountId)}: its bank's notes give {NotedText.Missing(n)}",
                null, $"/prospera/accounts/{n.AccountId}#bank-notes", "Look", n.Offer)));

        found.AddRange((await paid).Select(p => new AttentionItem(AttentionAbout.Accounts, false, "history", PaidRateText.NoLongerFits(names.AccountName(p.AccountId)), PaidRateText.Both(p),
            $"/prospera/accounts/{p.AccountId}#paid-rate", "Look", PaidRateText.Occasion(p))));

        found.AddRange((await worth).Accounts.Where(a => a.ValueIsOld)
            .Select(a => new AttentionItem(AttentionAbout.Accounts, false, "history", $"{names.AccountName(a.AccountId)} has an old value", "Net worth goes by the last one recorded.", $"/prospera/accounts/{a.AccountId}", "Record", a.ValueDate is { } valued ? DayText.ForInput(valued.ToDay()) : null)));

        return new(before, await occurrences, found, (await cleared).Events.Any(e => e.Copy == KeptCopyState.Kept));
    }

    /// <summary>
    /// What a bank feed wants of somebody. It names an account of Prospera's at most: not the connection, the bank, a number or anything the company said, since an assistant may be shown the list.
    /// </summary>
    private static IEnumerable<AttentionItem> OfFeed(BankFeed feed, HouseholdNames names, DateOnly today)
    {
        if (feed.IsPaused) yield break;
        if (feed.NeedsKey()) yield return new(AttentionAbout.Activity, false, "alert", "A bank feed needs its key again", "Nothing is fetched until then.", $"{BankFeedForms.Page}/{feed.Id}/key", "Type it", $"{feed.Id} {feed.Trouble}");
        foreach (var bank in feed.Banks)
        {
            if (bank.Trouble == BankFeedTrouble.ApprovalNeeded) yield return new(AttentionAbout.Activity, false, "alert", "A bank needs your yes again", "Nothing is fetched from it until then.", BankFeedForms.Page, "Look", $"{bank.Id} needed");
            else if (FeedText.EndsSoon(bank, today)) yield return new(AttentionAbout.Activity, false, "clock", $"Your yes to a bank ends on {DayText.Short(bank.ApprovedUntil)}", "Give it again before then, and nothing stops.", BankFeedForms.Page, "Look", $"{bank.Id} {bank.ApprovedUntil}");
            foreach (var account in bank.Accounts)
            {
                if (account.WaitingImportId.Length > 0)
                {
                    yield return new(AttentionAbout.Activity, false, "import", $"Payments fetched for {names.AccountName(account.AccountId)} wait for you", "Nothing of them is saved yet.", $"/prospera/import/{account.WaitingImportId}", "Look through", account.WaitingImportId);
                }
                else if (FeedText.IsOff(account, today))
                {
                    yield return new(AttentionAbout.Accounts, false, "equal", $"{names.AccountName(account.AccountId)} differs from its bank’s balance", $"It has since {DayText.Short(account.OffSince)}.", BankFeedForms.Account(account.Id), "Look", $"{account.Id} {account.OffSince}");
                }
            }
        }
    }

    /// <summary>What somebody else cleared or put back, for as long as that can be undone. For everyone, whether they may change records or not.</summary>
    private async Task<IEnumerable<AttentionItem>> ClearedAsync(CancellationToken ct) =>
        (await api.GetStartAgainAsync(ct)).Events.Where(e => e.Copy == KeptCopyState.Kept && !e.ByCaller).Select(e => new AttentionItem(AttentionAbout.Everything, false, "history",
            $"{StartAgainText.Did(e)} on {StartAgainText.Time(household, e.At)}", $"What was here before can be put back until {StartAgainText.Time(household, e.KeptUntil)}.", StartAgainForms.Page, "See it"));

    /// <summary>What hasn't been seen on the day it was due, as that reads for whoever is looking.</summary>
    private IEnumerable<AttentionItem> NotSeen(IReadOnlyList<Occurrence> dues)
    {
        foreach (var late in dues.Select(o => o.For(theirs)).Where(o => o.State is OccurrenceState.Late or OccurrenceState.Missed).GroupBy(o => o.ItemId))
        {
            var (last, count) = (late.MaxBy(o => o.Due.ToDay())!, late.Count());
            yield return new(AttentionAbout.Budget, false, "clock", count == 1 ? $"{last.Name} hasn't been seen" : $"{last.Name} hasn't been seen {count} times",
                $"{(count == 1 ? "It was" : "The last was")} due on {BudgetText.Day(last.Due.ToDay())}, {MoneyText.Format(last.PlannedCents)}.",
                RecurringForms.OccurrencePage(last.ItemId, last.Due.ToDay()), "Fix");
        }
    }

    /// <summary>The ones counted: as many again are something new.</summary>
    private static string Which(IEnumerable<string> ids) => string.Join('\n', ids.Order(StringComparer.Ordinal));

    private static string BudgetWords(HouseholdNames names, string budgetId) =>
        names.Budgets.FirstOrDefault(b => b.Id == budgetId) is { PersonId.Length: > 0 } ? $"{names.BudgetName(budgetId)}'s budget" : "the joint budget";
}
