using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Goals;
using Prospera.Server.Infrastructure;
using ScenarioSummary = Prospera.Contracts.V1.ScenarioSummary;

namespace Prospera.Server.Forecasts;

/// <summary>What-if scenarios, and how they compare.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class ScenarioGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, ForecastRunner runner, HouseholdMemory memory, SideBySide sides) : ScenarioService.ScenarioServiceBase
{
    private const int CombinationsMax = 3;
    private const int TriedMax = 20;
    private const string NoPay = "An assistant can't look at a change to someone's pay, to how wages rise or to taxed income: its forecast has no pay before tax and no tax. Look at it in Prospera.";

    [AssistantMayRead]
    public override async Task<ListScenariosResponse> ListScenarios(ListScenariosRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var scenarios = await db.Scenarios.AsNoTracking().Include(s => s.Changes).ThenInclude(c => c.Owners).AsSplitQuery().ToListAsync(ct);
        var names = await runner.NamesAsync(scenarios.SelectMany(s => s.Changes), ct);
        return new() { Scenarios = { scenarios.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id).Select(s => IsAssistant(context) ? ForAssistant(ToMessage(s, names)) : ToMessage(s, names)) } };
    }

    public override async Task<GetScenarioResponse> GetScenario(GetScenarioRequest request, ServerCallContext context) =>
        new() { Scenario = await ReadAsync(RpcErrors.ParseId("id", request.Id), context.CancellationToken) };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreateScenarioResponse> CreateScenario(CreateScenarioRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var (name, note) = (ReadName(read, request.Name), ReadNote(read, request.Note));
        read.ThrowIfInvalid();
        var author = await current.RequireAsync(ct);
        var scenario = new ScenarioEntity { Id = Guid.CreateVersion7(), Name = name, Note = note, CreatedBy = author.Id };
        db.Scenarios.Add(scenario);
        changes.Record(RecordTypes.Scenario, scenario.Id, "created", FieldChange.Between([], Describe(scenario)));
        await db.SaveChangesAsync(ct);
        return new() { Scenario = await ReadAsync(scenario.Id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateScenarioResponse> UpdateScenario(UpdateScenarioRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var (name, note) = (ReadName(read, request.Name), ReadNote(read, request.Note));
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockAsync(id!.Value, ct);
        if (scenario.Version != request.Version) throw RpcErrors.Stale();
        var before = Describe(scenario);
        (scenario.Name, scenario.Note) = (name, note);
        var fields = FieldChange.Between(before, Describe(scenario));
        if (fields.Count > 0) changes.Record(RecordTypes.Scenario, scenario.Id, "changed", [new("scenario", before[0].Value, before[0].Value), .. fields]);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Scenario = await ReadAsync(scenario.Id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteScenarioResponse> DeleteScenario(DeleteScenarioRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockAsync(id, ct);
        changes.Record(RecordTypes.Scenario, id, "deleted", FieldChange.Between(Describe(scenario), []));
        db.Scenarios.Remove(scenario);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CopyScenarioResponse> CopyScenario(CopyScenarioRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var name = read.Line("name", request.Name, ScenarioEntity.NameMax);
        read.ThrowIfInvalid();
        var author = await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var from = await LockAsync(id!.Value, ct);
        var suggested = $"Copy of {from.Name}";
        if (name.Length == 0) name = suggested.Length > ScenarioEntity.NameMax ? suggested[..ScenarioEntity.NameMax].TrimEnd() : suggested;
        var copy = new ScenarioEntity { Id = Guid.CreateVersion7(), Name = name, Note = from.Note, CreatedBy = author.Id };

        // A change may name what an earlier one added. In the copy it names what the copy's own one adds.
        var added = new Dictionary<Guid, Guid>();
        foreach (var change in from.Changes)
        {
            var newId = Guid.CreateVersion7();
            added[change.Id] = newId;
            foreach (var part in ScenarioApplier.Parts) added[ScenarioApplier.Part(change.Id, part)] = ScenarioApplier.Part(newId, part);
        }

        foreach (var change in from.Changes.OrderBy(c => c.Position))
        {
            var entry = db.Entry(change);
            var twin = (ScenarioChangeEntity)entry.CurrentValues.ToObject();
            (twin.Id, twin.ScenarioId) = (added[change.Id], copy.Id);
            (twin.SubjectId, twin.FromAccountId, twin.ToAccountId) = (Own(change.SubjectId), Own(change.FromAccountId), Own(change.ToAccountId));
            (twin.PaidFromAccountId, twin.SuperAccountId) = (Own(change.PaidFromAccountId), Own(change.SuperAccountId));
            twin.Owners = [.. change.Owners.Select(o => new ScenarioChangeOwnerEntity { ChangeId = twin.Id, PersonId = o.PersonId, BasisPoints = o.BasisPoints })];
            copy.Changes.Add(twin);
        }

        db.Scenarios.Add(copy);
        changes.Record(RecordTypes.Scenario, copy.Id, "copied", [new("name", null, copy.Name), new("copied_from", null, from.Name)]);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Scenario = await ReadAsync(copy.Id, ct) };

        Guid? Own(Guid? named) => named is { } given && added.TryGetValue(given, out var own) ? own : named;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<AddChangeResponse> AddChange(AddChangeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("scenario_id", request.ScenarioId);
        if (ChangeMapper.KindOf(request.Change) is not { } kind) throw RpcErrors.Invalid("change", "Choose what to change.");
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockAsync(id, ct);
        if (scenario.Changes.Count >= ScenarioEntity.ChangesMax) throw RpcErrors.Precondition($"A scenario can have at most {ScenarioEntity.ChangesMax} changes.");
        var change = new ScenarioChangeEntity { Id = Guid.CreateVersion7(), ScenarioId = id, Kind = kind, Position = scenario.Changes.Count + 1 };
        await ReadChangeAsync(request.Change, change, scenario, ct);
        db.ScenarioChanges.Add(change);
        var names = await runner.NamesAsync(scenario.Changes, ct);
        Record("change_added", scenario, change, names, FieldChange.Between([], ChangeMapper.Describe(change, names)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Scenario = await ReadAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateChangeResponse> UpdateChange(UpdateChangeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (id, changeId) = (RpcErrors.ParseId("scenario_id", request.ScenarioId), RpcErrors.ParseId("id", request.Id));
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockAsync(id, ct);
        var change = Find(scenario, changeId);
        if (change.Version != (request.Change?.Version ?? 0)) throw RpcErrors.Stale();
        var names = await runner.NamesAsync(scenario.Changes, ct);
        var before = ChangeMapper.Describe(change, names);
        await ReadChangeAsync(request.Change!, change, scenario, ct);
        names = await runner.NamesAsync(scenario.Changes, ct);
        var fields = FieldChange.Between(before, ChangeMapper.Describe(change, names));
        if (fields.Count > 0)
        {
            Record("change_changed", scenario, change, names, fields);
            // Its owners are rows of their own: saving the change's row too is what gives it a new version.
            db.Entry(change).Property(c => c.Kind).IsModified = true;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Scenario = await ReadAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RemoveChangeResponse> RemoveChange(RemoveChangeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (id, changeId) = (RpcErrors.ParseId("scenario_id", request.ScenarioId), RpcErrors.ParseId("id", request.Id));
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockAsync(id, ct);
        var change = Find(scenario, changeId);
        var names = await runner.NamesAsync(scenario.Changes, ct);
        Record("change_removed", scenario, change, names, FieldChange.Between(ChangeMapper.Describe(change, names), []));
        db.ScenarioChanges.Remove(change);
        InOrder(scenario.Changes.Where(c => c.Id != changeId).OrderBy(c => c.Position));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Scenario = await ReadAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<MoveChangeResponse> MoveChange(MoveChangeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (id, changeId) = (RpcErrors.ParseId("scenario_id", request.ScenarioId), RpcErrors.ParseId("id", request.Id));
        if (request.Position < 1) throw RpcErrors.Invalid("position", "Enter a place from 1.");
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockAsync(id, ct);
        var change = Find(scenario, changeId);
        var (from, to) = (change.Position, Math.Min(request.Position, scenario.Changes.Count));
        if (from != to)
        {
            var ordered = scenario.Changes.OrderBy(c => c.Position).ToList();
            ordered.Remove(change);
            ordered.Insert(to - 1, change);
            InOrder(ordered);
            Record("change_moved", scenario, change, await runner.NamesAsync(scenario.Changes, ct),
                [new("position", from.ToString(CultureInfo.InvariantCulture), to.ToString(CultureInfo.InvariantCulture))]);
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new() { Scenario = await ReadAsync(id, ct) };
    }

    [OnlyReads("Works it out, and keeps nothing.")]
    [AssistantMayRead]
    public override async Task<CompareScenariosResponse> CompareScenarios(CompareScenariosRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var years = await runner.ReadYearsAsync(read, request.Years, ct);
        if (request.Combinations.Count > CombinationsMax) read.Wrong("combinations", $"Compare at most {CombinationsMax} at once.");
        var combinations = new List<IReadOnlyList<Guid>> { Array.Empty<Guid>() };
        foreach (var combination in request.Combinations.Take(CombinationsMax)) combinations.Add(await runner.ReadScenariosAsync(read, "combinations", combination.ScenarioIds, ct));
        read.ThrowIfInvalid();

        if (IsAssistant(context))
        {
            var chosen = combinations.SelectMany(c => c).ToList();
            await RefusePayAsync(db, await db.ScenarioChanges.AsNoTracking().Where(c => chosen.Contains(c.ScenarioId)).ToListAsync(ct), ct);
        }

        return await memory.AskAsync<CompareScenariosResponse>(db, ("compare", years, string.Join(';', combinations.Select(c => string.Join(',', c)))), async (services, stopping) =>
        {
            var ready = await services.GetRequiredService<ForecastRunner>().ReadAsync(years, combinations, stopping);
            var goals = await services.GetRequiredService<ProsperaDbContext>().Goals.AsNoTracking().OrderBy(g => g.Position).ToListAsync(stopping);
            return () => CompareAsync(sides, ready, combinations, goals);
        }, compared => compared.CalculateSize() * HouseholdMemory.BytesEach, context);
    }

    [OnlyReads("Works it out, and keeps nothing.")]
    [AssistantMayRead]
    public override async Task<TryChangesResponse> TryChanges(TryChangesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var asRead = new Fields();
        var years = await runner.ReadYearsAsync(asRead, request.Years, ct);
        if (request.Changes.Count is < 1 or > TriedMax) asRead.Wrong("changes", $"Give 1 to {TriedMax} changes.");
        asRead.ThrowIfInvalid();
        var forAssistant = IsAssistant(context);

        // It takes its turn with the other forecasts. Nobody asks quite the same again, so it isn't kept: it would push out what is asked often.
        var compared = await memory.AskAsync<CompareScenariosResponse>(db, new object(), async (services, stopping) =>
        {
            var (forecasts, records) = (services.GetRequiredService<ForecastRunner>(), services.GetRequiredService<ProsperaDbContext>());
            var built = await forecasts.BuildAsync(years, stopping);
            var tried = new List<ScenarioChangeEntity>();
            foreach (var (i, asked) in request.Changes.Index())
            {
                var one = new Fields($"changes[{i}].");
                if (ChangeMapper.KindOf(asked) is not { } kind) throw RpcErrors.Invalid($"changes[{i}].change", "Choose what to change.");
                // Never given to the database: it lives as long as this call.
                var change = new ScenarioChangeEntity { Id = Guid.CreateVersion7(), Kind = kind, Position = i + 1 };
                // Before it is read: an assistant's plan has no pay to find.
                if (forAssistant) await RefusePayAsync(records, [change], stopping);
                ChangeMapper.Read(one, asked, change, ForecastRunner.Apply(built.Plan, tried).Plan);
                one.ThrowIfInvalid();
                tried.Add(change);
            }

            if (forAssistant) await RefusePayAsync(records, tried, stopping);
            var ready = new ReadyToRun(built, [[], tried], await forecasts.NamesAsync(tried, stopping));
            var goals = await records.Goals.AsNoTracking().OrderBy(g => g.Position).ToListAsync(stopping);
            return () => CompareAsync(sides, ready, [[], []], goals);
        }, _ => long.MaxValue, ct);
        return new() { Baseline = compared.Baseline, Changed = compared.Combinations[0] };
    }

    /// <summary>An assistant can't change a pay, by its details or as the income that its forecast has instead.</summary>
    private static async Task RefusePayAsync(ProsperaDbContext db, IReadOnlyList<ScenarioChangeEntity> asked, CancellationToken ct)
    {
        var subjects = asked.Select(c => c.SubjectId).OfType<Guid>().ToList();
        if (asked.Any(ChangeMapper.TellsPay) || await db.PayDetails.AnyAsync(p => subjects.Contains(p.RecurringItemId), ct)) throw RpcErrors.Precondition(NoPay);
    }

    private static bool IsAssistant(ServerCallContext context) => context.GetHttpContext().User.IsAssistant();

    /// <summary>Runs today's plan, which is the first, and each other combination side by side, and says how they differ.</summary>
    private static async Task<CompareScenariosResponse> CompareAsync(SideBySide sides, ReadyToRun ready, List<IReadOnlyList<Guid>> combinations, IReadOnlyList<GoalEntity> goals)
    {
        var baseline = sides.RunAsync(() => ForecastRunner.Run(ready, 0));
        var plan = After(baseline, ran => new DailyMoney(ran.Result));
        var results = await Task.WhenAll(combinations.Select(async (ids, at) =>
        {
            var run = at == 0 ? baseline : sides.RunAsync(() => ForecastRunner.Run(ready, at));
            var forecast = After(run, ran => ForecastRunner.ToMessage(ran));
            var money = at == 0 ? plan : After(run, ran => new DailyMoney(ran.Result));
            var without = ForecastRunner.WithoutLoanChangesAsync(sides, ready, at, baseline);
            await Task.WhenAll(baseline, run, forecast, plan, money, without);
            return await sides.RunAsync(() =>
            {
                var result = new ScenarioResult { ScenarioIds = { ids.Select(id => id.ToString()) }, Summary = Summarise(baseline.Result.Result, plan.Result, run.Result.Result, money.Result, without.Result?.Result), Forecast = forecast.Result };
                result.Summary.Goals.AddRange(GoalLines.Ahead(goals, result.Forecast, run.Result.Result));
                return result;
            });
        }));
        return new() { Baseline = results[0], Combinations = { results.Skip(1) } };

        async Task<T> After<T>(Task<Ran> first, Func<Ran, T> then)
        {
            var ran = await first;
            return await sides.RunAsync(() => then(ran));
        }
    }

    /// <param name="plan">The baseline's money, which every run is compared with.</param>
    /// <param name="without">The run without what changes loans; null when nothing does.</param>
    private static ScenarioSummary Summarise(ForecastResult baseline, DailyMoney plan, ForecastResult run, DailyMoney moneyOf, ForecastResult? without)
    {
        var summary = Comparison.Summarise(baseline, run);
        var spared = without is null ? [] : Comparison.Spared(without, run);
        var money = MoneyChange.Between(plan, moneyOf, without is null ? null : Comparison.SparedByDay(without, run));
        return new()
        {
            EndNetWorthCents = summary.EndNetWorthCents,
            NetWorthDifferenceCents = summary.NetWorthDifferenceCents,
            InterestChargedCents = summary.InterestChargedCents,
            Debts =
            {
                run.Plan.Accounts.Where(a => summary.DebtClearedOn.ContainsKey(a.Id))
                    .Select(a => new DebtCleared { AccountId = a.Id.ToString(), Name = a.Name, ClearedOn = summary.DebtClearedOn[a.Id].ToProto() }),
            },
            LowestCashCents = summary.LowestCashCents,
            LowestCashOn = summary.LowestCashOn.ToProto(),
            TaxSettledCents = summary.TaxSettledCents,
            Spared = { spared.Select(s => new EnvelopeSpared { EnvelopeId = s.Id.ToString(), Name = s.Name, Cents = s.Cents }) },
            WeekToWeek = new()
            {
                Stretches = { money.Stretches.Select(ToMessage) },
                Once = { money.Once.Select(o => new MoneyOnce { Name = o.Name, On = o.On.ToProto(), Cents = o.Cents }) },
                TaxDifferenceCents = money.TaxCents,
            },
            BelowZero =
            {
                Comparison.BelowZero(run).Select(b => new AccountBelowZero
                {
                    AccountId = b.Account.ToString(), Name = b.Name, From = b.From.ToProto(), LowestCents = b.LowestCents, LowestOn = b.LowestOn.ToProto(), Days = b.Days,
                }),
            },
        };
    }

    private static Contracts.V1.MoneyStretch ToMessage(Forecasting.MoneyStretch stretch)
    {
        var message = new Contracts.V1.MoneyStretch
        {
            From = stretch.From.ToProto(), To = stretch.To.ToProto(), DifferenceCents = stretch.DifferenceCents, WeeklyDifferenceCents = stretch.Weekly(stretch.DifferenceCents),
            WeeklyLeftCents = stretch.Weekly(stretch.LeftCents), Short = stretch.IsShort, WeeklySparedCents = stretch.Weekly(stretch.SparedCents),
            SparedCents = stretch.SparedCents, ToUseCents = stretch.ToUseCents, WeeklyToUseCents = stretch.Weekly(stretch.ToUseCents), WeeklyCutCents = stretch.Weekly(stretch.CutCents),
            People =
            {
                stretch.ByPerson.Select(p => new PersonMoney
                {
                    PersonId = p.Person.ToString(), DifferenceCents = p.Cents, WeeklyDifferenceCents = stretch.Weekly(p.Cents), ToUseCents = p.Cents - p.Spared, WeeklyToUseCents = stretch.Weekly(p.Cents - p.Spared),
                }),
            },
        };
        if (stretch.FirstYear is { } first) (message.FirstYearWeeklyCents, message.FirstYearToUseCents) = (first.DifferenceCents, first.ToUseCents);
        if (stretch.LastYear is { } last) (message.LastYearWeeklyCents, message.LastYearToUseCents) = (last.DifferenceCents, last.ToUseCents);
        return message;
    }

    /// <summary>Reads a change against the plan as the scenario's earlier changes leave it.</summary>
    private async Task ReadChangeAsync(ScenarioChange asked, ScenarioChangeEntity change, ScenarioEntity scenario, CancellationToken ct)
    {
        // How far ahead doesn't matter to what there is to name.
        var built = await runner.BuildAsync(1, ct);
        var read = new Fields();
        ChangeMapper.Read(read, asked, change, ForecastRunner.Apply(built.Plan, scenario.Changes.Where(c => c.Position < change.Position).OrderBy(c => c.Position)).Plan);
        read.ThrowIfInvalid();
    }

    private void Record(string action, ScenarioEntity scenario, ScenarioChangeEntity change, PlanNames names, IEnumerable<FieldChange> fields)
    {
        // Neither of these has changed: they say which change of which scenario it is.
        var summary = ChangeMapper.Summary(change, names);
        changes.Record(RecordTypes.Scenario, scenario.Id, action, [new("scenario", scenario.Name, scenario.Name), new("change", summary, summary), .. fields]);
    }

    private static void InOrder(IEnumerable<ScenarioChangeEntity> ordered)
    {
        foreach (var (i, change) in ordered.Index()) change.Position = i + 1;
    }

    /// <summary>Locks a scenario, so that its changes keep their order, and reads it with them.</summary>
    private async Task<ScenarioEntity> LockAsync(Guid id, CancellationToken ct)
    {
        await db.Scenarios.Where(x => x.Id == id).ForUpdate().Select(x => x.Id).ToListAsync(ct);
        return await db.Scenarios.Include(s => s.Changes).ThenInclude(c => c.Owners).AsSplitQuery().SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw RpcErrors.NotFound("Scenario");
    }

    private static ScenarioChangeEntity Find(ScenarioEntity scenario, Guid id) => scenario.Changes.Find(c => c.Id == id) ?? throw RpcErrors.NotFound("Change");

    private async Task<Scenario> ReadAsync(Guid id, CancellationToken ct)
    {
        var scenario = await db.Scenarios.AsNoTracking().Include(s => s.Changes).ThenInclude(c => c.Owners).AsSplitQuery().SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw RpcErrors.NotFound("Scenario");
        return ToMessage(scenario, await runner.NamesAsync(scenario.Changes, ct));
    }

    private static Scenario ToMessage(ScenarioEntity s, PlanNames names) => new()
    {
        Id = s.Id.ToString(), Name = s.Name, Note = s.Note, CreatedByPersonId = $"{s.CreatedBy}", Version = s.Version,
        Changes = { s.Changes.OrderBy(c => c.Position).Select(c => ChangeMapper.ToMessage(c, names)) },
    };

    /// <summary>What an assistant is told of a scenario: its name, and what each change is and calls what it adds. No figure, note or sentence, and so nobody's pay.</summary>
    private static Scenario ForAssistant(Scenario s) => new() { Id = s.Id, Name = s.Name, Changes = { s.Changes.Select(ForAssistant) } };

    private static ScenarioChange ForAssistant(ScenarioChange c)
    {
        var kept = new ScenarioChange { Id = c.Id };
        // Set, though empty, so that it still says what kind it is.
        var kind = ScenarioChange.Descriptor.Oneofs[0].Accessor.GetCaseFieldDescriptor(c);
        if (kind is null) return kept;
        kind.Accessor.SetValue(kept, kind.MessageType.Parser.ParseFrom([]));
        switch (c.ChangeCase)
        {
            case ScenarioChange.ChangeOneofCase.OneOff: kept.OneOff.Name = c.OneOff.Name; break;
            case ScenarioChange.ChangeOneofCase.AddFlow: kept.AddFlow.Name = c.AddFlow.Name; break;
            case ScenarioChange.ChangeOneofCase.BuyCar: kept.BuyCar.Name = c.BuyCar.Name; break;
            case ScenarioChange.ChangeOneofCase.BuyProperty: kept.BuyProperty.Name = c.BuyProperty.Name; break;
        }

        return kept;
    }

    private static string ReadName(Fields read, string name) => read.Line("name", name, ScenarioEntity.NameMax, "Enter a name.");

    private static string ReadNote(Fields read, string note) => read.Line("note", note, ScenarioEntity.NoteMax);

    private static RecordedField[] Describe(ScenarioEntity s) => [new("name", s.Name), new("note", s.Note.Length == 0 ? null : s.Note)];
}
