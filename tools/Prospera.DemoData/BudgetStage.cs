using System.Net;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>
/// Stage 2: recurring items, budgets and envelopes, for a household someone may have been using since it was loaded. It counts on
/// the accounts' names and the categories, and on nothing else being as it was: every figure is worked out from what is there now.
/// </summary>
internal sealed class BudgetStage(Ready ready, TextWriter output)
{
    private const int WeeksBefore = 8;
    private readonly ProsperaApi api = ready.Api;
    private readonly DateOnly today = ready.Today;
    private readonly List<string> done = [];

    /// <summary>An envelope to add, with what it should then show for this week.</summary>
    private sealed record Envelope(DemoEnvelope Design, long WeeklyCents, long OpeningCents, long LeftCents, IReadOnlyList<string> CategoryIds, IReadOnlyList<string> AccountIds);

    /// <summary>All that is to be added, worked out before any of it is.</summary>
    private sealed record Plan(
        IReadOnlyDictionary<AccountKey, Account> Accounts, IReadOnlyDictionary<AccountKey, Budget> Budgets, DateOnly StartWeek, IReadOnlyList<CreateRecurringItemRequest> ItemsToAdd,
        IReadOnlyList<string> ItemsThere, IReadOnlyList<Envelope> Envelopes);

    public string Current { get; private set; } = "starting";

    /// <summary>What was finished, for the person to be told when the rest fails.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>Whether this server has budgets yet.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        try
        {
            await api.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring", ct);
            return true;
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks everything and works out what to add, then adds it. Until the first item is added, anything wrong is a
    /// <see cref="RefusedException"/> and nothing is changed.
    /// </summary>
    /// <returns>What Prospera shows that isn't as meant.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(Options options, CancellationToken ct)
    {
        Current = "looking at what is there";
        if (!await IsOfferedAsync(ct)) throw new RefusedException("This Prospera has no budgets yet: update it first.");
        var plan = await PlanAsync(options, ct);

        Current = "adding recurring items";
        foreach (var item in plan.ItemsToAdd) await api.PostAsync<RecurringItem>("/prospera/v1/recurring", item, ct);
        Finished($"{plan.ItemsToAdd.Count} recurring items added{Names(plan.ItemsToAdd.Select(i => i.Name))}");
        output.WriteLine($"  {plan.ItemsThere.Count} already there and left alone{Names(plan.ItemsThere)}");
        output.WriteLine("  Streaming subscriptions are left for Prospera to suggest");

        Current = "starting the budgets";
        foreach (var budget in plan.Budgets.Values.Where(b => HistoryStage.FromDate(b.StartWeek) > plan.StartWeek))
        {
            await api.PutAsync<Budget>($"/prospera/v1/budgets/{budget.Id}", new UpdateBudgetRequest { Id = budget.Id, Version = budget.Version, WeekNumber = budget.WeekNumber, StartWeek = HistoryStage.ToDate(plan.StartWeek) }, ct);
        }

        Finished($"3 budgets start no later than {plan.StartWeek:yyyy-MM-dd}");

        var ids = new Dictionary<Envelope, string>();
        async Task AddEnvelopeAsync(Envelope envelope)
        {
            Current = $"adding envelopes, with {ids.Count} of {plan.Envelopes.Count + BudgetDesign.Goals.Count} in";
            var design = envelope.Design;
            ids[envelope] = (await api.PostAsync<Contracts.V1.Envelope>($"/prospera/v1/budgets/{plan.Budgets[design.Budget].Id}/envelopes", new CreateEnvelopeRequest
            {
                BudgetId = plan.Budgets[design.Budget].Id,
                Name = design.Name,
                Kind = design.Kind,
                WeeklyCents = envelope.WeeklyCents,
                OpeningCents = envelope.OpeningCents,
                StartWeek = HistoryStage.ToDate(plan.StartWeek),
                WeekNumber = plan.Budgets[design.Budget].WeekNumber,
                CategoryIds = { envelope.CategoryIds },
                AccountIds = { envelope.AccountIds },
            }, ct)).Id;
        }

        foreach (var envelope in plan.Envelopes) await AddEnvelopeAsync(envelope);

        // What is left over depends on all the others, so Prospera is asked once they are in.
        foreach (var goal in BudgetDesign.Goals)
        {
            var budgeted = goal.WeeklyCents * ((today.DayNumber - plan.StartWeek.DayNumber) / 7 + 1);
            var opening = ((await SafeAsync(plan.Budgets[goal.Budget], ct)).SafeCents - BudgetDesign.SafeCents - budgeted) / 1000 * 1000;
            if (opening >= 0) await AddEnvelopeAsync(new Envelope(goal, goal.WeeklyCents, opening, opening + budgeted, [], []));
            else output.WriteLine($"  {goal.Name} left out: there isn't enough in \"{plan.Accounts[goal.Budget].Name}\" to save for it");
        }

        Finished($"{ids.Count} envelopes added");

        Current = "moving money between envelopes";
        string JointId(string name) => ids.Single(e => e.Key.Design is { Budget: Joint } d && d.Name == name).Value;
        await api.PostAsync<EnvelopeMove>($"/prospera/v1/budgets/{plan.Budgets[Joint].Id}/moves", new MoveMoneyRequest
        {
            BudgetId = plan.Budgets[Joint].Id,
            Date = HistoryStage.ToDate(today),
            FromEnvelopeId = JointId(BudgetDesign.MovedFrom),
            ToEnvelopeId = JointId(BudgetDesign.MovedTo),
            AmountCents = BudgetDesign.MovedCents,
            Note = BudgetDesign.MoveNote,
        }, ct);
        Finished($"{Report.Money(BudgetDesign.MovedCents)} moved from {BudgetDesign.MovedFrom} to {BudgetDesign.MovedTo}");

        Current = "checking what was added";
        return await CheckAsync(plan, ids, ct);
    }

    private void Finished(string what)
    {
        done.Add(what);
        output.WriteLine($"  {what}");
    }

    private static string Names(IEnumerable<string> names) => string.Join(", ", names) is { Length: > 0 } text ? $": {text}" : "";

    private async Task<Plan> PlanAsync(Options options, CancellationToken ct)
    {
        var (accounts, firstName, secondName) = await HouseholdAccounts.FindAsync(api, HouseholdAccounts.ForBudget, ct);
        var designs = BudgetDesign.Recurring(firstName, secondName);
        var categories = await FindCategoriesAsync([.. designs.Select(d => d.Category).OfType<DemoCategory>(), .. BudgetDesign.Envelopes.SelectMany(e => e.Categories)], ct);
        Preflight.RequireYes(options);

        // Asking for the budgets makes them, as opening the budget page does, so it comes after every other check.
        var budgets = await FindBudgetsAsync(accounts, ct);
        // Monday until the home chooses another: the contract's days are .NET's, but for Sunday, which is 7.
        var starts = budgets[Joint].WeekStarts is var day and not Google.Type.DayOfWeek.Unspecified ? (int)day % 7 : 1;
        var start = today.AddDays(-7 * WeeksBefore - ((int)today.DayOfWeek - starts + 7) % 7);

        var spent = new Dictionary<AccountKey, IReadOnlyList<Transaction>>();
        foreach (var (key, budget) in budgets) spent[key] = await TransactionsAsync(api, budget.AccountIds, today.AddMonths(-14), ct);
        var existing = (await api.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring?include_ended=true", ct)).Items;
        var (toAdd, there) = SortItems(designs, existing, accounts, categories, spent, start);

        var bills = toAdd.Select(r => new Planned(r.AccountId, r.OtherAccountId, r.CategoryId, r.Name, r.AmountCents, r.MatchText, new(r.Frequency, HistoryStage.FromDate(r.FirstDue)), null))
            .Concat(existing.Select(i => new Planned(i.AccountId, i.OtherAccountId, i.CategoryId, i.Name, i.AmountCents, i.MatchText, new(i.Frequency, HistoryStage.FromDate(i.FirstDue)),
                i.LastDue is null ? null : HistoryStage.FromDate(i.LastDue)))).ToList();
        var envelopes = BudgetDesign.Envelopes.Select(e => Fit(e, [.. e.Categories.Select(c => categories[c]).Distinct()], [.. (e.Accounts ?? []).Select(a => accounts[a].Id)], spent[e.Budget],
            [.. bills.Where(b => budgets[e.Budget].AccountIds.Contains(b.AccountId))], start)).ToList();
        return new Plan(accounts, budgets, start, toAdd, there, envelopes);
    }

    /// <summary>The categories, wherever they have been moved to. Refused, naming each that is gone, renamed or archived.</summary>
    private async Task<Dictionary<DemoCategory, string>> FindCategoriesAsync(IEnumerable<DemoCategory> wanted, CancellationToken ct)
    {
        // Read now: after a load, the ones it was given are from before.
        var all = (await api.GetAsync<ListCategoriesResponse>("/prospera/v1/categories?include_archived=true", ct)).Categories;
        var found = new Dictionary<DemoCategory, string>();
        var problems = new List<string>();
        foreach (var category in wanted.Distinct())
        {
            var match = all.FirstOrDefault(c => Preflight.Matches(c, category));
            if (match is null && all.Where(c => c.Kind == category.Kind && string.Equals(c.Name, category.Name, StringComparison.OrdinalIgnoreCase)).ToList() is [var moved]) match = moved;
            if (match is { Archived: false }) found[category] = match.Id;
            else problems.Add($"\"{category.Name}\" is {(match is null ? "missing or has another name" : "archived")}");
        }

        return problems.Count == 0 ? found : throw new RefusedException($"The budget needs categories that aren't there, so nothing was added: {string.Join("; ", problems)}.");
    }

    /// <summary>The envelopes there are, by budget, for a person to read; empty when there are none. Asking makes the empty budgets.</summary>
    public async Task<string> EnvelopesThereAsync(CancellationToken ct) => await EnvelopesThereAsync((await api.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets", ct)).Budgets, ct);

    private async Task<string> EnvelopesThereAsync(IEnumerable<Budget> budgets, CancellationToken ct)
    {
        var names = new List<string>();
        foreach (var budget in budgets)
        {
            var envelopes = (await api.GetAsync<ListEnvelopesResponse>($"/prospera/v1/budgets/{budget.Id}/envelopes?include_archived=true", ct)).Envelopes;
            if (envelopes.Count > 0) names.Add($"{NameOf(budget)} ({string.Join(", ", envelopes.Select(e => e.ArchivedFrom is not null ? $"{e.Name}, archived" : e.Name))})");
        }

        return string.Join("; ", names);
    }

    private async Task<Dictionary<AccountKey, Budget>> FindBudgetsAsync(IReadOnlyDictionary<AccountKey, Account> accounts, CancellationToken ct)
    {
        var all = (await api.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets", ct)).Budgets;
        if (await EnvelopesThereAsync(all, ct) is { Length: > 0 } there) throw new RefusedException($"Nothing was written, because these budgets already have envelopes: {there}. An archived envelope counts too.");

        try
        {
            await SafeAsync(all[0], ct);
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            throw new RefusedException("Nothing was written, because this Prospera has no safe to spend yet: update it first.");
        }

        var problems = new List<string>();
        var found = new Dictionary<AccountKey, Budget>();
        foreach (var key in new[] { Joint, First, Second })
        {
            if (all.SingleOrDefault(b => b.AccountIds.Contains(accounts[key].Id)) is { } budget) found[key] = budget;
            else problems.Add($"\"{accounts[key].Name}\" has been taken out of the budgets");
        }

        if (!all.Any(b => b.AccountIds.Contains(accounts[Card].Id))) problems.Add($"\"{accounts[Card].Name}\" has been taken out of the budgets");
        problems.AddRange(BudgetDesign.Envelopes.SelectMany(e => e.Accounts ?? []).Where(k => all.Any(b => b.AccountIds.Contains(accounts[k].Id))).Select(k => $"\"{accounts[k].Name}\" has been put in a budget"));
        return problems.Count == 0 ? found : throw new RefusedException($"The budgets' accounts have been changed, so nothing was added: {string.Join("; ", problems)}.");
    }

    private static string NameOf(Budget budget) => budget.PersonId.Length == 0 ? "Joint" : budget.Name;

    private Task<SafeToSpend> SafeAsync(Budget budget, CancellationToken ct) => api.GetAsync<SafeToSpend>($"/prospera/v1/budgets/{budget.Id}/safeToSpend", ct);

    internal static async Task<IReadOnlyList<Transaction>> TransactionsAsync(ProsperaApi api, IEnumerable<string> accountIds, DateOnly from, CancellationToken ct)
    {
        var transactions = new List<Transaction>();
        foreach (var id in accountIds)
        {
            var page = "";
            do
            {
                var answer = await api.GetAsync<ListTransactionsResponse>(
                    $"/prospera/v1/transactions?account_id={id}&from.year={from.Year}&from.month={from.Month}&from.day={from.Day}&page_token={Uri.EscapeDataString(page)}", ct);
                transactions.AddRange(answer.Transactions);
                page = answer.NextPageToken;
            }
            while (page.Length > 0);
        }

        return transactions;
    }

    /// <summary>Tells the items that are missing from those someone added already, which stay as they are.</summary>
    private (IReadOnlyList<CreateRecurringItemRequest> ToAdd, IReadOnlyList<string> There) SortItems(
        IReadOnlyList<DemoRecurring> designs, IReadOnlyList<RecurringItem> existing, IReadOnlyDictionary<AccountKey, Account> accounts,
        IReadOnlyDictionary<DemoCategory, string> categories, IReadOnlyDictionary<AccountKey, IReadOnlyList<Transaction>> spent, DateOnly start)
    {
        var toAdd = new List<CreateRecurringItemRequest>();
        var there = new List<string>();
        foreach (var design in designs)
        {
            if (existing.FirstOrDefault(i => IsSame(design, i, designs, accounts)) is { } same)
            {
                there.Add(same.Name);
                continue;
            }

            // The latest real amount: the one the next is likeliest to be.
            var account = accounts[design.Account];
            var latest = spent[design.Account].Where(t => t.AccountId == account.Id && Text(t.Description) == design.Text && Math.Sign(t.AmountCents) == Math.Sign(design.Cents)).MaxBy(t => HistoryStage.FromDate(t.Date));
            toAdd.Add(new CreateRecurringItemRequest
            {
                Name = design.Name,
                Kind = design.Kind,
                AccountId = account.Id,
                OtherAccountId = design.Other is { } other ? accounts[other].Id : "",
                CategoryId = design.Category is { } category ? categories[category] : "",
                PersonId = design.Kind == RecurringKind.Income && account.Owners.Count == 1 ? account.Owners[0].PersonId : "",
                AmountCents = latest?.AmountCents ?? design.Cents,
                Varies = design.Varies,
                Frequency = design.Frequency,
                FirstDue = HistoryStage.ToDate(design.Schedule.Between(start, start.AddYears(2)).First()),
                MatchText = design.Text,
            });
        }

        return (toAdd, [.. there.Distinct()]);
    }

    /// <summary>
    /// Whether someone's item is this one: for a transfer, the same two accounts; otherwise the same account and kind, and text that
    /// would find its transactions. Text that is exactly another item's is that one's: "RATES" isn't "RATES 4/18 CARROW".
    /// </summary>
    internal static bool IsSame(DemoRecurring design, RecurringItem item, IReadOnlyList<DemoRecurring> designs, IReadOnlyDictionary<AccountKey, Account> accounts)
    {
        if (item.Kind != design.Kind) return false;
        var accountId = accounts[design.Account].Id;
        if (design.Kind == RecurringKind.Transfer)
        {
            var otherId = accounts[design.Other!.Value].Id;
            return (item.AccountId == accountId && item.OtherAccountId == otherId) || (item.AccountId == otherId && item.OtherAccountId == accountId);
        }

        var text = Text(item.MatchText);
        return item.AccountId == accountId && (text == design.Text
            || (design.Text.Contains(text, StringComparison.Ordinal) && !designs.Any(d => d.Account == design.Account && d.Kind == design.Kind && d.Text == text)));
    }

    /// <summary>The form Prospera compares descriptions in.</summary>
    internal static string Text(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>A recurring item, someone's or one to add.</summary>
    private sealed record Planned(string AccountId, string OtherAccountId, string CategoryId, string Name, long Cents, string Text, Schedule Schedule, DateOnly? LastDue);

    /// <summary>Chooses an envelope's opening amount, and for one of them its weekly amount, from what was really spent since the start.</summary>
    private Envelope Fit(DemoEnvelope design, IReadOnlyList<string> categoryIds, IReadOnlyList<string> accountIds, IReadOnlyList<Transaction> transactions, IReadOnlyList<Planned> planned, DateOnly start)
    {
        var spending = transactions.Where(t => HistoryStage.FromDate(t.Date) >= start && HistoryStage.FromDate(t.Date) <= today)
            .Select(t => (Date: HistoryStage.FromDate(t.Date), Cents: -Counted(t, categoryIds, accountIds))).Where(s => s.Cents != 0).ToList();
        var weeks = (today.DayNumber - start.DayNumber) / 7 + 1;
        var spent = spending.Sum(s => s.Cents);
        var weekly = design.WeeklyCents;
        var isJoint = design.Budget == Joint;
        long opening;
        if (isJoint && design.Name == BudgetDesign.Overspent)
        {
            // Over by a little, so the page has one to show: a lower amount, or some to open with.
            weekly = Math.Clamp((spent - BudgetDesign.OverByCents) / weeks / 100 * 100, BudgetDesign.LeastEatingOutCents, weekly);
            opening = Math.Max(0, spent - BudgetDesign.OverByCents - weekly * weeks) / 100 * 100;
        }
        else if (design.Kind == EnvelopeKind.Spending)
        {
            // The design's amount, or less where these people spend less, so that weeks of it don't pile up.
            var moved = isJoint && design.Name == BudgetDesign.MovedFrom ? BudgetDesign.MovedCents : 0;
            weekly = Math.Clamp((spent + weekly / 2 + moved) / weeks / 500 * 500 + 500, weekly * 6 / 10 / 500 * 500, weekly);
            opening = UpToTen(Math.Max(design.OpeningCents, spent + weekly / 10 + moved - weekly * weeks));
        }
        else
        {
            // Never in the red on the way here, and ready for its bills, except the one that shows what being short looks like.
            var least = LeastOpening(spending, weekly, start);
            var bills = UnpaidBills(planned, transactions, categoryIds, accountIds);
            var needed = Needed(bills, weekly) + spent - weekly * weeks;
            var large = bills.FindIndex(b => b.Text == BudgetDesign.LargeBill);
            opening = isJoint && design.Name == BudgetDesign.ShortOfABill && large >= 0 && bills[large].Due <= today.AddDays(70)
                ? UpToTen(Math.Max(least, Needed(bills[..(large + 1)], weekly) + spent - weekly * weeks - BudgetDesign.ShortByCents))
                : UpToTen(Math.Max(Math.Max(least, needed), design.OpeningCents));
        }

        var movedNow = !isJoint ? 0 : design.Name == BudgetDesign.MovedFrom ? -BudgetDesign.MovedCents : design.Name == BudgetDesign.MovedTo ? BudgetDesign.MovedCents : 0;
        return new Envelope(design, weekly, opening, opening + weekly * weeks - spent + movedNow, categoryIds, accountIds);
    }

    /// <summary>How much of a transaction, or of its parts, is in these categories or went to these accounts.</summary>
    private static long Counted(Transaction t, IReadOnlyList<string> categoryIds, IReadOnlyList<string> accountIds) =>
        t.TransferAccountId.Length > 0 ? accountIds.Contains(t.TransferAccountId) ? t.AmountCents : 0
        : t.Parts.Count > 0 ? t.Parts.Where(p => categoryIds.Contains(p.CategoryId)).Sum(p => p.AmountCents)
        : categoryIds.Contains(t.CategoryId) ? t.AmountCents : 0;

    /// <summary>The least to open with so that no day so far ended below zero. Each day has a seventh of its week's amount.</summary>
    private long LeastOpening(List<(DateOnly Date, long Cents)> spending, long weekly, DateOnly start)
    {
        long least = 0, held = 0;
        for (var day = start; day <= today; day = day.AddDays(1))
        {
            var k = (day.DayNumber - start.DayNumber) % 7;
            held += weekly * (k + 1) / 7 - weekly * k / 7 - spending.Where(s => s.Date == day).Sum(s => s.Cents);
            least = Math.Max(least, -held);
        }

        return least;
    }

    /// <summary>An envelope's bills and transfers still to pay in the next year, and those up to a fortnight late, by date.</summary>
    private List<(DateOnly Due, long Cents, string Name, string Text)> UnpaidBills(
        IReadOnlyList<Planned> planned, IReadOnlyList<Transaction> transactions, IReadOnlyList<string> categoryIds, IReadOnlyList<string> accountIds)
    {
        var used = new HashSet<string>();
        var bills = new List<(DateOnly Due, long Cents, string Name, string Text)>();
        foreach (var item in planned.Where(p => p.Cents < 0 && (categoryIds.Contains(p.CategoryId) || accountIds.Contains(p.OtherAccountId))))
        {
            foreach (var due in item.Schedule.Between(Later(today.AddDays(-14), item.Schedule.Anchor), today.AddYears(1)).Where(d => !(d > item.LastDue)))
            {
                var paid = transactions.FirstOrDefault(t => t.AccountId == item.AccountId && t.AmountCents < 0 && !used.Contains(t.Id) && Text(t.Description).Contains(item.Text, StringComparison.Ordinal)
                    && HistoryStage.FromDate(t.Date) >= due.AddDays(-4) && HistoryStage.FromDate(t.Date) <= due.AddDays(6));
                if (paid is not null) used.Add(paid.Id);
                else bills.Add((due, -item.Cents, item.Name, item.Text));
            }
        }

        return [.. bills.OrderBy(b => b.Due)];
    }

    /// <summary>What must be held now to have enough on each due date, with a week's amount more each Monday.</summary>
    private long Needed(IReadOnlyList<(DateOnly Due, long Cents, string Name, string Text)> bills, long weekly)
    {
        long total = 0, needed = 0;
        foreach (var bill in bills)
        {
            total += bill.Cents;
            needed = Math.Max(needed, total - weekly * Math.Max(0, bill.Due.DayNumber / 7 - today.DayNumber / 7));
        }

        return needed;
    }

    private static long UpToTen(long cents) => Math.Max(0, (cents + 999) / 1000 * 1000);

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    /// <summary>Reads the budgets back and says what differs from the plan.</summary>
    private async Task<IReadOnlyList<string>> CheckAsync(Plan plan, IReadOnlyDictionary<Envelope, string> ids, CancellationToken ct)
    {
        var problems = new List<string>();
        var items = (await api.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring?include_ended=true", ct)).Items;
        foreach (var item in plan.ItemsToAdd.Where(a => !items.Any(i => i.Name == a.Name && i.AccountId == a.AccountId && i.AmountCents == a.AmountCents))) problems.Add($"{item.Name} isn't among the recurring items.");
        foreach (var name in plan.ItemsThere.Where(n => !items.Any(i => i.Name == n))) problems.Add($"{name} is no longer among the recurring items.");

        foreach (var (key, budget) in plan.Budgets)
        {
            var period = await api.GetAsync<BudgetPeriod>($"/prospera/v1/budgets/{budget.Id}/period?view=BUDGET_VIEW_WEEK", ct);
            output.WriteLine($"  {NameOf(budget)}, the week from {HistoryStage.FromDate(period.From):yyyy-MM-dd}:");
            foreach (var (envelope, id) in ids.Where(e => e.Key.Design.Budget == key))
            {
                var line = period.Envelopes.SingleOrDefault(l => l.EnvelopeId == id);
                output.WriteLine($"    {envelope.Design.Name,-20} {Report.Money(envelope.WeeklyCents),10} a week {Report.Money(line?.LeftCents ?? 0),12} {(line?.OverCents > 0 ? "over" : "left")}");
                if (line?.LeftCents != envelope.LeftCents) problems.Add($"{envelope.Design.Name} shows {Report.Money(line?.LeftCents ?? 0)} left, not {Report.Money(envelope.LeftCents)}.");
            }

            var safe = await SafeAsync(budget, ct);
            output.WriteLine($"    Safe to spend until {HistoryStage.FromDate(safe.NextPay):yyyy-MM-dd}: {Report.Money(safe.SafeCents)}; each week {Report.Money(period.WeeklyPlan.NotGivenAJobCents)} isn't given a job");
        }

        return problems;
    }
}
