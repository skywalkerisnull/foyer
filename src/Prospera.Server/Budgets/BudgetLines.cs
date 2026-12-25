using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Budgets;

/// <summary>A transaction, or a part of one, as a budget counts it. The amount is the bank's: positive for money in.</summary>
public sealed record BudgetLine(Guid TransactionId, int Part, DateOnly Date, long AmountCents, LineKind Kind, Guid? EnvelopeId, Guid? CategoryId);

/// <summary>What a budget's lines of one kind come to, from a date until the next total's.</summary>
public sealed record BudgetTotal(DateOnly From, LineKind Kind, Guid? EnvelopeId, long AmountCents, int Count);

/// <summary>What was spent on a category, or on transfers to an account outside the budgets, less what came back.</summary>
/// <param name="Weeks">In how many weeks money went out.</param>
public sealed record BudgetSpending(Guid? CategoryId, Guid? AccountId, long Cents, int Count, int Weeks);

/// <summary>Reads what a budget's transactions count as. <see cref="BudgetScheme"/> has the rules.</summary>
public sealed class BudgetLines(ProsperaDbContext db)
{
    /// <summary>
    /// The budget that spends an account's money; null when none does. Transaction accounts and cards are in one unless
    /// <paramref name="inBudget"/>, what someone chose, says otherwise. The account's owners must be loaded.
    /// </summary>
    public static Guid? BudgetOf(AccountEntity account, bool? inBudget)
    {
        // Without transactions there is no spending to see.
        if (account.Source != BalanceSource.Transactions) return null;
        if (!(inBudget ?? account.Kind is AccountKind.Transaction or AccountKind.CreditCard)) return null;
        return account.Shares.Count == 1 ? account.Shares[0].PersonId : BudgetEntity.JointId;
    }

    /// <summary>The budget each budget account is in, by the account's id.</summary>
    public async Task<IReadOnlyDictionary<Guid, Guid>> AccountsAsync(CancellationToken ct)
    {
        var chosen = await db.BudgetAccounts.AsNoTracking().ToDictionaryAsync(a => a.AccountId, a => (bool?)a.InBudget, ct);
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Shares).ToListAsync(ct);
        return accounts.Select(a => (a.Id, Budget: BudgetOf(a, chosen.GetValueOrDefault(a.Id)))).Where(a => a.Budget is not null).ToDictionary(a => a.Id, a => a.Budget!.Value);
    }

    /// <summary>A budget with everything its rules need.</summary>
    public async Task<BudgetScheme> SchemeAsync(BudgetEntity budget, CancellationToken ct)
    {
        var envelopes = await db.Envelopes.AsNoTracking().Include(e => e.Amounts).Include(e => e.Categories).Include(e => e.Accounts).AsSplitQuery()
            .Where(e => e.BudgetId == budget.Id).OrderBy(e => e.Id).ToListAsync(ct);
        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Kind, ct);
        return new(budget, await AccountsAsync(ct), envelopes, categories);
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
            .Select(l => new { l.TransactionId, l.Part, l.Date, l.AmountCents, l.CategoryId }).ToListAsync(ct);
        var transfers = await Transfers(scheme, from, to).ToListAsync(ct);
        return
        [
            .. sorted.Select(l => Line(scheme.OfCategory(l.CategoryId, l.Date), l.TransactionId, l.Part, l.Date, l.AmountCents, l.CategoryId))
                .Concat(transfers.Select(t => scheme.OfTransfer(t.OtherAccountId, t.AmountCents > 0, t.Date) is { } counted ? Line(counted, t.Id, 0, t.Date, t.AmountCents, null) : null)
                    .OfType<BudgetLine>())
                .OrderByDescending(l => l.Date).ThenBy(l => l.TransactionId).ThenBy(l => l.Part),
        ];

        static BudgetLine Line(Counted counted, Guid id, int part, DateOnly date, long cents, Guid? categoryId) =>
            new(id, part, date, cents, counted.Kind, counted.EnvelopeId, categoryId);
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
            .GroupBy(l => new { Stretch = WidthBucket(l.Date, from), l.CategoryId })
            .Select(g => new { g.Key.Stretch, g.Key.CategoryId, Cents = g.Sum(l => l.AmountCents), Count = g.Count() }).ToListAsync(ct);
        var transfers = await Transfers(scheme, start, to)
            .GroupBy(t => new { Stretch = WidthBucket(t.Date, from), t.OtherAccountId, In = t.AmountCents > 0 })
            .Select(g => new { g.Key.Stretch, g.Key.OtherAccountId, g.Key.In, Cents = g.Sum(t => t.AmountCents), Count = g.Count() }).ToListAsync(ct);

        // Nothing counts differently within a stretch, so its first day stands for all of it.
        return
        [
            .. sorted.Select(s => Total(scheme.OfCategory(s.CategoryId, from[s.Stretch - 1]), s.Stretch, s.Cents, s.Count))
                .Concat(transfers.Select(t => scheme.OfTransfer(t.OtherAccountId, t.In, from[t.Stretch - 1]) is { } counted ? Total(counted, t.Stretch, t.Cents, t.Count) : null).OfType<BudgetTotal>()),
        ];

        BudgetTotal Total(Counted counted, int stretch, long cents, int count) => new(from[stretch - 1], counted.Kind, counted.EnvelopeId, cents, count);
    }

    /// <summary>The dates of the budget's transactions that nobody has given a category or confirmed as a transfer, from its start to a date.</summary>
    public Task<Dictionary<Guid, DateOnly>> UnsortedAsync(BudgetScheme scheme, DateOnly to, CancellationToken ct) =>
        Others(scheme, scheme.Budget.StartWeek, to).Where(t => t.CategoryId == null && !t.IsSplit).ToDictionaryAsync(t => t.Id, t => t.Date, ct);

    /// <summary>The date of the first transaction on any of the budget's accounts, also from before it starts.</summary>
    public Task<DateOnly?> FirstDateAsync(BudgetScheme scheme, CancellationToken ct) => Own(scheme, DateOnly.MinValue, DateOnly.MaxValue).MinAsync(t => (DateOnly?)t.Date, ct);

    /// <summary>
    /// What was spent between two dates on what no envelope of the budget has after them, also from before the budget starts. Income,
    /// what has no category and transfers to other budgets aren't in it.
    /// </summary>
    public async Task<IReadOnlyList<BudgetSpending>> UncoveredAsync(BudgetScheme scheme, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var weeks = Enumerable.Range(0, (to.DayNumber - from.DayNumber) / 7 + 1).Select(week => from.AddDays(7 * week)).ToArray();
        var sorted = await CategoryLines.Query(db, Others(scheme, from, to)).Where(l => l.CategoryId != null)
            .GroupBy(l => new { Week = WidthBucket(l.Date, weeks), l.CategoryId })
            .Select(g => new { Id = g.Key.CategoryId!.Value, Cents = g.Sum(l => l.AmountCents), Count = g.Count(), Out = g.Count(l => l.AmountCents < 0) }).ToListAsync(ct);
        var transfers = await Transfers(scheme, from, to)
            .GroupBy(t => new { Week = WidthBucket(t.Date, weeks), t.OtherAccountId })
            .Select(g => new { Id = g.Key.OtherAccountId, Cents = g.Sum(t => t.AmountCents), Count = g.Count(), Out = g.Count(t => t.AmountCents < 0) }).ToListAsync(ct);
        return
        [
            .. sorted.Where(s => scheme.CanCoverCategory(s.Id, to.AddDays(1))).GroupBy(s => s.Id)
                .Select(g => new BudgetSpending(g.Key, null, -g.Sum(s => s.Cents), g.Sum(s => s.Count), g.Count(s => s.Out > 0))),
            .. transfers.Where(t => scheme.CanCoverAccount(t.Id, to.AddDays(1))).GroupBy(t => t.Id)
                .Select(g => new BudgetSpending(null, g.Key, -g.Sum(t => t.Cents), g.Sum(t => t.Count), g.Count(t => t.Out > 0))),
        ];
    }

    /// <summary>PostgreSQL's width_bucket: how many of the ascending dates are on or before this one.</summary>
    internal static int WidthBucket(DateOnly date, DateOnly[] from) => throw new NotSupportedException("Only the database can do this.");

    /// <summary>The budget's transactions that aren't transfers.</summary>
    private IQueryable<TransactionEntity> Others(BudgetScheme scheme, DateOnly from, DateOnly to) => Own(scheme, from, to).Where(t => t.TransferId == null && t.TransferAccountId == null);

    /// <summary>The budget's sides of transfers, of either form, with the account at the other end.</summary>
    private IQueryable<TransferSide> Transfers(BudgetScheme scheme, DateOnly from, DateOnly to)
    {
        var own = Own(scheme, from, to);
        var linked = from t in own.Where(t => t.TransferId != null)
                     join o in db.Transactions on t.TransferId equals o.TransferId
                     where o.Id != t.Id
                     select new TransferSide { Id = t.Id, Date = t.Date, AmountCents = t.AmountCents, OtherAccountId = o.AccountId };
        var marked = own.Where(t => t.TransferAccountId != null)
            .Select(t => new TransferSide { Id = t.Id, Date = t.Date, AmountCents = t.AmountCents, OtherAccountId = t.TransferAccountId!.Value });
        return linked.Concat(marked);
    }

    private IQueryable<TransactionEntity> Own(BudgetScheme scheme, DateOnly from, DateOnly to)
    {
        var accounts = scheme.AccountIds;
        return db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date >= from && t.Date <= to);
    }

    private sealed class TransferSide
    {
        public Guid Id { get; init; }
        public DateOnly Date { get; init; }
        public long AmountCents { get; init; }
        public Guid OtherAccountId { get; init; }
    }
}
