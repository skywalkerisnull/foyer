using System.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;

namespace Prospera.Server.Budgets;

/// <summary>
/// The budgets, their envelopes and moves; the figures are in the other part. Every change to a budget or anything in it locks
/// the budget's row first.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class BudgetGrpcService(
    ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, HouseholdClock clock, PersonClock theirs, BudgetLines lines, RecurringOccurrences occurrences, AccountBalances balances, HomeChoices home,
    WeekRule weekRule, TimeProvider time)
    : BudgetService.BudgetServiceBase
{
    private const int PositionMax = 10_000;
    private const string Taken = "One of these is already in another envelope of this budget. Each can be in one envelope at a time.";

    [AssistantMayRead]
    public override async Task<ListBudgetsResponse> ListBudgets(ListBudgetsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var budgets = await db.Budgets.AsNoTracking().Include(b => b.Person).ToListAsync(ct);
        var (accounts, week) = (await lines.AccountsAsync(ct), await weekRule.ReadAsync(ct));
        return new() { Budgets = { budgets.OrderBy(b => b.PersonId is not null).ThenBy(b => b.Person?.CreatedAt).ThenBy(b => b.Id).Select(b => ToMessage(b, accounts, week)) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateBudgetResponse> UpdateBudget(UpdateBudgetRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var asked = ReadDay(read, "start_week", request.StartWeek, "Enter the week it starts in.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var starts = await weekRule.HoldAsync(request.WeekNumber, ct);
        var budget = await LockBudgetAsync(id!.Value, ct);
        if (budget.Version != request.Version) throw RpcErrors.Stale();
        // The day it has now is kept as it is: it can be in the middle of a week since weeks start on another day.
        var startWeek = asked == budget.StartWeek ? budget.StartWeek : BudgetCalendar.WeekStart(asked!.Value, starts);
        if (budget.StartWeek != startWeek)
        {
            changes.Record(RecordTypes.Budget, budget.Id, "changed",
                [new("name", NameOf(budget), NameOf(budget)), new("start_week", RecordedField.Date("start_week", budget.StartWeek).Value, RecordedField.Date("start_week", startWeek).Value)]);
            budget.StartWeek = startWeek;
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new() { Budget = ToMessage(budget, await lines.AccountsAsync(ct), await weekRule.ReadAsync(ct)) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetBudgetAccountResponse> SetBudgetAccount(SetBudgetAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = (await db.LockAccountAsync(id, ct)).RequireOpen();
        RequireTransactions(account);
        var chosen = await db.BudgetAccounts.SingleOrDefaultAsync(a => a.AccountId == id, ct);
        var before = BudgetLines.BudgetOf(account, chosen?.InBudget);
        if (before is not null != request.InBudget)
        {
            if (chosen is null) db.BudgetAccounts.Add(chosen = new BudgetAccountEntity { AccountId = id });
            chosen.InBudget = request.InBudget;
            changes.Record(RecordTypes.Account, id, "changed", [new("in_budget", YesNo(!request.InBudget), YesNo(request.InBudget))]);
            await db.SaveChangesAsync(ct);
        }
        else if (chosen is null && !request.InBudget)
        {
            // Nothing counts differently, but now someone has said so, and it isn't suggested again.
            db.BudgetAccounts.Add(new() { AccountId = id });
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new() { BudgetId = BudgetLines.BudgetOf(account, request.InBudget)?.ToString() ?? "" };

        static string YesNo(bool value) => value ? "Yes" : "No";
    }

    public override async Task<ListEnvelopesResponse> ListEnvelopes(ListEnvelopesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("budget_id", request.BudgetId);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var (scheme, today) = (await SchemeAsync(id, ct), clock.Today());
        var items = await occurrences.ItemsAsync(ct);
        await moment.CommitAsync(ct);
        return new() { Envelopes = { scheme.Envelopes.Where(e => request.IncludeArchived || !(e.ArchivedFrom <= today)).Select(e => ToMessage(e, scheme, items)) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreateEnvelopeResponse> CreateEnvelope(CreateEnvelopeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var budgetId = read.Id("budget_id", request.BudgetId);
        var name = ReadName(read, request.Name, request.Kind);
        var weekly = ReadNotNegative(read, "weekly_cents", request.WeeklyCents);
        var opening = ReadNotNegative(read, "opening_cents", request.OpeningCents);
        var asked = ReadDay(read, "start_week", request.StartWeek);
        var (categoryIds, accountIds) = (ReadIds(read, "category_ids", request.CategoryIds), ReadIds(read, "account_ids", request.AccountIds));
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var starts = await weekRule.HoldAsync(request.WeekNumber, ct);
        var budget = await LockBudgetAsync(budgetId!.Value, ct);
        var thisWeek = BudgetCalendar.WeekStart(clock.Today(), starts);
        var startWeek = asked is { } day ? WeekOf(day, starts, budget.StartWeek) : thisWeek > budget.StartWeek ? thisWeek : budget.StartWeek;
        if (startWeek < budget.StartWeek) throw RpcErrors.Invalid("start_week", "This is before the budget starts.");
        var envelope = new EnvelopeEntity
        {
            Id = Guid.CreateVersion7(),
            BudgetId = budget.Id,
            Name = name,
            Kind = request.Kind,
            OpeningCents = opening,
            StartWeek = startWeek,
            Position = Math.Min(PositionMax, (await db.Envelopes.Where(e => e.BudgetId == budget.Id).MaxAsync(e => (int?)e.Position, ct) ?? 0) + 1),
            Amounts = [new EnvelopeAmountEntity { FromWeek = startWeek, WeeklyCents = weekly }],
        };
        await CoverAsync(envelope, categoryIds, accountIds, ct);
        db.Envelopes.Add(envelope);
        changes.Record(RecordTypes.Envelope, envelope.Id, "created",
            FieldChange.Between([], [.. Describe(envelope, budget), RecordedField.Cents("weekly_cents", weekly)]));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Envelope = await ToMessageAsync(envelope.Id, budget.Id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateEnvelopeResponse> UpdateEnvelope(UpdateEnvelopeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var name = ReadName(read, request.Name, request.Kind);
        var (categoryIds, accountIds) = (ReadIds(read, "category_ids", request.CategoryIds), ReadIds(read, "account_ids", request.AccountIds));
        if (request.Position is < 0 or > PositionMax) read.Wrong("position", $"Use a number from 0 to {PositionMax}.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (envelope, budget) = await LockEnvelopeAsync(id!.Value, request.Version, ct);
        var before = Describe(envelope, budget);
        (envelope.Name, envelope.Kind, envelope.Position) = (name, request.Kind, request.Position);
        if (request.Kind != EnvelopeKind.SetAside && await db.Goals.AnyAsync(g => g.EnvelopeId == envelope.Id, ct)) throw RpcErrors.Invalid("kind", "It has a goal, and only set aside envelopes can. Delete the goal first.");
        await CoverAsync(envelope, categoryIds, accountIds, ct);
        var fields = FieldChange.Between(before, Describe(envelope, budget));
        // The record says which envelope it was, also when its name stays the same.
        await SaveAsync(envelope, "changed", fields.Count == 0 || fields.Any(f => f.Field == "name") ? fields : [new("name", envelope.Name, envelope.Name), .. fields], ct);
        await transaction.CommitAsync(ct);
        return new() { Envelope = await ToMessageAsync(envelope.Id, budget.Id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetEnvelopeAmountResponse> SetEnvelopeAmount(SetEnvelopeAmountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var weekly = ReadNotNegative(read, "weekly_cents", request.WeeklyCents);
        var day = ReadDay(read, "from_week", request.FromWeek) ?? clock.Today();
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var starts = await weekRule.HoldAsync(request.WeekNumber, ct);
        var (envelope, budget) = await LockEnvelopeAsync(id!.Value, null, ct);
        var week = WeekOf(day, starts, envelope.StartWeek);
        if (week < envelope.StartWeek) throw RpcErrors.Invalid("from_week", "This is before the envelope starts.");
        var before = envelope.Amounts.Where(a => a.FromWeek <= week).MaxBy(a => a.FromWeek)?.WeeklyCents ?? 0;
        var amount = envelope.Amounts.Find(a => a.FromWeek == week);
        if (amount is null || amount.WeeklyCents != weekly)
        {
            if (amount is null) envelope.Amounts.Add(amount = new EnvelopeAmountEntity { EnvelopeId = envelope.Id, FromWeek = week });
            amount.WeeklyCents = weekly;
            Record(week, before);
        }

        // One that starts inside the week, from when weeks started on another day, would otherwise take over a few days in. What it was is in the list of changes.
        var response = new SetEnvelopeAmountResponse();
        var last = BudgetCalendar.WeekStart(week, starts).AddDays(6);
        foreach (var inside in envelope.Amounts.Where(a => a.FromWeek > week && a.FromWeek <= last && a.WeeklyCents != weekly).OrderBy(a => a.FromWeek))
        {
            Record(inside.FromWeek, inside.WeeklyCents);
            response.Replaced.Add(new EnvelopeAmount { FromWeek = inside.FromWeek.ToProto(), WeeklyCents = inside.WeeklyCents });
            inside.WeeklyCents = weekly;
        }

        await db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);
        response.Envelope = await ToMessageAsync(envelope.Id, budget.Id, ct);
        return response;

        void Record(DateOnly from, long was) => changes.Record(RecordTypes.Envelope, envelope.Id, "amount_set",
        [
            new("name", envelope.Name, envelope.Name),
            new("from_week", null, RecordedField.Date("from_week", from).Value),
            new("weekly_cents", RecordedField.Cents("weekly_cents", was).Value, RecordedField.Cents("weekly_cents", weekly).Value),
        ]);
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ArchiveEnvelopeResponse> ArchiveEnvelope(ArchiveEnvelopeRequest request, ServerCallContext context)
    {
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var day = ReadDay(read, "from_week", request.FromWeek) ?? clock.Today();
        read.ThrowIfInvalid();
        return new() { Envelope = await SetArchivedAsync(id!.Value, request.Version, "archived", (day, request.WeekNumber), context.CancellationToken) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RestoreEnvelopeResponse> RestoreEnvelope(RestoreEnvelopeRequest request, ServerCallContext context) =>
        new() { Envelope = await SetArchivedAsync(RpcErrors.ParseId("id", request.Id), request.Version, "restored", null, context.CancellationToken) };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<MoveMoneyResponse> MoveMoney(MoveMoneyRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var budgetId = read.Id("budget_id", request.BudgetId);
        var today = clock.Today();
        var date = read.PastDay("date", request.Date, await theirs.LatestAsync(ct)) ?? today;
        var fromId = read.OptionalId("from_envelope_id", request.FromEnvelopeId);
        var toId = read.OptionalId("to_envelope_id", request.ToEnvelopeId);
        if (request.FromEnvelopeId.Length == 0 && request.ToEnvelopeId.Length == 0) read.Wrong("to_envelope_id", "Choose at least one envelope.");
        else if (fromId is not null && fromId == toId) read.Wrong("to_envelope_id", "Choose two different envelopes.");
        if (request.AmountCents <= 0) read.Wrong("amount_cents", "Enter an amount of more than zero.");
        var cents = read.Cents("amount_cents", request.AmountCents);
        var note = read.Line("note", request.Note, EnvelopeMoveEntity.NoteMax);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var budget = await LockBudgetAsync(budgetId!.Value, ct);
        if (date < budget.StartWeek) throw RpcErrors.Invalid("date", "This is before the budget starts.");
        var envelopes = await db.Envelopes.AsNoTracking().Where(e => e.Id == fromId || e.Id == toId).ToDictionaryAsync(e => e.Id, ct);
        Check("from_envelope_id", fromId);
        Check("to_envelope_id", toId);
        read.ThrowIfInvalid();

        var move = new EnvelopeMoveEntity { Id = Guid.CreateVersion7(), BudgetId = budget.Id, Date = date, FromEnvelopeId = fromId, ToEnvelopeId = toId, AmountCents = cents, Note = note };
        db.EnvelopeMoves.Add(move);
        changes.Record(RecordTypes.Move, move.Id, "created", FieldChange.Between([], Describe(move, budget, envelopes)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Move = ToMessage(move) };

        void Check(string field, Guid? id)
        {
            if (id is not { } wanted) return;
            if (!envelopes.TryGetValue(wanted, out var envelope) || envelope.BudgetId != budget.Id) read.Wrong(field, "Choose an envelope of this budget. Money between budgets moves by a real transfer.");
            else if (date < envelope.StartWeek) read.Wrong("date", "This is before the envelope starts.");
            else if (envelope.ArchivedFrom <= date) read.Wrong(field, "Choose an envelope that hadn't stopped by then.");
        }
    }

    public override async Task<ListMovesResponse> ListMoves(ListMovesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var budgetId = read.Id("budget_id", request.BudgetId);
        var (from, to) = (read.Day("from", request.From), read.Day("to", request.To));
        read.ThrowIfInvalid();
        var budget = await FindBudgetAsync(budgetId!.Value, ct);
        var moves = await db.EnvelopeMoves.AsNoTracking()
            .Where(m => m.BudgetId == budget.Id && (from == null || m.Date >= from) && (to == null || m.Date <= to))
            .OrderByDescending(m => m.Date).ThenByDescending(m => m.Id).ToListAsync(ct);
        return new() { Moves = { moves.Select(ToMessage) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteMoveResponse> DeleteMove(DeleteMoveRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var budgetId = await db.EnvelopeMoves.Where(m => m.Id == id).Select(m => (Guid?)m.BudgetId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Move");
        var budget = await LockBudgetAsync(budgetId, ct);
        var move = await db.EnvelopeMoves.SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw RpcErrors.NotFound("Move");
        var envelopes = await db.Envelopes.AsNoTracking().Where(e => e.Id == move.FromEnvelopeId || e.Id == move.ToEnvelopeId).ToDictionaryAsync(e => e.Id, ct);
        changes.Record(RecordTypes.Move, move.Id, "deleted", FieldChange.Between(Describe(move, budget, envelopes), []));
        db.EnvelopeMoves.Remove(move);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private async Task<Envelope> SetArchivedAsync(Guid id, uint version, string action, (DateOnly Day, uint WeekNumber)? from, CancellationToken ct)
    {
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var starts = from is { } drawn ? await weekRule.HoldAsync(drawn.WeekNumber, ct) : (DayOfWeek?)null;
        var (envelope, budget) = await LockEnvelopeAsync(id, version, ct);
        var week = from is { } wanted ? WeekOf(wanted.Day, starts!.Value, envelope.StartWeek) : (DateOnly?)null;
        if (week < envelope.StartWeek) throw RpcErrors.Invalid("from_week", "This is before the envelope starts.");
        if (envelope.ArchivedFrom != week)
        {
            FieldChange[] fields =
            [
                new("name", envelope.Name, envelope.Name),
                new("archived_from", RecordedField.Date("archived_from", envelope.ArchivedFrom).Value, RecordedField.Date("archived_from", week).Value),
            ];
            envelope.ArchivedFrom = week;
            var (categoryIds, accountIds) = (envelope.Categories.Select(c => c.CategoryId).ToList(), envelope.Accounts.Select(a => a.AccountId).ToList());
            if (await RunningAlongside(envelope).AnyAsync(e => e.Categories.Any(c => categoryIds.Contains(c.CategoryId)) || e.Accounts.Any(a => accountIds.Contains(a.AccountId)), ct))
            {
                throw RpcErrors.Precondition("Another envelope now covers some of what this one did. Take those out of that envelope, or archive it, first.");
            }

            await SaveAsync(envelope, action, fields, ct);
        }

        await transaction.CommitAsync(ct);
        return await ToMessageAsync(id, budget.Id, ct);
    }

    private async Task<BudgetEntity> FindBudgetAsync(Guid id, CancellationToken ct) =>
        await db.Budgets.Include(b => b.Person).SingleOrDefaultAsync(b => b.Id == id, ct) ?? throw RpcErrors.NotFound("Budget");

    private async Task<BudgetScheme> SchemeAsync(Guid budgetId, CancellationToken ct) => await lines.SchemeAsync(await FindBudgetAsync(budgetId, ct), ct);

    private async Task<BudgetEntity> LockBudgetAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM budgets WHERE id = {id} FOR UPDATE", ct);
        // Read after the lock is held, so this is what the last writer left.
        return await db.Budgets.Include(b => b.Person).SingleOrDefaultAsync(b => b.Id == id, ct) ?? throw RpcErrors.NotFound("Budget");
    }

    /// <summary>Locks an envelope's budget, then loads both. Refused when the envelope changed since the version given, if one is.</summary>
    private async Task<(EnvelopeEntity Envelope, BudgetEntity Budget)> LockEnvelopeAsync(Guid id, uint? version, CancellationToken ct)
    {
        var budgetId = await db.Envelopes.Where(e => e.Id == id).Select(e => (Guid?)e.BudgetId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Envelope");
        var budget = await LockBudgetAsync(budgetId, ct);
        var envelope = await db.Envelopes.Include(e => e.Amounts).Include(e => e.Categories).ThenInclude(c => c.Category).Include(e => e.Accounts).ThenInclude(a => a.Account)
            .AsSplitQuery().OrderBy(e => e.Id).SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw RpcErrors.NotFound("Envelope");
        return version is not null && envelope.Version != version ? throw RpcErrors.Stale() : (envelope, budget);
    }

    private async Task SaveAsync(EnvelopeEntity envelope, string action, IReadOnlyList<FieldChange> fields, CancellationToken ct)
    {
        if (fields.Count == 0) return;
        // What it covers is in rows of its own: this moves the envelope's version when only they changed.
        db.Entry(envelope).Property(e => e.Name).IsModified = true;
        changes.Record(RecordTypes.Envelope, envelope.Id, action, fields);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Makes an envelope cover exactly these categories and accounts. What it already covers may be archived or closed since;
    /// anything new may not, and may not be in another envelope of the budget that runs in any of the same weeks.
    /// </summary>
    private async Task CoverAsync(EnvelopeEntity envelope, IReadOnlyList<Guid> categoryIds, IReadOnlyList<Guid> accountIds, CancellationToken ct)
    {
        var read = new Fields();
        var newCategories = categoryIds.Except(envelope.Categories.Select(c => c.CategoryId)).ToList();
        var categories = await db.Categories.Where(c => newCategories.Contains(c.Id)).ToListAsync(ct);
        // The errors don't say which: the API's messages are logged, and never quote a name.
        if (categories.Count < newCategories.Count || categories.Exists(c => c.Archived || c.Kind != CategoryKind.Spending)) read.Wrong("category_ids", "Choose spending categories that aren't archived.");
        else if (await RunningAlongside(envelope).AnyAsync(e => e.Categories.Any(c => newCategories.Contains(c.CategoryId)), ct)) read.Wrong("category_ids", Taken);

        var newAccounts = accountIds.Except(envelope.Accounts.Select(a => a.AccountId)).ToList();
        var accounts = await db.Accounts.Where(a => newAccounts.Contains(a.Id)).ToListAsync(ct);
        var inBudgets = newAccounts.Count == 0 ? [] : (await lines.AccountsAsync(ct)).Keys.ToHashSet();
        if (accounts.Count < newAccounts.Count || accounts.Exists(a => a.ClosedOn is not null)) read.Wrong("account_ids", "Choose accounts that are open.");
        else if (accounts.Exists(a => inBudgets.Contains(a.Id))) read.Wrong("account_ids", "Choose accounts that no budget spends from, such as a loan.");
        else if (await RunningAlongside(envelope).AnyAsync(e => e.Accounts.Any(a => newAccounts.Contains(a.AccountId)), ct)) read.Wrong("account_ids", Taken);

        read.ThrowIfInvalid();
        envelope.Categories.RemoveAll(c => !categoryIds.Contains(c.CategoryId));
        envelope.Categories.AddRange(categories.Select(c => new EnvelopeCategoryEntity { EnvelopeId = envelope.Id, CategoryId = c.Id, Category = c }));
        envelope.Accounts.RemoveAll(a => !accountIds.Contains(a.AccountId));
        envelope.Accounts.AddRange(accounts.Select(a => new EnvelopeAccountEntity { EnvelopeId = envelope.Id, AccountId = a.Id, Account = a }));
    }

    /// <summary>The budget's other envelopes that run in at least one of the same weeks. Ask with the budget's row locked.</summary>
    private IQueryable<EnvelopeEntity> RunningAlongside(EnvelopeEntity envelope)
    {
        var (id, budgetId, start, end) = (envelope.Id, envelope.BudgetId, envelope.StartWeek, envelope.ArchivedFrom ?? DateOnly.MaxValue);
        // One that stops in the week it starts never runs.
        return db.Envelopes.Where(e => start < end && e.Id != id && e.BudgetId == budgetId && e.StartWeek < end
            && (e.ArchivedFrom == null || (e.ArchivedFrom > start && e.ArchivedFrom > e.StartWeek)));
    }

    private static string ReadName(Fields read, string name, EnvelopeKind kind)
    {
        if (kind is not (EnvelopeKind.Spending or EnvelopeKind.SetAside)) read.Wrong("kind", "Choose spending or set aside.");
        return read.Line("name", name, EnvelopeEntity.NameMax, "Enter a name.");
    }

    private static long ReadNotNegative(Fields read, string field, long cents)
    {
        if (cents < 0) read.Wrong(field, "Enter zero or more.");
        return read.Cents(field, cents);
    }

    /// <summary>Any day of a week; null when it is left out. Which week that is depends on the day weeks start on, and that is only certain once it's held.</summary>
    private DateOnly? ReadDay(Fields read, string field, Google.Type.Date? date, string? missing = null) => read.PlanDay(field, date, clock.Today(), missing);

    /// <summary>
    /// The first day of the week a day is in, or what it's about when that begins later in the same week: an envelope or a budget that started before weeks started on
    /// another day can begin in the middle of one, and its first week is what is left of it.
    /// </summary>
    private static DateOnly WeekOf(DateOnly day, DayOfWeek starts, DateOnly begins) =>
        BudgetCalendar.WeekStart(day, starts) is var week && week < begins && begins <= day ? begins : week;

    private static List<Guid> ReadIds(Fields read, string field, IEnumerable<string> ids) => [.. ids.Select(id => read.Id(field, id)).OfType<Guid>().Distinct()];

    private static string NameOf(BudgetEntity budget) => budget.Person?.DisplayName ?? "Joint";

    /// <summary>What the change record keeps about an envelope, apart from its amounts and when it stops.</summary>
    private static RecordedField[] Describe(EnvelopeEntity envelope, BudgetEntity budget) =>
    [
        new("name", envelope.Name),
        new("budget", NameOf(budget)),
        new("kind", envelope.Kind == EnvelopeKind.SetAside ? "Set aside" : "Spending"),
        RecordedField.Cents("opening_cents", envelope.OpeningCents),
        RecordedField.Date("start_week", envelope.StartWeek),
        new("categories", Names(envelope.Categories.Select(c => c.Category.Name))),
        new("accounts", Names(envelope.Accounts.Select(a => a.Account.Name))),
        new("position", envelope.Position.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    ];

    private static string? Names(IEnumerable<string> names) => string.Join(", ", names.Order(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } text ? text : null;

    /// <summary>What the change record keeps about a move.</summary>
    private static RecordedField[] Describe(EnvelopeMoveEntity move, BudgetEntity budget, IReadOnlyDictionary<Guid, EnvelopeEntity> envelopes) =>
    [
        new("budget", NameOf(budget)),
        new("from_envelope", move.FromEnvelopeId is { } from ? envelopes[from].Name : null),
        new("to_envelope", move.ToEnvelopeId is { } to ? envelopes[to].Name : null),
        RecordedField.Date("date", move.Date),
        RecordedField.Cents("amount_cents", move.AmountCents),
        new("note", move.Note.Length == 0 ? null : move.Note),
    ];

    private static Budget ToMessage(BudgetEntity budget, IReadOnlyDictionary<Guid, Guid> accounts, WeekRule.InForce week) => new()
    {
        Id = budget.Id.ToString(),
        PersonId = budget.PersonId?.ToString() ?? "",
        Name = NameOf(budget),
        StartWeek = budget.StartWeek.ToProto(),
        AccountIds = { accounts.Where(a => a.Value == budget.Id).Select(a => a.Key).Order().Select(id => id.ToString()) },
        Version = budget.Version,
        WeekStarts = week.Starts.ToProto(),
        WeekNumber = (uint)week.Number,
    };

    private static EnvelopeMove ToMessage(EnvelopeMoveEntity move) => new()
    {
        Id = move.Id.ToString(),
        BudgetId = move.BudgetId.ToString(),
        Date = move.Date.ToProto(),
        FromEnvelopeId = move.FromEnvelopeId?.ToString() ?? "",
        ToEnvelopeId = move.ToEnvelopeId?.ToString() ?? "",
        AmountCents = move.AmountCents,
        Note = move.Note,
    };

    private async Task<Envelope> ToMessageAsync(Guid id, Guid budgetId, CancellationToken ct)
    {
        var scheme = await SchemeAsync(budgetId, ct);
        return ToMessage(scheme.Envelopes.Single(e => e.Id == id), scheme, await occurrences.ItemsAsync(ct));
    }

    private Envelope ToMessage(EnvelopeEntity envelope, BudgetScheme scheme, IReadOnlyList<RecurringItemEntity> items) => new()
    {
        Id = envelope.Id.ToString(),
        BudgetId = envelope.BudgetId.ToString(),
        Name = envelope.Name,
        Kind = envelope.Kind,
        OpeningCents = envelope.OpeningCents,
        StartWeek = envelope.StartWeek.ToProto(),
        ArchivedFrom = envelope.ArchivedFrom.ToProto(),
        Position = envelope.Position,
        CategoryIds = { envelope.Categories.Select(c => c.CategoryId).Order().Select(id => id.ToString()) },
        AccountIds = { envelope.Accounts.Select(a => a.AccountId).Order().Select(id => id.ToString()) },
        Amounts = { envelope.Amounts.OrderBy(a => a.FromWeek).Select(a => new EnvelopeAmount { FromWeek = a.FromWeek.ToProto(), WeeklyCents = a.WeeklyCents }) },
        WeeklyCents = EnvelopeLedger.WeeklyOn(Input(envelope, scheme, [], []), clock.Today()),
        BillsWeeklyCents = scheme.BillsWeekly(envelope, items, clock.Today()),
        Version = envelope.Version,
    };
}
