using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using AssumptionKey = Prospera.Contracts.V1.AssumptionKey;
using GrowthTerms = Prospera.Forecasting.GrowthTerms;

namespace Prospera.Server.Forecasts;

/// <summary>A run, with what it was made from.</summary>
/// <param name="LeftOut">The changes that couldn't be made, each with its reason.</param>
internal sealed record Ran(BuiltPlan Built, ForecastResult Result, IReadOnlyList<ScenarioChangeEntity> Changes, IReadOnlyList<LeftOut> LeftOut, PlanNames Names);

/// <summary>What everything a scenario can name is called now, by id.</summary>
/// <param name="Things">Accounts, recurring items, envelopes, and what changes add.</param>
internal sealed record PlanNames(IReadOnlyDictionary<Guid, string> Things, IReadOnlyDictionary<Guid, string> People)
{
    public static readonly PlanNames None = new(new Dictionary<Guid, string>(), new Dictionary<Guid, string>());

    public string? Of(Guid id) => Things.GetValueOrDefault(id) ?? People.GetValueOrDefault(id);

    /// <summary>What a change is about: its name now, or the one it had when it has gone. A person's id there stands for their everyday spending.</summary>
    public string? Subject(ScenarioChangeEntity change) => change.SubjectId is not { } id ? null
        : Things.GetValueOrDefault(id) ?? (People.GetValueOrDefault(id) is { } person ? $"{person}'s everyday spending" : change.SubjectName);
}

/// <summary>Runs forecasts, with and without scenarios. It only reads.</summary>
public sealed class ForecastRunner(ProsperaDbContext db, HouseholdClock clock, PlanBuilder plans)
{
    /// <summary>Notes what is wrong with a number of years, and gives the assumptions' own for zero.</summary>
    internal async Task<int> ReadYearsAsync(Fields read, int years, CancellationToken ct)
    {
        if (years == 0) years = await db.Assumptions.Select(a => (int?)a.Years).SingleOrDefaultAsync(ct) ?? new AssumptionsEntity().Years;
        if (years is not (1 or 5 or 10 or 30)) read.Wrong("years", "Choose 1, 5, 10 or 30 years.");
        return years;
    }

    /// <summary>The ids of scenarios to run together, in order.</summary>
    internal async Task<IReadOnlyList<Guid>> ReadScenariosAsync(Fields read, string field, IReadOnlyList<string> scenarios, CancellationToken ct)
    {
        var ids = scenarios.Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty).ToList();
        if (ids.Distinct().Count() != ids.Count) read.Wrong(field, "Choose each scenario once.");
        else if (ids.Count > 0 && await db.Scenarios.CountAsync(s => ids.Contains(s.Id), ct) != ids.Count) read.Wrong(field, "One of these scenarios doesn't exist.");
        return ids;
    }

    internal async Task<Ran> RunAsync(int years, IReadOnlyList<Guid> scenarios, CancellationToken ct) => (await RunAsync(years, [scenarios], ct))[0];

    /// <summary>Runs each combination of scenarios from the same plan.</summary>
    internal async Task<IReadOnlyList<Ran>> RunAsync(int years, IReadOnlyList<IReadOnlyList<Guid>> combinations, CancellationToken ct)
    {
        var built = await BuildAsync(years, ct);
        var wanted = combinations.SelectMany(c => c).Distinct().ToList();
        var changes = wanted.Count == 0 ? null : (await db.ScenarioChanges.AsNoTracking().Include(c => c.Owners).Where(c => wanted.Contains(c.ScenarioId)).ToListAsync(ct)).ToLookup(c => c.ScenarioId);
        var names = changes is null ? PlanNames.None : await NamesAsync(changes.SelectMany(c => c), ct);
        return [.. combinations.Select(c => Run(built, [.. c.SelectMany(id => changes![id].OrderBy(x => x.Position))], names))];
    }

    /// <summary>The baseline, then the same plan with changes that no scenario has.</summary>
    internal async Task<IReadOnlyList<Ran>> TryAsync(BuiltPlan built, IReadOnlyList<ScenarioChangeEntity> changes, CancellationToken ct) =>
        [Run(built, [], PlanNames.None), Run(built, changes, await NamesAsync(changes, ct))];

    internal Task<BuiltPlan> BuildAsync(int years, CancellationToken ct)
    {
        var start = clock.Today();
        var last = start.AddYears(years);
        return plans.BuildAsync(start, new(last.Year, last.Month, DateTime.DaysInMonth(last.Year, last.Month)), ct);
    }

    /// <summary>A plan with changes made to it. One whose owners have gone is left out too, which the engine can't know.</summary>
    internal static Applied Apply(Plan plan, IEnumerable<ScenarioChangeEntity> changes)
    {
        var order = plan.People.ToDictionary(p => p.Id, p => p.CreatedOrder);
        var (known, gone) = (new List<Forecasting.Change>(), new List<LeftOut>());
        foreach (var change in changes)
        {
            if (change.Owners.All(o => order.ContainsKey(o.PersonId))) known.Add(ChangeMapper.ToEngine(change, order));
            else gone.Add(new(change.Id, "One of its owners is no longer in the household."));
        }

        var applied = ScenarioApplier.Apply(plan, known);
        return applied with { LeftOut = [.. gone, .. applied.LeftOut] };
    }

    /// <summary>
    /// The same run as if no change had touched a loan's rate or repayments, to see what those alone do. Null when none does.
    /// </summary>
    internal static Ran? WithoutLoanChanges(Ran ran, Ran baseline)
    {
        var others = ran.Changes.Where(c => c.Kind is not (ChangeKind.SetRate or ChangeKind.ShiftRates or ChangeKind.SetRepayment or ChangeKind.SetRepaymentType or ChangeKind.Refinance)).ToList();
        return others.Count == ran.Changes.Count ? null : others.Count == 0 ? baseline : Run(ran.Built, others, ran.Names);
    }

    private static Ran Run(BuiltPlan built, IReadOnlyList<ScenarioChangeEntity> changes, PlanNames names)
    {
        var applied = Apply(built.Plan, changes);
        try
        {
            return new(built, Forecaster.Run(applied.Plan), changes, applied.LeftOut, names);
        }
        catch (ArgumentException)
        {
            // The plan was built to be whole, so this is the engine's refusal of amounts it can't count.
            throw RpcErrors.Precondition("These amounts grow too large to forecast. Check the balances, rates and recurring amounts, or look fewer years ahead.");
        }
    }

    internal async Task<PlanNames> NamesAsync(IEnumerable<ScenarioChangeEntity> changes, CancellationToken ct)
    {
        var names = await db.Accounts.Select(a => new { a.Id, a.Name }).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        foreach (var item in await db.RecurringItems.Select(i => new { i.Id, i.Name }).ToListAsync(ct)) names.TryAdd(item.Id, item.Name);
        foreach (var envelope in await db.Envelopes.Select(e => new { e.Id, e.Name }).ToListAsync(ct)) names.TryAdd(envelope.Id, envelope.Name);
        foreach (var change in changes.Where(c => c.Name is not null))
        {
            names.TryAdd(change.Id, change.Name!);
            names.TryAdd(ScenarioApplier.Part(change.Id, "bought"), change.Name!);
            names.TryAdd(ScenarioApplier.Part(change.Id, "loan"), $"{change.Name} loan");
        }

        return new(names, await db.People.Select(p => new { p.Id, p.DisplayName }).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct));
    }

    // What the contract shows.

    internal static RunForecastResponse ToMessage(Ran ran, Guid? person = null, bool byPerson = false)
    {
        var (built, view) = (ran.Built, new ForecastView(ran.Result, person));
        var shown = view.Accounts.Select(a => a.Id).ToHashSet();
        var leftOut = ran.LeftOut.ToDictionary(l => l.ChangeId, l => l.Reason);
        var settled = ran.Result.Events.Where(e => e.Source == SourceKind.TaxYear).ToDictionary(e => (e.SourceId, e.Date), e => e.AccountId);
        var lowest = view.LowestCash();
        // What was entered for a car or property that a change buys counts as entered too.
        var growth = new Dictionary<Guid, int>(built.EnteredGrowth);
        foreach (var bought in ran.Changes.Where(c => c.Kind is ChangeKind.BuyCar or ChangeKind.BuyProperty)) growth[ScenarioApplier.Part(bought.Id, "bought")] = bought.GrowthBp!.Value;
        var response = new RunForecastResponse
        {
            Start = built.Plan.Start.ToProto(),
            End = built.Plan.End.ToProto(),
            Accounts =
            {
                view.Accounts.Select(a => new ForecastAccount
                {
                    Id = a.Id.ToString(),
                    Name = a.Name,
                    Kind = built.Kinds.TryGetValue(a.Id, out var kind) ? kind : BoughtAs(a, view.Accounts),
                    ValuedOn = built.ValuedOn.TryGetValue(a.Id, out var on) ? on.ToProto() : null,
                    ChangeId = built.Kinds.ContainsKey(a.Id) ? "" : $"{a.ChangeId}",
                }),
            },
            Points = { view.Points() },
            TaxYears = { view.TaxYears.Select(y => ToMessage(y, settled.TryGetValue((y.PersonId, y.SettledOn), out var through) ? through : null)) },
            Warnings =
            {
                view.Warnings.Where(w => w.Kind != WarningKind.EnvelopeFreed).Select(w => new ForecastWarning
                {
                    // One the contract has no kind for yet is still shown, by its label.
                    Kind = Enum.TryParse<ForecastWarningKind>(w.Kind.ToString(), out var kind) ? kind : ForecastWarningKind.Unspecified,
                    Date = w.Date.ToProto(), AccountId = $"{w.AccountId}", Cents = w.Cents, Label = w.Label, OfCents = w.OfCents,
                    EventsFrom = view.DaysOf(w)?.From.ToProto(), EventsTo = view.DaysOf(w)?.To.ToProto(),
                }),
            },
            Gaps =
            {
                built.Gaps.Where(g => g.AccountId is not { } id || shown.Contains(id)).Select(g => new ForecastGap
                {
                    Kind = g.Kind, Name = g.Name, AccountId = $"{g.AccountId}", ItemId = $"{g.ItemId}", Message = g.Message, WeeklyCents = g.WeeklyCents,
                    HistoryFrom = g.Over?.From.ToProto(), HistoryTo = g.Over?.To.ToProto(), TransferSuggestions = g.TransferSuggestions,
                }),
                // Only a run knows when a loan is cleared.
                view.Warnings.Where(w => w.Kind == WarningKind.EnvelopeFreed).Select(w => new ForecastGap
                {
                    Kind = ForecastGapKind.EnvelopeFreed, Name = w.Label, AccountId = $"{w.AccountId}", WeeklyCents = w.Cents,
                    Message = PlanBuilder.Freed(w.Cents, $"{view.Accounts.Single(a => a.Id == w.AccountId).Name} is cleared", w.Date),
                }),
            },
            Assumptions = ForecastGrpcService.ToMessage(built.Assumptions),
            LeftOut =
            {
                ran.Changes.Where(c => leftOut.ContainsKey(c.Id)).Select(c => new ForecastLeftOut
                {
                    ScenarioId = c.ScenarioId.ToString(), ChangeId = c.Id.ToString(), Summary = ChangeMapper.Summary(c, ran.Names), Reason = leftOut[c.Id],
                }),
            },
            ReplacedGrowthRates =
            {
                ran.Result.Plan.Accounts.Where(a => shown.Contains(a.Id) && a.Terms is GrowthTerms g && growth.TryGetValue(a.Id, out var entered) && entered != g.YearlyRateBp)
                    .Select(a => new ReplacedGrowthRate { AccountId = a.Id.ToString(), Name = a.Name, EnteredBp = growth[a.Id], UsedBp = ((GrowthTerms)a.Terms!).YearlyRateBp }),
            },
            Spending =
            {
                ran.Result.Spending.Where(s => ran.Result.Plan.Spending.Any(l => l.Id == s.Id && shown.Contains(l.Account)))
                    .Select(s => new ForecastSpending { Id = s.Id.ToString(), Name = s.Name, WeeklyCents = s.WeeklyCents, IntoAccountsCents = s.IntoAccountsCents, WholeCents = s.WholeCents }),
            },
            LowestCashCents = lowest?.Cents ?? 0,
            LowestCashOn = lowest?.On.ToProto(),
        };
        if (byPerson)
        {
            response.People.Add(ran.Result.Plan.People.OrderBy(p => p.CreatedOrder)
                .Select(p => new ForecastPart { PersonId = p.Id.ToString(), Points = { new ForecastView(ran.Result, p.Id, everyAccount: true).Points() } }));
        }

        foreach (var change in ran.Changes.Where(c => c.Kind == ChangeKind.SetAssumption && !leftOut.ContainsKey(c.Id)))
        {
            Assume(response.Assumptions, change.Assumption!.Value, change.ValueBp!.Value);
            if (!response.ChangedAssumptions.Contains(change.Assumption.Value)) response.ChangedAssumptions.Add(change.Assumption.Value);
        }

        return response;
    }

    /// <summary>What a scenario bought: the car or property, or the loan for it.</summary>
    private static AccountKind BoughtAs(PlanAccount account, IReadOnlyList<PlanAccount> all) => account.Type switch
    {
        AccountType.Property => AccountKind.Property,
        AccountType.Vehicle => AccountKind.Vehicle,
        _ => all.Any(a => a.Type == AccountType.Vehicle && a.ChangeId == account.ChangeId) ? AccountKind.CarLoan : AccountKind.Mortgage,
    };

    private static void Assume(Contracts.V1.Assumptions assumptions, AssumptionKey key, int bp)
    {
        switch (key)
        {
            case AssumptionKey.Inflation: assumptions.InflationBp = bp; break;
            case AssumptionKey.WageGrowth: assumptions.WageGrowthBp = bp; break;
            case AssumptionKey.PropertyGrowth: assumptions.PropertyGrowthBp = bp; break;
            case AssumptionKey.SharesGrowth: assumptions.SharesGrowthBp = bp; break;
            case AssumptionKey.SuperGrowth: assumptions.SuperGrowthBp = bp; break;
            default: assumptions.VehicleGrowthBp = bp; break;
        }
    }

    private static ForecastTaxYear ToMessage(TaxYearResult year, Guid? settledThrough) => new()
    {
        PersonId = year.PersonId.ToString(),
        EndsIn = year.EndsIn,
        Lines = { year.Lines.Select(l => new ForecastTaxLine { Kind = Enum.Parse<ForecastTaxLineKind>(l.Kind.ToString()), Cents = l.Cents, Label = l.Label }) },
        TaxableCents = year.Assessment.TaxableCents,
        Components = { year.Assessment.Components.Select(c => new ForecastTaxComponent { Name = c.Name, Cents = c.Cents }) },
        PayableCents = year.Assessment.PayableCents,
        WithheldCents = year.WithheldCents,
        SettledCents = year.SettledCents,
        SettledOn = year.SettledOn.ToProto(),
        SettledAccountId = $"{settledThrough}",
        PartEstimated = year.PartEstimated,
        Assumed = year.Assumed,
        AssumedSinceJuly = { year.AssumedSinceJuly ?? [] },
    };
}
