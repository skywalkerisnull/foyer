using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Prospera.Server.Forecasts;

namespace Prospera.Server.Data;

/// <summary>
/// Whose records an AI assistant is answered from (ADR-0006): those of the person it asks for, and of everyone else who has agreed too. Two that are equal see the same, so what is remembered is kept
/// apart by it.
/// </summary>
/// <param name="asker">Whose assistant it is. They have agreed themselves.</param>
/// <param name="agreed">Everyone who has agreed, the asker too.</param>
internal sealed class Sight(Guid asker, IEnumerable<Guid> agreed) : IEquatable<Sight>
{
    public Guid Asker { get; } = asker;

    public IReadOnlyList<Guid> People { get; } = [.. agreed.Append(asker).Distinct().Order()];

    /// <summary>An account is seen by whoever owns part of it, and by everyone when all its owners have agreed.</summary>
    public bool Sees(IReadOnlyCollection<Guid> owners) => owners.Contains(Asker) || (owners.Count > 0 && owners.All(People.Contains));

    public bool Equals(Sight? other) => other is not null && Asker == other.Asker && People.SequenceEqual(other.People);

    public override bool Equals(object? obj) => Equals(obj as Sight);

    public override int GetHashCode() => People.Aggregate(Asker.GetHashCode(), HashCode.Combine);

    /// <summary>Who has agreed, as the API says with each answer to an assistant, so that the tool can tell when it has changed before the answer leaves.</summary>
    public override string ToString() => string.Join(',', People);
}

/// <summary>The records that a <see cref="Sight"/> has, by id. Nothing until they are read.</summary>
internal sealed record SeenRecords(
    IReadOnlyList<Guid> People, IReadOnlyList<Guid> Accounts, IReadOnlyList<Guid> Budgets, IReadOnlyList<Guid> Envelopes, IReadOnlyList<Guid> Items, IReadOnlyList<Guid> Scenarios,
    IReadOnlyList<Guid> Changes, IReadOnlyList<Guid> Reports)
{
    public static readonly SeenRecords None = new([], [], [], [], [], [], [], []);
}

/// <summary>
/// The one place where what an assistant is answered from is narrowed to a <see cref="Sight"/>. A narrowed context has a model of its own, in which every table has a filter, so whatever reads through it
/// finds other people's records as little as if they didn't exist: not in a list, a total or a search, and not by their id. People's own requests use the model without any.
/// A table that isn't named here has no rows for an assistant.
/// </summary>
public sealed partial class ProsperaDbContext
{
    /// <summary>The filters' name, so that leaving them out leaves the home's on.</summary>
    internal const string OfSight = "sight";

    private Sight? sight;
    private bool isUsed;

    /// <summary>Whose records this reads; null for everyone's, as people do.</summary>
    internal Sight? Sight => sight;

    internal bool IsNarrowed => sight is not null;

    /// <summary>What it sees while it is narrowed. The filters go by these.</summary>
    internal SeenRecords Seen { get; private set; } = SeenRecords.None;

    /// <summary>The people whose own figures it may give. Everyone's names can be read, since joint accounts say who owns them.</summary>
    internal IQueryable<PersonEntity> SeenPeople => IsNarrowed ? People.Where(p => Seen.People.Contains(p.Id)) : People;

    /// <summary>
    /// Narrows it, before anything has used it. It then sees nothing of anybody's until <see cref="ReadSeenAsync"/>.
    /// </summary>
    internal void Narrow(Sight to)
    {
        if (isUsed) throw new InvalidOperationException("This context has been used already, so it can't be narrowed any more.");
        sight = to;
    }

    /// <summary>Finds which records it sees. In the caller's transaction when there is one, so that they are those of the same moment.</summary>
    internal async Task ReadSeenAsync(CancellationToken ct)
    {
        if (sight is not { } to) throw new InvalidOperationException("Only a narrowed context has a part that it sees.");
        var accounts = (await AccountShares().Select(s => new { s.AccountId, s.PersonId }).ToListAsync(ct)).GroupBy(s => s.AccountId, s => s.PersonId).Where(a => to.Sees([.. a])).Select(a => a.Key).ToList();
        var people = to.People;
        var budgets = await Budgets.IgnoreQueryFilters([OfSight]).Where(b => b.PersonId == null || people.Contains(b.PersonId.Value)).Select(b => b.Id).ToListAsync(ct);
        var envelopes = await Envelopes.IgnoreQueryFilters([OfSight]).Where(e => budgets.Contains(e.BudgetId)).Select(e => e.Id).ToListAsync(ct);
        // One end that isn't seen, or a person, would tell what the other is.
        var items = await RecurringItems.IgnoreQueryFilters([OfSight]).Where(i => accounts.Contains(i.AccountId) && (i.OtherAccountId == null || accounts.Contains(i.OtherAccountId.Value)) && (i.PersonId == null || people.Contains(i.PersonId.Value)))
            .Select(i => i.Id).ToListAsync(ct);
        var reports = await ShareReports.IgnoreQueryFilters([OfSight]).Where(r => r.AccountId != null && accounts.Contains(r.AccountId.Value)).Select(r => r.Id).ToListAsync(ct);
        var scenarios = await Scenarios.IgnoreQueryFilters([OfSight]).AsNoTracking().Include(s => s.Changes).ThenInclude(c => c.Owners).AsSplitQuery().Where(s => s.CreatedBy == null || people.Contains(s.CreatedBy.Value)).ToListAsync(ct);
        if (await People.AnyAsync(p => !people.Contains(p.Id), ct))
        {
            var known = Known(accounts, items, envelopes, budgets);
            scenarios.RemoveAll(s => !IsSeen(s, [.. people], [.. accounts], known));
        }

        Seen = new(people, accounts, budgets, envelopes, items, [.. scenarios.Select(s => s.Id)], [.. scenarios.SelectMany(s => s.Changes).Select(c => c.Id)], reports);

        IQueryable<AccountShareEntity> AccountShares() => Set<AccountShareEntity>().IgnoreQueryFilters([OfSight]);
    }

    /// <summary>Everything a what-if's change can be about: a record, or a flow that a forecast makes of what moved between two accounts, or to a loan.</summary>
    private static HashSet<Guid> Known(IReadOnlyList<Guid> accounts, IReadOnlyList<Guid> items, IReadOnlyList<Guid> envelopes, IReadOnlyList<Guid> budgets) =>
        [.. accounts, .. items, .. envelopes, .. budgets, .. accounts.Concat(items).SelectMany(one => accounts.Select(two => PlanBuilder.Between(one, two)))];

    /// <summary>
    /// Whether a what-if is only about what is seen. One about something that can't be found is left out as well: it may have been someone's who hasn't agreed, and it says what that was called.
    /// </summary>
    internal static bool IsSeen(ScenarioEntity scenario, HashSet<Guid> people, HashSet<Guid> accounts, HashSet<Guid> known)
    {
        var added = scenario.Changes.SelectMany(c => ScenarioParts(c.Id)).ToHashSet();
        return scenario.Changes.All(c => (c.SubjectId is not { } subject || known.Contains(subject) || added.Contains(subject)) && (c.PersonId is not { } earner || people.Contains(earner)) && c.Owners.All(o => people.Contains(o.PersonId))
            && new[] { c.FromAccountId, c.ToAccountId, c.PaidFromAccountId, c.SuperAccountId }.All(a => a is not { } id || accounts.Contains(id) || added.Contains(id)));

        static IEnumerable<Guid> ScenarioParts(Guid change) => Forecasting.ScenarioApplier.Parts.Select(p => Forecasting.ScenarioApplier.Part(change, p)).Append(change);
    }

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        isUsed = true;
        options.ReplaceService<IModelCacheKeyFactory, ModelBySight>();
    }

    /// <summary>The household's own, which says nothing of one person: settings, categories, what a share is called and did, and who there is.</summary>
    internal static readonly IReadOnlySet<Type> Everyones = new HashSet<Type>
    {
        typeof(PersonEntity), typeof(CategoryEntity), typeof(SecurityEntity), typeof(SecurityPastCodeEntity), typeof(SecuritySplitEntity), typeof(AssumptionsEntity), typeof(WeekChangeEntity),
    };

    private void Narrow(ModelBuilder model)
    {
        See<AccountEntity>(a => Seen.Accounts.Contains(a.Id));
        See<AccountShareEntity>(s => Seen.Accounts.Contains(s.AccountId));
        See<RecordedValueEntity>(v => Seen.Accounts.Contains(v.AccountId));
        See<AccountTermsEntity>(t => Seen.Accounts.Contains(t.AccountId));
        See<AccountRateStepEntity>(s => Seen.Accounts.Contains(s.AccountId));
        See<AccountOffsetEntity>(o => Seen.Accounts.Contains(o.LoanId) && Seen.Accounts.Contains(o.OffsetId));
        // Only for how far its records go.
        See<FeedAccountEntity>(f => f.AccountId != null && Seen.Accounts.Contains(f.AccountId.Value));

        See<TransactionEntity>(t => Seen.Accounts.Contains(t.AccountId));
        See<TransactionSplitEntity>(s => Set<TransactionEntity>().Any(t => t.Id == s.TransactionId && Seen.Accounts.Contains(t.AccountId)));
        See<PaymentAnswerEntity>(a => Set<TransactionEntity>().Any(t => t.Id == a.TransactionId && Seen.Accounts.Contains(t.AccountId)));
        See<CategoryRuleEntity>(r => r.AccountId == null || Seen.Accounts.Contains(r.AccountId.Value));

        See<RecurringItemEntity>(i => Seen.Items.Contains(i.Id));
        See<RecurringAmountEntity>(a => Seen.Items.Contains(a.ItemId));
        See<RecurringExceptionEntity>(x => Seen.Items.Contains(x.ItemId));
        See<PayDetailEntity>(p => Seen.Items.Contains(p.RecurringItemId));
        See<RentalDetailEntity>(r => Seen.Accounts.Contains(r.PropertyAccountId));
        See<RentalFlowEntity>(f => Seen.Accounts.Contains(f.PropertyAccountId) && Seen.Items.Contains(f.RecurringItemId));
        See<PersonTaxEntity>(p => Seen.People.Contains(p.PersonId));

        See<BudgetEntity>(b => Seen.Budgets.Contains(b.Id));
        See<OwedOpeningEntity>(o => Seen.Budgets.Contains(o.DebtorId) && Seen.Budgets.Contains(o.CreditorId));
        See<BudgetAccountEntity>(a => Seen.Accounts.Contains(a.AccountId));
        See<EnvelopeEntity>(e => Seen.Envelopes.Contains(e.Id));
        See<EnvelopeAmountEntity>(a => Seen.Envelopes.Contains(a.EnvelopeId));
        See<EnvelopeCategoryEntity>(c => Seen.Envelopes.Contains(c.EnvelopeId));
        See<EnvelopeAccountEntity>(a => Seen.Envelopes.Contains(a.EnvelopeId) && Seen.Accounts.Contains(a.AccountId));
        See<EnvelopeMoveEntity>(m => Seen.Budgets.Contains(m.BudgetId));
        See<GoalEntity>(g => (g.AccountId == null || Seen.Accounts.Contains(g.AccountId.Value)) && (g.EnvelopeId == null || Seen.Envelopes.Contains(g.EnvelopeId.Value)));

        // Units that came from an account that isn't seen are in the one that is.
        See<HoldingEntryEntity>(e => Seen.Accounts.Contains(e.AccountId) || (e.OtherAccountId != null && Seen.Accounts.Contains(e.OtherAccountId.Value)));
        See<SecurityPriceEntity>(p => p.ShareReportId == null || Seen.Reports.Contains(p.ShareReportId.Value));

        See<ScenarioEntity>(s => Seen.Scenarios.Contains(s.Id));
        See<ScenarioChangeEntity>(c => Seen.Scenarios.Contains(c.ScenarioId));
        See<ScenarioChangeOwnerEntity>(o => Seen.Changes.Contains(o.ChangeId));

        foreach (var type in model.Model.GetEntityTypes().Where(t => !t.IsOwned() && t.GetDeclaredQueryFilters().Count == 0 && !Everyones.Contains(t.ClrType)).Select(t => t.ClrType).ToList())
        {
            model.Entity(type).HasQueryFilter(OfSight, Expression.Lambda(Expression.Constant(false), Expression.Parameter(type)));
        }

        void See<T>(Expression<Func<T, bool>> filter) where T : class => model.Entity<T>().HasQueryFilter(OfSight, filter);
    }

    /// <summary>One model for people and one for assistants.</summary>
    private sealed class ModelBySight : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), designTime, ((ProsperaDbContext)context).IsNarrowed);
    }
}
