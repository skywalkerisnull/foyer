using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Budgets;

/// <summary>What something counts as in a budget, and the envelope when that is one.</summary>
public readonly record struct Counted(LineKind Kind, Guid? EnvelopeId = null);

/// <summary>
/// One budget as it is set up: its accounts, its envelopes and what they cover. The rules for what a transaction counts as are
/// here and nowhere else.
/// </summary>
/// <param name="budget">The budget.</param>
/// <param name="sharing">The budget each budget account is in, and which budget a purchase is for. An account in none is outside them all.</param>
/// <param name="envelopes">The budget's envelopes, archived ones too, with everything they have.</param>
/// <param name="categories">Every category's kind.</param>
public sealed class BudgetScheme(
    BudgetEntity budget, Sharing sharing, IReadOnlyList<EnvelopeEntity> envelopes, IReadOnlyDictionary<Guid, CategoryKind> categories)
{
    private readonly IReadOnlyDictionary<Guid, Guid> budgetByAccount = sharing.BudgetByAccount;
    // Several may have had the same one, though no two in the same week.
    private readonly ILookup<Guid, EnvelopeEntity> byCategory = envelopes.SelectMany(e => e.Categories.Select(c => (c.CategoryId, Envelope: e))).ToLookup(c => c.CategoryId, c => c.Envelope);
    private readonly ILookup<Guid, EnvelopeEntity> byAccount = envelopes.SelectMany(e => e.Accounts.Select(a => (a.AccountId, Envelope: e))).ToLookup(a => a.AccountId, a => a.Envelope);

    public BudgetEntity Budget => budget;

    /// <summary>The same budget if other accounts were in the budgets.</summary>
    public BudgetScheme With(IReadOnlyDictionary<Guid, Guid> accounts) => With(sharing with { BudgetByAccount = accounts });

    /// <summary>The same budget if purchases were for other budgets.</summary>
    public BudgetScheme With(Sharing other) => new(budget, other, Envelopes, categories);

    public Sharing Sharing => sharing;

    /// <summary>What the budgets owe each other, and the last day it is known for; read once by <see cref="BudgetLines"/>.</summary>
    internal (DateOnly AsAt, Owing Owing)? Owed { get; set; }

    /// <summary>By position, then name.</summary>
    public IReadOnlyList<EnvelopeEntity> Envelopes { get; } =
        [.. envelopes.OrderBy(e => e.Position).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id)];

    /// <summary>The accounts whose money this budget spends.</summary>
    public IReadOnlyList<Guid> AccountIds { get; } = [.. sharing.BudgetByAccount.Where(a => a.Value == budget.Id).Select(a => a.Key)];

    /// <summary>The accounts whose transactions can count here: all of the budgets' while purchases can be for another one.</summary>
    public IReadOnlyList<Guid> ReadIds => sharing.IsOn ? [.. budgetByAccount.Keys] : AccountIds;

    /// <summary>The first day an envelope counts: its own start, or the budget's when that is later.</summary>
    public DateOnly StartOf(EnvelopeEntity envelope) => envelope.StartWeek > budget.StartWeek ? envelope.StartWeek : budget.StartWeek;

    /// <summary>The Mondays on which what something counts as may change.</summary>
    public IEnumerable<DateOnly> Turns =>
        Envelopes.SelectMany(e => new[] { StartOf(e), e.ArchivedFrom ?? budget.StartWeek }).Append(budget.StartWeek).Concat(sharing.Turns).Where(d => d >= budget.StartWeek).Distinct();

    /// <summary>
    /// What a transfer counts as, seen from one of this budget's accounts. Null between two of its own accounts, such as a
    /// card's repayment: that is nothing.
    /// </summary>
    public Counted? OfTransfer(Guid otherAccountId, bool moneyIn, DateOnly date)
    {
        if (!budgetByAccount.TryGetValue(otherAccountId, out var other)) return In(byAccount[otherAccountId], date);
        if (other == budget.Id) return null;
        // Between a person and the household the contribution is always the person's, so what goes back reduces it.
        if (budget.Id == BudgetEntity.JointId) return new(LineKind.ContributionIn);
        if (other == BudgetEntity.JointId) return new(LineKind.ContributionOut);
        return new(moneyIn ? LineKind.ContributionIn : LineKind.ContributionOut);
    }

    /// <summary>
    /// What a purchase, refund or income on any budget's account counts as here: nothing, one thing, or two when another budget's account paid. Its sign says
    /// whether that is the bank's amount or its opposite, so that a budget's lines always total what its accounts changed by.
    /// </summary>
    /// <param name="own">The budget it was itself said to be for.</param>
    public IEnumerable<(Counted Counted, Guid? Other, int Sign)> OfPurchase(Guid accountId, Guid? categoryId, Guid? own, DateOnly date) =>
        categoryId is { } id && categories.GetValueOrDefault(id) == CategoryKind.Income ? IsOurs(accountId) ? [(new(LineKind.Income), null, 1)] : []
            : For(accountId, sharing.Resolve(accountId, categoryId, own, date).Budget, () => OfCategory(categoryId, date));

    /// <summary>The same for a transfer between any budget's account and one outside them all.</summary>
    public IEnumerable<(Counted Counted, Guid? Other, int Sign)> OfOutside(Guid accountId, Guid otherAccountId, Guid? own, DateOnly date)
    {
        var (spender, funder) = sharing.ResolveOutside(accountId, own, date, otherAccountId);
        if (funder is not { } whose) return For(accountId, spender, () => In(byAccount[otherAccountId], date));
        // Someone else's money paid the payer back for what the household bought, which it bought all the same.
        var payer = budgetByAccount[accountId];
        return budget.Id == spender ? [(new(LineKind.PaidBy), payer, -1), (new(LineKind.PaidBy), whose, 1)]
            : budget.Id == payer ? [(new(LineKind.PaidFor), spender, 1)]
            : budget.Id == whose ? [(In(byAccount[otherAccountId], date), null, 1), (new(LineKind.PaidFor), spender, -1)] : [];
    }

    private IEnumerable<(Counted Counted, Guid? Other, int Sign)> For(Guid accountId, Guid spender, Func<Counted> spent)
    {
        var payer = budgetByAccount[accountId];
        if (spender == budget.Id) yield return (spent(), payer == spender ? null : payer, 1);
        if (payer == spender) yield break;
        if (spender == budget.Id) yield return (new(LineKind.PaidBy), payer, -1);
        else if (payer == budget.Id) yield return (new(LineKind.PaidFor), spender, 1);
    }

    /// <summary>What anything but a transfer counts as, when it is for this budget.</summary>
    public Counted OfCategory(Guid? categoryId, DateOnly date) => categoryId is not { } id ? new(LineKind.Unsorted)
        : categories.GetValueOrDefault(id) == CategoryKind.Income ? new(LineKind.Income)
        : In(byCategory[id], date);

    /// <summary>
    /// What a recurring item comes to in this budget, from the paying accounts' side, on a date it is due. Null when it isn't for this budget, or
    /// only moves money between its accounts. What this budget's account pays for another is owed back at once, so it is null here too.
    /// </summary>
    /// <param name="countedOn">The date to go by for what it counts as, when that isn't the date it is due.</param>
    public (Counted Counted, long Cents)? OfItem(RecurringItemEntity item, DateOnly due, DateOnly? countedOn = null)
    {
        var (amount, day) = (item.AmountOn(due).AmountCents, countedOn ?? due);
        var (own, other) = (IsOurs(item.AccountId), item.OtherAccountId is { } id && IsOurs(id));
        if (item.Kind == RecurringKind.Income) return own ? (OfCategory(item.CategoryId, day), amount) : null;
        if (item.Kind != RecurringKind.Transfer) return InBudgets(item.AccountId) ? Mine(OfPurchase(item.AccountId, item.CategoryId, null, day), amount) : null;
        if (item.OtherAccountId is { } end && InBudgets(item.AccountId) != InBudgets(end))
        {
            // Money from outside that pays another budget's card moves nothing on this one's accounts.
            var (ours, outside) = InBudgets(item.AccountId) ? (item.AccountId, end) : (end, item.AccountId);
            if (sharing.ResolveOutside(ours, null, day, outside).Funder is not null) return null;
            return InBudgets(item.AccountId) ? Mine(OfOutside(item.AccountId, end, null, day), amount) : Mine(OfOutside(end, item.AccountId, null, day), -amount);
        }

        if (own == other) return null;
        var (cents, otherId) = own ? (amount, item.OtherAccountId!.Value) : (-amount, item.AccountId);
        return OfTransfer(otherId, cents > 0, day) is { } counted ? (counted, cents) : null;

        static (Counted, long)? Mine(IEnumerable<(Counted Counted, Guid? Other, int Sign)> counts, long cents) =>
            counts.Where(c => c.Counted.Kind is not (LineKind.PaidBy or LineKind.PaidFor)).Select(c => ((Counted, long)?)(c.Counted, cents)).FirstOrDefault();
    }

    /// <summary>Whether the item's own account is the one this budget sees it on, and not the one at a transfer's other end.</summary>
    public bool SeesOwnAccount(RecurringItemEntity item) =>
        item.OtherAccountId is not { } other || IsOurs(item.AccountId) || (!IsOurs(other) && InBudgets(item.AccountId));

    /// <summary>The other budget a recurring transfer goes to or comes from; null when it isn't between two.</summary>
    public Guid? OtherBudgetOf(RecurringItemEntity item) =>
        item is { Kind: RecurringKind.Transfer, OtherAccountId: { } other } && budgetByAccount.TryGetValue(item.AccountId, out var one) && budgetByAccount.TryGetValue(other, out var two) && one != two
            ? one == budget.Id ? two : two == budget.Id ? one : null : null;

    /// <summary>Whether any budget spends an account's money.</summary>
    public bool InBudgets(Guid accountId) => budgetByAccount.ContainsKey(accountId);

    /// <summary>Whether a new envelope could have a category from a week on: one for spending that no envelope has then or later.</summary>
    public bool CanCoverCategory(Guid categoryId, DateOnly from) => categories.GetValueOrDefault(categoryId) == CategoryKind.Spending && byCategory[categoryId].All(e => e.ArchivedFrom <= from);

    /// <summary>The same for the transfers to an account: one outside the budgets.</summary>
    public bool CanCoverAccount(Guid accountId, DateOnly from) => !budgetByAccount.ContainsKey(accountId) && byAccount[accountId].All(e => e.ArchivedFrom <= from);

    /// <summary>Whether the budget spends an account's money.</summary>
    public bool IsOurs(Guid accountId) => budgetByAccount.TryGetValue(accountId, out var id) && id == budget.Id;

    /// <summary>What the recurring bills and transfers an envelope pays for come to a week, those that have ended left out.</summary>
    public long BillsWeekly(EnvelopeEntity envelope, IEnumerable<RecurringItemEntity> items, DateOnly today)
    {
        long total = 0;
        foreach (var item in items)
        {
            var schedule = item.Schedule;
            if (schedule.NextAfter(today.AddDays(-1)) is not { } next) continue;
            // As it counts while the envelope runs, even one that is still to start.
            if (OfItem(item, next, StartOf(envelope)) is not var (counted, cents) || counted.EnvelopeId != envelope.Id || cents >= 0) continue;
            total += BudgetCalendar.WeeklyEquivalent(-cents, schedule.PerYear, moneyOut: true);
        }

        return total;
    }

    /// <summary>In the envelope that runs then, otherwise in none.</summary>
    private Counted In(IEnumerable<EnvelopeEntity> covering, DateOnly date) =>
        covering.FirstOrDefault(e => date >= StartOf(e) && !(e.ArchivedFrom <= date)) is { } envelope ? new(LineKind.Envelope, envelope.Id) : new(LineKind.NoEnvelope);
}
