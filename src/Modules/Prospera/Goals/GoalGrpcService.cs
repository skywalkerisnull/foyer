using System.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Goals;

/// <summary>Goals, and how they are going.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class GoalGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, HouseholdClock clock, AccountBalances balances, ForecastRunner runner,
    BudgetGrpcService budgets, HouseholdMemory memory, WeekRule weekRule)
    : GoalService.GoalServiceBase
{
    public override async Task<ListGoalsResponse> ListGoals(ListGoalsRequest request, ServerCallContext context) =>
        new() { Goals = { (await db.Goals.AsNoTracking().OrderBy(g => g.Position).ToListAsync(context.CancellationToken)).Select(ToMessage) } };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreateGoalResponse> CreateGoal(CreateGoalRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var name = ReadName(read, request.Name);
        if (request.AccountId.Length > 0 == request.EnvelopeId.Length > 0)
        {
            read.Wrong(request.AccountId.Length > 0 ? "envelope_id" : "account_id", request.AccountId.Length > 0 ? "Choose an account or an envelope, not both." : "Choose an account or a set aside envelope.");
        }

        var (accountId, envelopeId) = (read.OptionalId("account_id", request.AccountId), read.OptionalId("envelope_id", request.EnvelopeId));
        var date = ReadDate(read, request.TargetDate, null);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockOrderAsync(ct);
        // Locked, so that its kind stays what a goal can be on.
        if (accountId is not null) await db.Database.ExecuteSqlAsync($"SELECT 1 FROM accounts WHERE id = {accountId} FOR UPDATE", ct);
        var account = accountId is null ? null : await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct);
        if (accountId is not null)
        {
            if (account is null) read.Wrong("account_id", "This account doesn't exist.");
            else if (account.ClosedOn is not null) read.Wrong("account_id", "This account is closed.");
            else if (!account.Kind.CanHaveGoal()) read.Wrong("account_id", "Choose an account that holds money, or a debt.");
        }

        var envelope = envelopeId is { } wanted ? await LockEnvelopeAsync(wanted, ct) : null;
        if (envelopeId is not null)
        {
            if (envelope is null) read.Wrong("envelope_id", "This envelope doesn't exist.");
            else if (envelope.Kind != EnvelopeKind.SetAside) read.Wrong("envelope_id", "Choose a set aside envelope. A spending one is for spending.");
            else if (envelope.ArchivedFrom <= clock.Today()) read.Wrong("envelope_id", "This envelope has stopped.");
        }

        var target = ReadTarget(read, request.TargetCents, account?.Kind.IsDebt() ?? false);
        read.ThrowIfInvalid();
        var count = await db.Goals.CountAsync(ct);
        if (count >= GoalEntity.Most) throw RpcErrors.Precondition($"There can be at most {GoalEntity.Most} goals. Delete one first.");
        var goal = new GoalEntity { Id = Guid.CreateVersion7(), Name = name, AccountId = account?.Id, EnvelopeId = envelope?.Id, TargetCents = target, TargetDate = date, Position = count + 1 };
        db.Goals.Add(goal);
        changes.Record(RecordTypes.Goal, goal.Id, "created", FieldChange.Between([], [.. Describe(goal), account is not null ? new("account", account.Name) : new("envelope", envelope!.Name)]));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Goal = ToMessage(goal) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateGoalResponse> UpdateGoal(UpdateGoalRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockOrderAsync(ct);
        var goal = await FindAsync(id, ct);
        if (VersionOf(goal) != request.Version) throw RpcErrors.Stale();
        var read = new Fields();
        var name = ReadName(read, request.Name);
        var date = ReadDate(read, request.TargetDate, goal.TargetDate);
        var target = ReadTarget(read, request.TargetCents, goal.AccountId is { } accountId && (await db.Accounts.Where(a => a.Id == accountId).Select(a => a.Kind).SingleAsync(ct)).IsDebt());
        read.ThrowIfInvalid();
        var before = Describe(goal);
        (goal.Name, goal.TargetCents, goal.TargetDate) = (name, target, date);
        var fields = FieldChange.Between(before, Describe(goal));
        if (fields.Count > 0) changes.Record(RecordTypes.Goal, id, "changed", [new("goal", before[0].Value, before[0].Value), .. fields]);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Goal = ToMessage(goal) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<MoveGoalResponse> MoveGoal(MoveGoalRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        if (request.Position < 1) throw RpcErrors.Invalid("position", "Enter a place from 1.");
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockOrderAsync(ct);
        var goal = await FindAsync(id, ct);
        var from = goal.Position;
        var others = await db.Goals.Where(g => g.Id != id).OrderBy(g => g.Position).ToListAsync(ct);
        others.Insert(Math.Min(request.Position - 1, others.Count), goal);
        foreach (var (index, each) in others.Index()) each.Position = index + 1;
        if (goal.Position != from) changes.Record(RecordTypes.Goal, id, "moved", [new("goal", goal.Name, goal.Name), new("position", $"{from}", $"{goal.Position}")]);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Goal = ToMessage(goal) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteGoalResponse> DeleteGoal(DeleteGoalRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockOrderAsync(ct);
        var goal = await FindAsync(id, ct);
        changes.Record(RecordTypes.Goal, id, "deleted", FieldChange.Between(Describe(goal), []));
        foreach (var later in await db.Goals.Where(g => g.Position > goal.Position).ToListAsync(ct)) later.Position--;
        db.Goals.Remove(goal);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    /// <summary>The order is every goal's, so one change to the goals is made at a time. Reading isn't held up.</summary>
    private Task LockOrderAsync(CancellationToken ct) => db.Database.ExecuteSqlAsync($"LOCK TABLE goals IN SHARE ROW EXCLUSIVE MODE", ct);

    /// <summary>An envelope with its budget locked, as every change to one does, so that it stays set aside until the goal is saved.</summary>
    private async Task<EnvelopeEntity?> LockEnvelopeAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM budgets WHERE id = (SELECT budget_id FROM envelopes WHERE id = {id}) FOR UPDATE", ct);
        return await db.Envelopes.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);
    }

    private async Task<GoalEntity> FindAsync(Guid id, CancellationToken ct) => await db.Goals.SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw RpcErrors.NotFound("Goal");

    private static string ReadName(Fields read, string name) => read.Line("name", name, GoalEntity.NameMax, "Enter a name.");

    private static long ReadTarget(Fields read, long cents, bool isDebt)
    {
        if (cents < 0 || (cents == 0 && !isDebt)) read.Wrong("target_cents", isDebt ? "Enter what may still be owed, or 0 to clear it." : "Enter an amount above zero.");
        return read.Cents("target_cents", cents);
    }

    private DateOnly? ReadDate(Fields read, Google.Type.Date? date, DateOnly? saved)
    {
        var today = clock.Today();
        var day = read.PlanDay("target_date", date, today);
        if (day <= today && day != saved) read.Wrong("target_date", "Choose a date after today.");
        return day;
    }

    private static IReadOnlyList<RecordedField> Describe(GoalEntity goal) =>
        [new("name", goal.Name), RecordedField.Cents("target_cents", goal.TargetCents), RecordedField.Date("target_date", goal.TargetDate)];

    /// <summary>
    /// What an edit is checked against: what it can change, and nothing else. The row's own version moves with the order too, and a
    /// goal that only moved up a place isn't another goal to someone who is changing its name. Edits are made one at a time.
    /// </summary>
    private static uint VersionOf(GoalEntity goal) => BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{goal.TargetCents}|{goal.TargetDate?.DayNumber}|{goal.Name}"))));

    private static Goal ToMessage(GoalEntity goal) => new()
    {
        Id = goal.Id.ToString(), Name = goal.Name, AccountId = goal.AccountId?.ToString() ?? "", EnvelopeId = goal.EnvelopeId?.ToString() ?? "", TargetCents = goal.TargetCents, TargetDate = goal.TargetDate.ToProto(), Position = goal.Position, Version = VersionOf(goal),
    };
}
