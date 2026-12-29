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

/// <summary>A plan, and the combinations of changes to run it with: all that is needed from the database.</summary>
internal sealed record ReadyToRun(BuiltPlan Built, IReadOnlyList<IReadOnlyList<ScenarioChangeEntity>> Combinations, PlanNames Names);

/// <summary>Runs forecasts, with and without scenarios. It only reads.</summary>
public sealed class ForecastRunner(ProsperaDbContext db, HouseholdClock clock, PlanBuilder plans, HouseholdReading reading, SideBySide sides, HomeChoices home)
{
    /// <summary>Notes what is wrong with a number of years, and gives the assumptions' own for zero.</summary>
    internal async Task<int> ReadYearsAsync(Fields read, int years, CancellationToken ct)
    {
        // One that was chosen while it was offered stays.
        if (years == 0) return await db.Assumptions.Select(a => (int?)a.Years).SingleOrDefaultAsync(ct) ?? new AssumptionsEntity().Years;
        var offered = Horizons.Offered(home);
        if (years != Horizons.Longest && !offered.Contains(years)) read.Wrong("years", $"Choose {Horizons.Words(offered)}.");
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

    internal async Task<Ran> RunAsync(int years, IReadOnlyList<Guid> scenarios, CancellationToken ct)
    {
        var ready = await ReadAsync(years, [scenarios], ct);
        return await sides.RunAsync(() => Run(ready, 0));
    }

    /// <summary>Reads what it takes to run each combination of scenarios from the same plan.</summary>
    internal async Task<ReadyToRun> ReadAsync(int years, IReadOnlyList<IReadOnlyList<Guid>> combinations, CancellationToken ct)
    {
        var built = await BuildAsync(years, ct);
        var wanted = combinations.SelectMany(c => c).Distinct().ToList();
        if (wanted.Count == 0) return new(built, [.. combinations.Select(_ => Array.Empty<ScenarioChangeEntity>())], PlanNames.None);
        var changes = (await db.ScenarioChanges.AsNoTracking().Include(c => c.Owners).Where(c => wanted.Contains(c.ScenarioId)).ToListAsync(ct)).ToLookup(c => c.ScenarioId);
        return new(built, [.. combinations.Select(c => c.SelectMany(id => changes[id].OrderBy(x => x.Position)).ToList())], await NamesAsync(changes.SelectMany(c => c), ct));
    }

    /// <summary>Runs one of the combinations. Several can run at once: a run changes nothing it is given.</summary>
    internal static Ran Run(ReadyToRun ready, int at) => Run(ready.Built, ready.Combinations[at], ready.Names);

    /// <summary>About what a plan takes in memory, which is little.</summary>
    private const long PlanBytes = 1_000_000;

    internal async Task<BuiltPlan> BuildAsync(int years, CancellationToken ct)
    {
        var start = clock.Today();
        var last = start.AddYears(years);
        var built = await reading.ShareAsync(("plan", start), () => plans.BuildAsync(start, ct), PlanBytes);
        return built.Until(new(last.Year, last.Month, DateTime.DaysInMonth(last.Year, last.Month)));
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
    internal static async Task<Ran?> WithoutLoanChangesAsync(SideBySide sides, ReadyToRun ready, int at, Task<Ran> baseline)
    {
        var changes = ready.Combinations[at];
        var others = changes.Where(c => c.Kind is not (ChangeKind.SetRate or ChangeKind.ShiftRates or ChangeKind.SetRepayment or ChangeKind.SetRepaymentType or ChangeKind.Refinance)).ToList();
        if (others.Count == changes.Count) return null;
        return others.Count == 0 ? await baseline : await sides.RunAsync(() => Run(ready.Built, others, ready.Names));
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

    private static HindsightWay ToMessage(JudgedStep step) => new()
    {
        Kind = step.Step switch
        {
            Signals.Step.PlainAverage => HindsightKind.PlainAverage,
            Signals.Step.Recent => HindsightKind.SeldomAndLarge,
            _ => HindsightKind.UsualSizes,
        },
        Used = step.IsUsed, Since = step.Since?.ToProto(), WeeklyOffCents = step.WeeklyOffCents,
    };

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
                view.Warnings.Where(w => w.Kind != WarningKind.EnvelopeFreed).Select(w => (Of: w, Days: view.DaysOf(w))).Select(w => new ForecastWarning
                {
                    // One the contract has no kind for yet is still shown, by its label.
                    Kind = Enum.TryParse<ForecastWarningKind>(w.Of.Kind.ToString(), out var kind) ? kind : ForecastWarningKind.Unspecified,
                    Date = w.Of.Date.ToProto(), AccountId = $"{w.Of.AccountId}", Cents = w.Of.Cents, Label = w.Of.Label, OfCents = w.Of.OfCents,
                    EventsFrom = w.Days?.From.ToProto(), EventsTo = w.Days?.To.ToProto(),
                }),
            },
            Gaps =
            {
                built.Gaps.Where(g => g.AccountId is not { } id || shown.Contains(id)).Select(g => new ForecastGap
                {
                    Kind = g.Kind, Name = g.Name, AccountId = $"{g.AccountId}", ItemId = $"{g.ItemId}", Message = g.Message, WeeklyCents = g.WeeklyCents,
                    HistoryFrom = g.Over?.From.ToProto(), HistoryTo = g.Over?.To.ToProto(), TransferSuggestions = g.TransferSuggestions, DaysFilled = g.DaysFilled, FilledCents = g.FilledCents, LatestTransactionId = $"{g.LatestId}",
                    OneOffs = { g.OneOffs.Select(ToMessage) }, Unsure = { g.Unsure.Select(ToMessage) },
                }),
                // Only a run knows when a loan is cleared.
                view.Warnings.Where(w => w.Kind == WarningKind.EnvelopeFreed).Select(w => new ForecastGap
                {
                    Kind = ForecastGapKind.EnvelopeFreed, Name = w.Label, AccountId = $"{w.AccountId}", WeeklyCents = w.Cents,
                    Message = built.IsForAssistant ? "" : PlanBuilder.Freed(w.Cents, $"{view.Accounts.Single(a => a.Id == w.AccountId).Name} is cleared", w.Date),
                }),
            },
            Assumptions = ForecastGrpcService.ToMessage(built.Assumptions),
            LeftOut =
            {
                ran.Changes.Where(c => leftOut.ContainsKey(c.Id)).Select(c => new ForecastLeftOut
                {
                    ScenarioId = c.ScenarioId.ToString(), ChangeId = c.Id.ToString(), Summary = built.IsForAssistant ? "" : ChangeMapper.Summary(c, ran.Names), Reason = built.IsForAssistant ? "" : leftOut[c.Id],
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
            Answered =
            {
                (built.Answered ?? []).Where(a => person is null).Select(a => new ForecastAnswered
                {
                    TransactionId = a.Id.ToString(), Date = a.On.ToProto(), Cents = a.Cents, MoneyIn = a.IsMoneyIn, Category = a.Category, FromAccountId = $"{a.From}", ToAccountId = $"{a.To}",
                    Kind = Transactions.TransactionGrpcService.ToProto(a.Said), Version = a.Version, WeeklyCents = a.WeeklyCents, OtherAnswered = a.IsOtherAnswered,
                }),
            },
            LowestCashCents = lowest?.Cents ?? 0,
            LowestCashOn = lowest?.On.ToProto(),
            // It is of the household's averages together, and nothing says what a person's part of it is.
            Hindsight = person is null && built.Judged is { } judged ? new() { Days = judged.Days, Ways = { judged.Steps.Select(ToMessage) } } : null,
        };
        if (person is null && ran.Changes.Count == 0 && !built.IsForAssistant)
        {
            response.AtHand.Add(AtHand(built, response));
            response.LikelyWaits = built.Likely?.Waits ?? LikelyRangeWait.Unspecified;
            response.LikelyWaitsFor.Add(built.Likely?.For ?? []);
            response.LikelyIf.Add((built.Likely?.If ?? []).Select(a => new LikelyRangeCondition { AccountId = $"{a.Id}", AccountName = a.Name, LatestTransaction = a.Latest.ToProto(), IsReplaced = a.IsReplaced }));
        }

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

    /// <summary>Whether what an account holds, or a card owes, is in the money at hand.</summary>
    internal static bool IsAtHand(AccountKind kind) => kind.HoldsCash() || kind == AccountKind.CreditCard;

    /// <summary>Up to the last of twelve whole months, as the money in and out of each is shown: the rest of this month isn't one, unless it begins today.</summary>
    private static IEnumerable<ForecastAtHand> AtHand(BuiltPlan built, RunForecastResponse run)
    {
        List<int> its = [.. run.Accounts.Index().Where(a => IsAtHand(a.Item.Kind)).Select(a => a.Index)];
        if (its.Count == 0) yield break;
        foreach (var point in run.Points.Take((run.Start.Day == 1 ? 1 : 2) + 12))
        {
            var one = new ForecastAtHand { Date = point.Date, Cents = its.Sum(i => point.BalancesCents[i]) };
            if (built.Likely?.On(Web.DayText.ToDay(point.Date), one.Cents) is var (low, high)) (one.LowCents, one.HighCents) = (low, high);
            yield return one;
        }
    }

    private static ForecastOneOff ToMessage(LargeOnce one) =>
        new() { Date = one.On.ToProto(), Cents = one.Cents, Category = one.Category, Unusual = one.Why == Signals.LeftOutFor.UnusualForItsFlow, TransactionId = one.Id.ToString() };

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
