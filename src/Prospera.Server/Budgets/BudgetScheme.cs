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
/// <param name="budgetByAccount">The budget each budget account is in. An account that isn't here is outside them all.</param>
/// <param name="envelopes">The budget's envelopes, archived ones too, with everything they have.</param>
/// <param name="categories">Every category's kind.</param>
public sealed class BudgetScheme(
    BudgetEntity budget, IReadOnlyDictionary<Guid, Guid> budgetByAccount, IReadOnlyList<EnvelopeEntity> envelopes, IReadOnlyDictionary<Guid, CategoryKind> categories)
{
    // Several may have had the same one, though no two in the same week.
    private readonly ILookup<Guid, EnvelopeEntity> byCategory = envelopes.SelectMany(e => e.Categories.Select(c => (c.CategoryId, Envelope: e))).ToLookup(c => c.CategoryId, c => c.Envelope);
    private readonly ILookup<Guid, EnvelopeEntity> byAccount = envelopes.SelectMany(e => e.Accounts.Select(a => (a.AccountId, Envelope: e))).ToLookup(a => a.AccountId, a => a.Envelope);

    public BudgetEntity Budget => budget;

    /// <summary>The same budget if other accounts were in the budgets.</summary>
    public BudgetScheme With(IReadOnlyDictionary<Guid, Guid> accounts) => new(budget, accounts, Envelopes, categories);

    /// <summary>By position, then name.</summary>
    public IReadOnlyList<EnvelopeEntity> Envelopes { get; } =
        [.. envelopes.OrderBy(e => e.Position).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id)];

    /// <summary>The accounts whose money this budget spends.</summary>
    public IReadOnlyList<Guid> AccountIds { get; } = [.. budgetByAccount.Where(a => a.Value == budget.Id).Select(a => a.Key)];

    /// <summary>The first day an envelope counts: its own start, or the budget's when that is later.</summary>
    public DateOnly StartOf(EnvelopeEntity envelope) => envelope.StartWeek > budget.StartWeek ? envelope.StartWeek : budget.StartWeek;

    /// <summary>The Mondays on which what something counts as may change.</summary>
    public IEnumerable<DateOnly> Turns =>
        Envelopes.SelectMany(e => new[] { StartOf(e), e.ArchivedFrom ?? budget.StartWeek }).Append(budget.StartWeek).Where(d => d >= budget.StartWeek).Distinct();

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

    /// <summary>What anything but a transfer counts as.</summary>
    public Counted OfCategory(Guid? categoryId, DateOnly date) => categoryId is not { } id ? new(LineKind.Unsorted)
        : categories.GetValueOrDefault(id) == CategoryKind.Income ? new(LineKind.Income)
        : In(byCategory[id], date);

    /// <summary>
    /// What a recurring item comes to in this budget, from its accounts' side, on a date it is due. Null when it isn't on one of
    /// them, or only moves money between them.
    /// </summary>
    /// <param name="countedOn">The date to go by for what it counts as, when that isn't the date it is due.</param>
    public (Counted Counted, long Cents)? OfItem(RecurringItemEntity item, DateOnly due, DateOnly? countedOn = null)
    {
        var (amount, day) = (item.AmountOn(due).AmountCents, countedOn ?? due);
        var (own, other) = (IsOurs(item.AccountId), item.OtherAccountId is { } id && IsOurs(id));
        if (item.Kind != RecurringKind.Transfer) return own ? (OfCategory(item.CategoryId, day), amount) : null;
        if (own == other) return null;
        var (cents, otherId) = own ? (amount, item.OtherAccountId!.Value) : (-amount, item.AccountId);
        return OfTransfer(otherId, cents > 0, day) is { } counted ? (counted, cents) : null;
    }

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
