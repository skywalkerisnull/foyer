using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Budgets;

/// <summary>
/// A transaction, or a part of one, as a budget counts it. The amount is the bank's: positive for money in. What another budget's account paid is there
/// twice, as spending and as paid by the other with the amount turned round.
/// </summary>
/// <param name="OtherBudgetId">The other budget, when one paid for the other or the transfer paid something back.</param>
public sealed record BudgetLine(Guid TransactionId, int Part, DateOnly Date, long AmountCents, LineKind Kind, Guid? EnvelopeId, Guid? CategoryId, Guid? OtherBudgetId = null);

/// <summary>What a budget's lines of one kind come to, from a date until the next total's.</summary>
public sealed record BudgetTotal(DateOnly From, LineKind Kind, Guid? EnvelopeId, long AmountCents, int Count, Guid? OtherBudgetId = null);

/// <summary>What was spent on a category, or on transfers to an account outside the budgets, less what came back.</summary>
/// <param name="Weeks">In how many weeks money went out.</param>
public sealed record BudgetSpending(Guid? CategoryId, Guid? AccountId, long Cents, int Count, int Weeks);

/// <summary>Reads what a budget's transactions count as. <see cref="BudgetScheme"/> has the rules.</summary>
public sealed class BudgetLines(ProsperaDbContext db, HomeChoices home)
{
    /// <summary>
    /// The budget that spends an account's money; null when none does. Transaction accounts and cards are in one unless
    /// <paramref name="inBudget"/>, what someone chose, says otherwise. The account's owners must be loaded.
    /// </summary>
    public static Guid? BudgetOf(AccountEntity account, bool? inBudget)
    {
        return IsInBudget(account.Source, account.Kind, inBudget) ? OwnersOf(account) : null;
    }

    /// <summary>Whether a budget spends the money of an account like this. Without transactions there is no spending to see.</summary>
    public static bool IsInBudget(BalanceSource source, AccountKind kind, bool? inBudget) =>
        source == BalanceSource.Transactions && (inBudget ?? kind is AccountKind.Transaction or AccountKind.CreditCard);

    /// <summary>The budget of an account's owners. They must be loaded.</summary>
    private static Guid OwnersOf(AccountEntity account) => account.Shares.Count == 1 ? account.Shares[0].PersonId : BudgetEntity.JointId;

    /// <summary>The budget each budget account is in, by the account's id.</summary>
    public async Task<IReadOnlyDictionary<Guid, Guid>> AccountsAsync(CancellationToken ct) => (await OwnedAsync(ct)).InBudgets;

    /// <summary>The same, and the budget of every account's owners.</summary>
    private async Task<(IReadOnlyDictionary<Guid, Guid> InBudgets, IReadOnlyDictionary<Guid, Guid> Owners)> OwnedAsync(CancellationToken ct)
    {
        var chosen = await db.BudgetAccounts.AsNoTracking().ToDictionaryAsync(a => a.AccountId, a => (bool?)a.InBudget, ct);
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Shares).ToListAsync(ct);
        return (accounts.Select(a => (a.Id, Budget: BudgetOf(a, chosen.GetValueOrDefault(a.Id)))).Where(a => a.Budget is not null).ToDictionary(a => a.Id, a => a.Budget!.Value), accounts.ToDictionary(a => a.Id, OwnersOf));
    }

    /// <summary>A budget with everything its rules need.</summary>
    public async Task<BudgetScheme> SchemeAsync(BudgetEntity budget, CancellationToken ct)
    {
        var envelopes = await db.Envelopes.AsNoTracking().Include(e => e.Amounts).Include(e => e.Categories).Include(e => e.Accounts).AsSplitQuery()
            .Where(e => e.BudgetId == budget.Id).OrderBy(e => e.Id).ToListAsync(ct);
        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Kind, ct);
        return new(budget, await SharingAsync(ct), envelopes, categories);
    }

    /// <summary>Which budget purchases are for, as it is set up.</summary>
    public async Task<Sharing> SharingAsync(CancellationToken ct)
    {
        var budgets = await db.Budgets.AsNoTracking().ToListAsync(ct);
        var (inBudgets, owners) = await OwnedAsync(ct);
        return new(
            budgets.Find(b => b.Id == BudgetEntity.JointId)?.SharedFrom, db.IsNarrowed ? new Dictionary<Guid, Guid>(inBudgets) { [Sharing.Unseen] = Sharing.Unseen } : inBudgets, budgets.ToDictionary(b => b.Id, b => b.StartWeek),
            await db.Accounts.Where(a => a.ForBudgetId != null).ToDictionaryAsync(a => a.Id, a => a.ForBudgetId!.Value, ct),
            await db.Categories.Where(c => c.ForBudgetId != null).ToDictionaryAsync(c => c.Id, c => c.ForBudgetId!.Value, ct),
            await OpeningAsync(budgets.Find(b => b.Id == BudgetEntity.JointId)?.SharedFrom, ct)) { Owners = owners };
    }

    /// <summary>What was saved as owed on a day shared spending started; empty when it never started on it.</summary>
    public async Task<Dictionary<(Guid Debtor, Guid Creditor), long>> OpeningAsync(DateOnly? from, CancellationToken ct) =>
        await db.OwedOpenings.AsNoTracking().Where(o => o.From == from).ToDictionaryAsync(o => (o.DebtorId, o.CreditorId), o => o.Cents, ct);

    /// <summary>What the budgets owe each other, right on each day up to one, and at the end of each month before it.</summary>
    public async Task<Owing> OwingAsync(BudgetScheme scheme, DateOnly asAt, CancellationToken ct)
    {
        if (scheme.Owed is { } known && known.AsAt == asAt) return known.Owing;
        var owing = await OwingAsync(scheme.Sharing, asAt, ct);
        scheme.Owed = (asAt, owing);
        return owing;
    }

    /// <summary>The same for a choice that isn't made yet.</summary>
    /// <param name="sharing">The choice.</param>
    /// <param name="asAt">The last day.</param>
    /// <param name="ct">Stops it.</param>
    /// <param name="by">What makes two marked sides one transfer; null for what the home chose.</param>
    public async Task<Owing> OwingAsync(Sharing sharing, DateOnly asAt, CancellationToken ct, TransferRules? by = null) =>
        await OwingAsync(sharing, asAt, await db.Categories.Where(c => c.Kind == CategoryKind.Income).Select(c => c.Id).ToListAsync(ct), by ?? TransferRules.Of(home), ct);

    private async Task<Owing> OwingAsync(Sharing sharing, DateOnly asAt, List<Guid> income, TransferRules rules, CancellationToken ct)
    {
        if (sharing.From is not { } start) return Owing.Nothing;
        var accounts = sharing.BudgetByAccount.Keys.ToArray();
        // One that was on its way when it started is in what was owed that day, and so is what it settled, which can be a few days later than it.
        var all = await CrossingsAsync(sharing, ct, start.AddDays(-rules.LaterDays), rules);
        var crossings = all.Where(c => c.Date >= start).ToList();

        // A day's purchases come before its transfers, so what is added up for each stretch ends with a day that has one.
        var turns = sharing.Turns.Concat(crossings.Select(c => c.Date.AddDays(1))).Append(asAt.AddDays(1));
        for (var month = new DateOnly(start.Year, start.Month, 1).AddMonths(1); month <= asAt; month = month.AddMonths(1)) turns = turns.Append(month);
        var from = turns.Where(d => d >= start).Distinct().Order().ToArray();
        var scope = db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date >= start);
        var purchases = await CategoryLines.Query(db, scope.Where(t => t.TransferId == null && t.TransferAccountId == null)).Where(l => l.CategoryId == null || !income.Contains(l.CategoryId.Value))
            .GroupBy(l => new { Stretch = WidthBucket(l.Date, from), l.AccountId, l.CategoryId, l.ForBudgetId, l.SettledBy })
            .Select(g => new { g.Key.Stretch, g.Key.AccountId, g.Key.CategoryId, g.Key.ForBudgetId, Outside = (Guid?)null, g.Key.SettledBy, Cents = g.Sum(l => l.AmountCents) }).ToListAsync(ct);
        var outside = await Sides(scope).Where(t => !accounts.Contains(t.OtherAccountId))
            .GroupBy(t => new { Stretch = WidthBucket(t.Date, from), t.AccountId, t.ForBudgetId, t.OtherAccountId })
            .Select(g => new { g.Key.Stretch, g.Key.AccountId, CategoryId = (Guid?)null, g.Key.ForBudgetId, Outside = (Guid?)g.Key.OtherAccountId, SettledBy = (Guid?)null, Cents = g.Sum(t => t.AmountCents) }).ToListAsync(ct);
        // What a payment settled was owed by the time it left, however much later the card shows either.
        var payments = all.SelectMany(c => c.In.Select(i => (i.Id, Crossing: c))).DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => p.Crossing);
        var bought = purchases.Concat(outside).SelectMany(p =>
        {
            var (day, payer) = (from[p.Stretch - 1], sharing.BudgetByAccount[p.AccountId]);
            if (p.Outside is not { } other)
            {
                var whom = sharing.Resolve(p.AccountId, p.CategoryId, p.ForBudgetId, day).Budget;
                if (p.SettledBy is not { } by || !payments.TryGetValue(by, out var paid) || paid.From != whom || paid.Date >= day) return [new Bought(day, whom, payer, -p.Cents)];
                return paid.Date < start ? [] : [new(paid.Date, whom, payer, -p.Cents)];
            }

            var (budget, funder) = sharing.ResolveOutside(p.AccountId, p.ForBudgetId, day, other);
            return funder is { } whose ? new[] { new Bought(day, budget, payer, -p.Cents), new Bought(day, budget, whose, p.Cents) } : [new Bought(day, budget, payer, -p.Cents)];
        }).Where(b => b.For != b.PaidBy && b.Cents != 0);
        return new(sharing.Opening.Where(o => o.Value != 0).Select(o => new OwedEntry(start, o.Key.Debtor, o.Key.Creditor, o.Value, OwedKind.Opening)), bought, crossings);
    }

    /// <summary>The transfers between accounts of two budgets since shared spending started, and those that were on their way then.</summary>
    /// <param name="since">The first day either side of them may be on, when that isn't the start.</param>
    /// <param name="by">What makes two marked sides one transfer; null for what the home chose.</param>
    public async Task<IReadOnlyList<Crossing>> CrossingsAsync(Sharing sharing, CancellationToken ct, DateOnly? since = null, TransferRules? by = null)
    {
        if ((sharing.IsOn ? since ?? sharing.From : null) is not { } start) return [];
        var (accounts, budgets) = (sharing.BudgetByAccount.Keys.ToArray(), sharing.BudgetByAccount);
        var linked = await (from o in db.Transactions
                            join i in db.Transactions on o.TransferId equals i.TransferId
                            where o.TransferId != null && o.AmountCents < 0 && i.Id != o.Id && (o.Date >= start || i.Date >= start) && accounts.Contains(o.AccountId) && accounts.Contains(i.AccountId)
                            select new { o.Id, InId = i.Id, o.Date, InOn = i.Date, From = o.AccountId, To = i.AccountId, Cents = -o.AmountCents }).ToListAsync(ct);
        return
        [
            .. linked.Where(t => budgets[t.From] != budgets[t.To]).Select(t => new Crossing(t.Id, t.Date < t.InOn ? t.Date : t.InOn, budgets[t.From], budgets[t.To], t.Cents)
            {
                Out = [new(t.Id, t.Date, t.Cents, t.From)], In = [new(t.InId, t.InOn, t.Cents, t.To)],
            }),
            .. (await MarkedMovesAsync(sharing, ct, by)).Where(m => budgets[m.From] != budgets[m.To])
                .GroupBy(m => (Id: m.Left?.Id ?? m.Arrived[0].Side.Id, To: budgets[m.To])).Select(g =>
                {
                    var (left, cents) = (g.First().Left, g.Sum(m => m.Cents));
                    return new Crossing(g.Key.Id, g.Min(m => m.On), budgets[g.First().From], g.Key.To, cents)
                    {
                        Out = left is null ? [] : [new(left.Id, left.On, cents, left.From)], FeeCents = g.Sum(m => m.FeeCents),
                        In = [.. g.SelectMany(m => m.Arrived).OrderBy(a => a.Side.On).ThenBy(a => a.Side.Id).Select(a => new CrossingSide(a.Side.Id, a.Side.On, a.Cents, a.Side.To))],
                    };
                }).Where(c => c.Out.Concat(c.In).Any(s => s.On >= start)),
        ];
    }

    /// <summary>What was marked as a transfer between two budget accounts, on either of them, put together: also what was on its way when shared spending started.</summary>
    public async Task<IReadOnlyList<MarkedMove>> MarkedMovesAsync(Sharing sharing, CancellationToken ct, TransferRules? by = null)
    {
        if (!sharing.IsOn) return [];
        // All there ever were: leaving out the oldest first could leave an arrival without what it belongs to, and that would take the next one's.
        var accounts = sharing.BudgetByAccount.Keys.ToArray();
        return await MarkedMovesAsync(db.Transactions.Where(t => accounts.Contains(t.AccountId) && accounts.Contains(t.TransferAccountId!.Value)), by ?? TransferRules.Of(home), ct);
    }

    /// <summary>The same for the marked ones among some transactions.</summary>
    public static async Task<IReadOnlyList<MarkedMove>> MarkedMovesAsync(IQueryable<TransactionEntity> among, TransferRules rules, CancellationToken ct) =>
        BothSides.Join((await among.Where(t => t.TransferAccountId != null).Select(t => new { t.Id, t.Date, t.AccountId, Other = t.TransferAccountId!.Value, t.AmountCents }).ToListAsync(ct))
            .Select(t => t.AmountCents < 0 ? new MarkedSide(t.Id, t.Date, -t.AmountCents, t.AccountId, t.Other, false) : new MarkedSide(t.Id, t.Date, t.AmountCents, t.Other, t.AccountId, true)), rules);

    /// <summary>What moved between the budgets' accounts and each account in no budget: positive for what came into the budget's.</summary>
    public async Task<IReadOnlyList<(Guid Outside, Guid Budget, long Cents)>> OutsideAsync(Sharing sharing, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var accounts = sharing.BudgetByAccount.Keys.ToArray();
        var moved = await Sides(db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date >= from && t.Date <= to)).Where(t => !accounts.Contains(t.OtherAccountId))
            .GroupBy(t => new { t.AccountId, t.OtherAccountId, In = t.AmountCents > 0 }).Select(g => new { g.Key.AccountId, g.Key.OtherAccountId, Cents = g.Sum(t => t.AmountCents) }).ToListAsync(ct);
        return [.. moved.Select(m => (m.OtherAccountId, sharing.BudgetByAccount[m.AccountId], m.Cents))];
    }

    /// <summary>What each of some of the budget's envelopes had bought on the accounts of each budget, its own too, in each of some weeks. A week without has none.</summary>
    /// <param name="weeks">The weeks' first days, in order and without gaps.</param>
    public async Task<IReadOnlyList<BoughtByOther>> BoughtInAsync(BudgetScheme scheme, IReadOnlySet<Guid> envelopes, DateOnly[] weeks, CancellationToken ct) =>
    [
        .. (await WeeklyAsync(scheme, weeks, c => c.Kind != LineKind.PaidFor && c.EnvelopeId is { } id && envelopes.Contains(id), ct))
            .Select(p => new BoughtByOther(p.Key.Envelope!.Value, p.Key.Other, p.Key.Week, p.Sum())),
    ];

    /// <summary>What the budget's accounts paid for each other budget in each of some weeks, 0 for a week without.</summary>
    public async Task<ILookup<Guid, long>> BoughtForOthersAsync(BudgetScheme scheme, DateOnly[] weeks, CancellationToken ct)
    {
        var paid = await WeeklyAsync(scheme, weeks, c => c.Kind == LineKind.PaidFor, ct);
        return paid.Select(p => p.Key.Other).Distinct().SelectMany(other => weeks.Select((_, week) => (Other: other, Cents: Math.Max(0, paid[(null, other, week)].Sum())))).ToLookup(w => w.Other, w => w.Cents);
    }

    private async Task<ILookup<(Guid? Envelope, Guid Other, int Week), long>> WeeklyAsync(BudgetScheme scheme, DateOnly[] weeks, Func<Counted, bool> wanted, CancellationToken ct)
    {
        if (weeks.Length == 0) return Array.Empty<((Guid?, Guid, int) Key, long Cents)>().ToLookup(w => w.Key, w => w.Cents);
        var (stretches, weekOf) = Stretches(scheme, weeks);
        var sorted = await CategoryLines.Query(db, Others(scheme, weeks[0], weeks[^1].AddDays(6)))
            .GroupBy(l => new { Stretch = WidthBucket(l.Date, stretches), l.AccountId, l.CategoryId, l.ForBudgetId })
            .Select(g => new { g.Key.Stretch, g.Key.AccountId, g.Key.CategoryId, g.Key.ForBudgetId, Cents = g.Sum(l => l.AmountCents) }).ToListAsync(ct);
        return sorted.SelectMany(s => scheme.OfPurchase(s.AccountId, s.CategoryId, s.ForBudgetId, stretches[s.Stretch - 1]).Where(c => wanted(c.Counted))
            .Select(c => (Key: (c.Counted.EnvelopeId, c.Other ?? scheme.Budget.Id, weekOf[s.Stretch - 1]), Cents: -s.Cents))).ToLookup(p => p.Key, p => p.Cents);
    }

    /// <summary>
    /// Some weeks, cut again wherever what something counts as may change: a budget, an envelope or shared spending can start in the middle of a week, since weeks may have started on
    /// another day then. With each stretch's first day, which week it is of.
    /// </summary>
    /// <param name="scheme">The budget.</param>
    /// <param name="weeks">The weeks' first days, in order and without gaps.</param>
    private static (DateOnly[] From, int[] Week) Stretches(BudgetScheme scheme, DateOnly[] weeks)
    {
        var from = weeks.Concat(scheme.Turns.Concat(scheme.Sharing.Turns).Where(d => d > weeks[0] && d < weeks[^1].AddDays(7))).Distinct().Order().ToArray();
        return (from, [.. from.Select(d => (d.DayNumber - weeks[0].DayNumber) / 7)]);
    }

    /// <summary>A budget's lines between two dates, newest first. Transfers inside it are left out.</summary>
    public async Task<IReadOnlyList<BudgetLine>> ForAsync(Guid budgetId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var budget = await db.Budgets.AsNoTracking().SingleOrDefaultAsync(b => b.Id == budgetId, ct) ?? throw RpcErrors.NotFound("Budget");
        return await ForAsync(await SchemeAsync(budget, ct), from, to, ct);
    }

    /// <summary>The same for a budget that is already loaded.</summary>
    public async Task<IReadOnlyList<BudgetLine>> ForAsync(BudgetScheme scheme, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from < scheme.Budget.StartWeek) from = scheme.Budget.StartWeek;
        var sorted = await CategoryLines.Query(db, Others(scheme, from, to))
            .Select(l => new { l.TransactionId, l.Part, l.AccountId, l.Date, l.AmountCents, l.CategoryId, l.ForBudgetId }).ToListAsync(ct);
        var repaid = (await OwingAsync(scheme, to, ct)).Repayments.Where(r => r.Budget == scheme.Budget.Id).ToLookup(r => r.Id);
        var transfers = await Transfers(scheme, from, to).ToListAsync(ct);
        return
        [
            .. sorted.SelectMany(l => scheme.OfPurchase(l.AccountId, l.CategoryId, l.ForBudgetId, l.Date)
                    .Select(c => new BudgetLine(l.TransactionId, l.Part, l.Date, c.Sign * l.AmountCents, c.Counted.Kind, c.Counted.EnvelopeId, l.CategoryId, c.Other)))
                .Concat(transfers.SelectMany(Moved))
                .OrderByDescending(l => l.Date).ThenBy(l => l.TransactionId).ThenBy(l => l.Part).ThenBy(l => l.Kind),
        ];

        IEnumerable<BudgetLine> Moved(TransferSide t)
        {
            if (!scheme.InBudgets(t.OtherAccountId))
            {
                return scheme.OfOutside(t.AccountId, t.OtherAccountId, t.ForBudgetId, t.Date).Select(c => new BudgetLine(t.Id, 0, t.Date, c.Sign * t.AmountCents, c.Counted.Kind, c.Counted.EnvelopeId, null, c.Other));
            }

            if (!scheme.IsOurs(t.AccountId) || scheme.OfTransfer(t.OtherAccountId, t.AmountCents > 0, t.Date) is not { } counted) return [];
            var other = scheme.Sharing.BudgetByAccount[t.OtherAccountId];
            // One that reached accounts of two budgets paid each of them back.
            var paid = repaid[t.Id].GroupBy(r => r.Other).Select(g => new BudgetLine(t.Id, 0, t.Date, g.Sum(r => r.Cents), LineKind.PaidBack, null, null, g.Key)).ToList();
            return paid.Append(new(t.Id, 0, t.Date, t.AmountCents - paid.Sum(p => p.AmountCents), counted.Kind, null, null, other)).Where(l => l.AmountCents != 0);
        }
    }

    /// <summary>
    /// What a budget's lines come to from its start to a date, apart for each stretch between two of <paramref name="turns"/>.
    /// The database adds them up, so what is read grows with the turns and what was spent on, not with the transactions.
    /// </summary>
    public async Task<IReadOnlyList<BudgetTotal>> TotalsAsync(BudgetScheme scheme, IEnumerable<DateOnly> turns, DateOnly to, CancellationToken ct)
    {
        var start = scheme.Budget.StartWeek;
        var from = turns.Concat(scheme.Turns).Where(d => d >= start && d <= to).Distinct().Order().ToArray();
        if (from.Length == 0) return [];

        var sorted = await CategoryLines.Query(db, Others(scheme, start, to))
            .GroupBy(l => new { Stretch = WidthBucket(l.Date, from), l.AccountId, l.CategoryId, l.ForBudgetId })
            .Select(g => new { g.Key.Stretch, g.Key.AccountId, g.Key.CategoryId, g.Key.ForBudgetId, Cents = g.Sum(l => l.AmountCents), Count = g.Count() }).ToListAsync(ct);
        var transfers = await Transfers(scheme, start, to)
            .GroupBy(t => new { Stretch = WidthBucket(t.Date, from), t.AccountId, t.OtherAccountId, t.ForBudgetId, In = t.AmountCents > 0 })
            .Select(g => new { g.Key.Stretch, g.Key.AccountId, g.Key.OtherAccountId, g.Key.ForBudgetId, g.Key.In, Cents = g.Sum(t => t.AmountCents), Count = g.Count() }).ToListAsync(ct);

        // Nothing counts differently within a stretch, so its first day stands for all of it.
        return
        [
            .. sorted.SelectMany(s => scheme.OfPurchase(s.AccountId, s.CategoryId, s.ForBudgetId, from[s.Stretch - 1]).Select(c => Total(c, s.Stretch, s.Cents, s.Count))),
            .. transfers.Where(t => !scheme.InBudgets(t.OtherAccountId))
                .SelectMany(t => scheme.OfOutside(t.AccountId, t.OtherAccountId, t.ForBudgetId, from[t.Stretch - 1]).Select(c => Total(c, t.Stretch, t.Cents, t.Count))),
            .. transfers.Where(t => scheme.IsOurs(t.AccountId) && scheme.InBudgets(t.OtherAccountId))
                .Select(t => scheme.OfTransfer(t.OtherAccountId, t.In, from[t.Stretch - 1]) is { } counted ? Total((counted, null, 1), t.Stretch, t.Cents, t.Count) : null).OfType<BudgetTotal>(),
            .. (await OwingAsync(scheme, to, ct)).Repayments.Where(r => r.Budget == scheme.Budget.Id && r.On >= start && r.On <= to).GroupBy(r => (r.Id, r.Other)).SelectMany(PaidBack),
        ];

        BudgetTotal Total((Counted Counted, Guid? Other, int Sign) counted, int stretch, long cents, int count) =>
            new(from[stretch - 1], counted.Counted.Kind, counted.Counted.EnvelopeId, counted.Sign * cents, count, counted.Other);

        // The part of a transfer that paid something back is taken off the contribution it was added to above.
        IEnumerable<BudgetTotal> PaidBack(IEnumerable<Repaid> repaid)
        {
            var (one, cents) = (repaid.First(), repaid.Sum(r => r.Cents));
            var first = from.Last(d => d <= one.On);
            var contributed = scheme.Budget.Id == BudgetEntity.JointId ? LineKind.ContributionIn : one.Other == BudgetEntity.JointId || cents < 0 ? LineKind.ContributionOut : LineKind.ContributionIn;
            return [new(first, LineKind.PaidBack, null, cents, 1, one.Other), new(first, contributed, null, -cents, 0)];
        }
    }

    /// <summary>The dates of the budget's transactions that nobody has given a category or confirmed as a transfer, from its start to a date.</summary>
    public async Task<Dictionary<Guid, DateOnly>> UnsortedAsync(BudgetScheme scheme, DateOnly to, CancellationToken ct) =>
        (await CategoryLines.Query(db, Others(scheme, scheme.Budget.StartWeek, to).Where(t => t.CategoryId == null && !t.IsSplit)).ToListAsync(ct))
            .Where(l => scheme.Sharing.Resolve(l.AccountId, null, l.ForBudgetId, l.Date).Budget == scheme.Budget.Id).ToDictionary(l => l.TransactionId, l => l.Date);

    /// <summary>The date of the first transaction on any of the budget's accounts, also from before it starts.</summary>
    public Task<DateOnly?> FirstDateAsync(BudgetScheme scheme, CancellationToken ct) =>
        db.Transactions.Where(t => scheme.AccountIds.Contains(t.AccountId)).MinAsync(t => (DateOnly?)t.Date, ct);

    /// <summary>
    /// What was spent between two dates on what no envelope of the budget has after them, also from before the budget starts. Income,
    /// what has no category and transfers to other budgets aren't in it.
    /// </summary>
    public async Task<IReadOnlyList<BudgetSpending>> UncoveredAsync(BudgetScheme scheme, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var weeks = Enumerable.Range(0, (to.DayNumber - from.DayNumber) / 7 + 1).Select(week => from.AddDays(7 * week)).ToArray();
        var (stretches, weekOf) = Stretches(scheme, weeks);
        var sorted = await CategoryLines.Query(db, Others(scheme, from, to)).Where(l => l.CategoryId != null)
            .GroupBy(l => new { Stretch = WidthBucket(l.Date, stretches), l.AccountId, l.CategoryId, l.ForBudgetId })
            .Select(g => new { g.Key.Stretch, g.Key.AccountId, g.Key.ForBudgetId, Id = g.Key.CategoryId!.Value, Cents = g.Sum(l => l.AmountCents), Count = g.Count(), Out = g.Count(l => l.AmountCents < 0) }).ToListAsync(ct);
        var transfers = await Transfers(scheme, from, to)
            .GroupBy(t => new { Stretch = WidthBucket(t.Date, stretches), t.AccountId, t.OtherAccountId, t.ForBudgetId })
            .Select(g => new { g.Key.Stretch, g.Key.AccountId, g.Key.ForBudgetId, Id = g.Key.OtherAccountId, Cents = g.Sum(t => t.AmountCents), Count = g.Count(), Out = g.Count(t => t.AmountCents < 0) }).ToListAsync(ct);
        return
        [
            .. sorted.Where(s => scheme.CanCoverCategory(s.Id, to.AddDays(1)) && IsMine(s.AccountId, s.Id, s.ForBudgetId, s.Stretch)).GroupBy(s => s.Id)
                .Select(g => new BudgetSpending(g.Key, null, -g.Sum(s => s.Cents), g.Sum(s => s.Count), g.Where(s => s.Out > 0).DistinctBy(s => weekOf[s.Stretch - 1]).Count())),
            .. transfers.Where(t => scheme.CanCoverAccount(t.Id, to.AddDays(1)) && IsMine(t.AccountId, null, t.ForBudgetId, t.Stretch, t.Id)).GroupBy(t => t.Id)
                .Select(g => new BudgetSpending(null, g.Key, -g.Sum(t => t.Cents), g.Sum(t => t.Count), g.Where(t => t.Out > 0).DistinctBy(t => weekOf[t.Stretch - 1]).Count())),
        ];

        bool IsMine(Guid account, Guid? category, Guid? own, int stretch, Guid? outside = null) => scheme.Budget.Id ==
            (outside is { } other && scheme.Sharing.ResolveOutside(account, own, stretches[stretch - 1], other) is var (budget, funder) ? funder ?? budget : scheme.Sharing.Resolve(account, category, own, stretches[stretch - 1]).Budget);
    }

    /// <summary>PostgreSQL's width_bucket: how many of the ascending dates are on or before this one.</summary>
    internal static int WidthBucket(DateOnly date, DateOnly[] from) => throw new NotSupportedException("Only the database can do this.");

    /// <summary>The transactions that aren't transfers and can count in the budget.</summary>
    private IQueryable<TransactionEntity> Others(BudgetScheme scheme, DateOnly from, DateOnly to) => Own(scheme, from, to).Where(t => t.TransferId == null && t.TransferAccountId == null);

    private IQueryable<TransferSide> Transfers(BudgetScheme scheme, DateOnly from, DateOnly to) => Sides(Own(scheme, from, to));

    /// <summary>These transactions' sides of transfers, of either form, with the account at the other end.</summary>
    internal IQueryable<TransferSide> Sides(IQueryable<TransactionEntity> own)
    {
        var linked = from t in own.Where(t => t.TransferId != null)
                     join o in db.Transactions on t.TransferId equals o.TransferId
                     where o.Id != t.Id && o.AccountId != t.AccountId // What went straight through one account came to nothing there.
                     select new TransferSide
                     {
                         Id = t.Id, Date = t.Date, AmountCents = t.AmountCents, AccountId = t.AccountId, OtherAccountId = o.AccountId,
                         ForBudgetId = t.ForChosenBy == ForSource.Person ? t.ForBudgetId : t.SettledFor ?? t.ForBudgetId,
                     };
        var marked = own.Where(t => t.TransferAccountId != null)
            .Select(t => new TransferSide
            {
                Id = t.Id, Date = t.Date, AmountCents = t.AmountCents, AccountId = t.AccountId, OtherAccountId = t.TransferAccountId!.Value,
                ForBudgetId = t.ForChosenBy == ForSource.Person ? t.ForBudgetId : t.SettledFor ?? t.ForBudgetId,
            });
        if (!db.IsNarrowed) return linked.Concat(marked);

        // Whichever way it was put down, and whatever the account is, or how it is counted would say something of an account that isn't seen.
        var seen = db.Seen.Accounts;
        var unseen = own.Where(t => (t.TransferAccountId != null && !seen.Contains(t.TransferAccountId.Value)) || (t.TransferId != null && !db.Transactions.Any(o => o.TransferId == t.TransferId && o.Id != t.Id)))
            .Select(t => new TransferSide
            {
                Id = t.Id, Date = t.Date, AmountCents = t.AmountCents, AccountId = t.AccountId, OtherAccountId = Sharing.Unseen,
                ForBudgetId = t.ForChosenBy == ForSource.Person ? t.ForBudgetId : t.SettledFor ?? t.ForBudgetId,
            });
        return linked.Concat(marked.Where(t => seen.Contains(t.OtherAccountId))).Concat(unseen);
    }

    private IQueryable<TransactionEntity> Own(BudgetScheme scheme, DateOnly from, DateOnly to)
    {
        var accounts = scheme.ReadIds;
        return db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date >= from && t.Date <= to);
    }

    internal sealed class TransferSide
    {
        public Guid Id { get; init; }
        public DateOnly Date { get; init; }
        public long AmountCents { get; init; }
        public Guid AccountId { get; init; }
        public Guid OtherAccountId { get; init; }
        public Guid? ForBudgetId { get; init; }
    }
}
