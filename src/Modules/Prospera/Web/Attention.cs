using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Which area something belongs to, so that its pages can point to their own.</summary>
public enum AttentionAbout { Budget, Accounts, Plan, Activity }

/// <summary>One thing that needs a look: an icon, a sentence, perhaps a figure, and one place to do something about it.</summary>
/// <param name="About">Whose it is.</param>
/// <param name="Urgent">Money is short or over. The rest can wait.</param>
/// <param name="Icon">From IconSprite.</param>
/// <param name="Title">What is so, as one sentence without its full stop.</param>
/// <param name="More">What makes it worth knowing.</param>
/// <param name="Href">Where to do something about it. It may be a panel.</param>
/// <param name="Action">What that is, in a word or two.</param>
public sealed record AttentionItem(AttentionAbout About, bool Urgent, string Icon, string Title, string? More, string Href, string Action);

/// <summary>What <see cref="Attention"/> found last, for everyone: both people see the same household.</summary>
internal sealed class AttentionMemory
{
    /// <summary>One at a time: after a change every open page asks at once.</summary>
    public SemaphoreSlim Turn { get; } = new(1);

    public (HouseholdMoment Moment, IReadOnlyList<AttentionItem> Items)? Last { get; set; }
}

/// <summary>
/// "Needs a look": the one list of what waits for a person, from what the pages say already. It is worked out when somebody asks and kept
/// until any record or the date changes. It never waits for a forecast: what that warns of is <c>AttentionForecast</c>, and isn't counted.
/// </summary>
internal sealed class Attention(ProsperaApiClient api, AttentionMemory memory, HouseholdMoments moments, IHttpContextAccessor accessor)
{
    /// <summary>How far back a payment that didn't come is still worth a look. /recurring has the older ones.</summary>
    private const int DaysBack = 35;

    /// <summary>Everything, what is urgent first. For someone who may not change records, only what is short or over: they can do nothing about the rest. For a child or an assistant, nothing.</summary>
    public async Task<IReadOnlyList<AttentionItem>> ListAsync(CancellationToken ct = default)
    {
        // Before anything remembered: it may be from somebody else's visit.
        var user = accessor.HttpContext?.User;
        if (!Shell.ShellAsker.MayBeTold(user)) return [];
        var all = await EverythingAsync(ct);
        return !user!.May(ProsperaPolicies.Change) ? [.. all.Where(i => i.Urgent)] : all;
    }

    private async Task<IReadOnlyList<AttentionItem>> EverythingAsync(CancellationToken ct)
    {
        var now = await moments.NowAsync(ct);
        if (memory.Last is { } last && last.Moment == now) return last.Items;
        await memory.Turn.WaitAsync(ct);
        try
        {
            if (memory.Last is { } meanwhile && meanwhile.Moment == now) return meanwhile.Items;
            var items = await FindAsync(now.Today, ct);
            // Kept with the version from before it was read: a change since then has it worked out again.
            memory.Last = (now, items);
            return items;
        }
        finally
        {
            memory.Turn.Release();
        }
    }

    private async Task<IReadOnlyList<AttentionItem>> FindAsync(DateOnly today, CancellationToken ct)
    {
        var names = await HouseholdNames.LoadAsync(api, ct);
        var periods = Task.WhenAll(names.Budgets.Select(b => api.GetBudgetPeriodAsync(new() { BudgetId = b.Id, View = BudgetView.Week }, ct)));
        var occurrences = api.ListOccurrencesAsync(new() { From = today.AddDays(-DaysBack).ToProto(), To = today.ToProto() }, ct);
        var shortfalls = api.ListAccountShortfallsAsync(ct);
        var unlinked = api.ListTransferSuggestionsAsync(ct);
        var missing = api.ListMissingSidesAsync(ct);
        var uncategorised = api.ListTransactionsAsync(new() { Uncategorised = true, PageSize = 1 }, ct);
        var payments = api.ListCardPaymentsAsync(countOnly: true, ct);
        var imports = api.ListImportsAsync(ct: ct);
        var worth = api.GetNetWorthAsync(ct);
        var statements = api.ListReconcileAccountsAsync(ct);
        var recurring = api.ListRecurringSuggestionsAsync(ct);
        await Task.WhenAll(recurring, periods, occurrences, shortfalls, unlinked, missing, uncategorised, payments, imports, worth, statements);

        var found = new List<AttentionItem>();
        foreach (var each in await shortfalls)
        {
            found.Add(new(AttentionAbout.Budget, true, "alert", CoverText.Short(each, names.AccountName(each.AccountId)).TrimEnd('.'), CoverText.TopUp(each), "/prospera/recurring#due", "See what is due"));
        }

        foreach (var period in await periods)
        {
            foreach (var line in period.Envelopes.Where(e => e.OverCents > 0))
            {
                found.Add(new(AttentionAbout.Budget, true, "alert", $"{line.Name} is over by {MoneyText.Format(line.OverCents)}", $"In {BudgetWords(names, period.BudgetId)}, this week.", $"/prospera/week/envelopes/{line.EnvelopeId}", "Open it"));
            }

            foreach (var line in period.Envelopes.Where(e => e.OverCents == 0 && e.Shortfall is not null))
            {
                found.Add(new(AttentionAbout.Budget, true, "alert", $"{line.Name} will be short by {MoneyText.Format(line.Shortfall.Cents)}",
                    $"For {line.Shortfall.Bill.Name} on {BudgetText.Day(line.Shortfall.Bill.Due.ToDay())}.", $"/prospera/week/envelopes/{line.EnvelopeId}", "Open it"));
            }
        }

        foreach (var late in (await occurrences).Where(o => o.State is OccurrenceState.Late or OccurrenceState.Missed).GroupBy(o => o.ItemId))
        {
            var (last, count) = (late.MaxBy(o => o.Due.ToDay())!, late.Count());
            found.Add(new(AttentionAbout.Budget, false, "clock", count == 1 ? $"{last.Name} hasn't been seen" : $"{last.Name} hasn't been seen {count} times",
                $"{(count == 1 ? "It was" : "The last was")} due on {BudgetText.Day(last.Due.ToDay())}, {MoneyText.Format(last.PlannedCents)}.",
                RecurringForms.OccurrencePage(last.ItemId, last.Due.ToDay()), "Fix"));
        }

        if ((await payments).WaitingCount is > 0 and var waiting)
        {
            found.Add(new(AttentionAbout.Budget, false, "people", waiting == 1 ? "1 card payment waits for you to say what it paid for" : $"{waiting} card payments wait for you to say what they paid for", null, "/prospera/settle", "Settle"));
        }

        if ((await recurring).Count is > 0 and var likely)
        {
            found.Add(new(AttentionAbout.Budget, false, "repeat", likely == 1 ? "1 likely bill or pay found in your transactions" : $"{likely} likely bills and pays found in your transactions", null, "/prospera/recurring/found", "Look"));
        }

        if ((await unlinked).Count is > 0 and var pairs)
        {
            found.Add(new(AttentionAbout.Activity, false, "transfer", TransferText.Unlinked(pairs), "Until they are, a budget may count them as spending.", "/prospera/transfers", "Check"));
        }

        if ((await missing).Count is > 0 and var sides) found.Add(new(AttentionAbout.Activity, false, "transfer", TransferText.Missing(sides), null, "/prospera/transfers#missing", "Check"));

        if ((await uncategorised).UncategorisedCount is > 0 and var without)
        {
            found.Add(new(AttentionAbout.Activity, false, "tag", FormattableString.Invariant($"{without:N0} {(without == 1 ? "transaction has" : "transactions have")} no category"), null, "/prospera/transactions?uncategorised=true", "Choose"));
        }

        found.AddRange((await imports).Where(i => i.State == ImportState.Draft)
            .Select(i => new AttentionItem(AttentionAbout.Activity, false, "import", $"{i.FileName} isn't imported yet", "It waits for you to check it.", $"/prospera/import/{i.Id}", "Check")));

        found.AddRange((await statements).Where(s => s.DisagreesOn is not null)
            .Select(s => new AttentionItem(AttentionAbout.Accounts, false, "equal", $"{names.AccountName(s.AccountId)} no longer agrees with its statement of {DayText.Short(s.DisagreesOn)}",
                $"It is out by {MoneyText.Format(Math.Abs(s.DisagreesCents))}.", $"/prospera/accounts/{s.AccountId}/reconcile", "Reconcile")));

        found.AddRange((await worth).Accounts.Where(a => a.ValueIsOld)
            .Select(a => new AttentionItem(AttentionAbout.Accounts, false, "history", $"{names.AccountName(a.AccountId)} has an old value", "Net worth goes by the last one recorded.", $"/prospera/accounts/{a.AccountId}", "Record")));

        return [.. found.OrderByDescending(i => i.Urgent)];
    }

    private static string BudgetWords(HouseholdNames names, string budgetId) =>
        names.Budgets.FirstOrDefault(b => b.Id == budgetId) is { PersonId.Length: > 0 } ? $"{names.BudgetName(budgetId)}'s budget" : "the joint budget";
}
