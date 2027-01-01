using System.Data;
using Frequency = Prospera.Forecasting.Frequency;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Recurring;

/// <summary>Recurring items, what is due, and the corrections people make to it. Every change to an item locks its row first.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class RecurringGrpcService(
    ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, HouseholdClock clock, RecurringOccurrences occurrences,
    RecurringSuggestions suggestions, BudgetLines lines) : RecurringService.RecurringServiceBase
{
    private const int LongestPeriodDays = 731;

    public override async Task<ListRecurringItemsResponse> ListRecurringItems(ListRecurringItemsRequest request, ServerCallContext context)
    {
        var (today, ct) = (clock.Today(), context.CancellationToken);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var items = await occurrences.ItemsAsync(ct);
        var past = await occurrences.PastAsync(items, ct);
        var settled = await occurrences.SettledAsync(ct);
        return new()
        {
            Items =
            {
                items.Where(i => request.IncludeEnded || !(i.LastDue < today))
                    .OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id).Select(i => ToMessage(i, past, occurrences.NextUnpaid(i, settled))),
            },
        };
    }

    public override async Task<ListRecurringSuggestionsResponse> ListRecurringSuggestions(ListRecurringSuggestionsRequest request, ServerCallContext context) =>
        new() { Suggestions = { (await suggestions.FindAsync(context.CancellationToken)).Select(ToMessage) } };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DismissRecurringSuggestionResponse> DismissRecurringSuggestion(DismissRecurringSuggestionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var accountId = RpcErrors.ParseId("account_id", request.AccountId);
        var read = new Fields();
        var key = read.Line("key", request.Key, RecurringDismissalEntity.KeyMax, "Give the suggestion's key.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);
        if (!await db.Accounts.AnyAsync(a => a.Id == accountId, ct)) throw RpcErrors.NotFound("Account");
        if (await db.RecurringDismissals.AnyAsync(d => d.AccountId == accountId && d.Key == key, ct)) return new();
        db.RecurringDismissals.Add(new() { AccountId = accountId, Key = key });
        changes.Record(RecordTypes.Account, accountId, "suggestion_dismissed", FieldChange.Between([], [new("key", key)]));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (RpcErrors.IsDuplicate(ex))
        {
            // Both people said so at once.
        }

        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreateRecurringItemResponse> CreateRecurringItem(CreateRecurringItemRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        return new() { Item = await ToMessageAsync(await AddAsync(request, ct), ct) };
    }

    /// <summary>Checks, adds and saves a recurring item. The caller has required a linked person.</summary>
    internal async Task<RecurringItemEntity> AddAsync(CreateRecurringItemRequest request, CancellationToken ct)
    {
        var item = new RecurringItemEntity { Id = Guid.CreateVersion7(), Name = "", MatchText = "" };
        await ApplyAsync(item, new(
            request.Name, request.Kind, request.AccountId, request.OtherAccountId, request.CategoryId, request.PersonId, request.AmountCents,
            request.Varies, request.Frequency, request.FirstDue, request.LastDue, request.MatchText, request.TimeZone, request.HasRemindDays ? request.RemindDays : null), locked: false, ct);
        item.Amounts.Add(new() { ItemId = item.Id, From = item.FirstDue, AmountCents = request.AmountCents, Varies = request.Varies });
        db.RecurringItems.Add(item);
        changes.Record(RecordTypes.Recurring, item.Id, "created", FieldChange.Between([], Describe(item, item.Amounts[0])));
        await db.SaveChangesAsync(ct);
        return item;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateRecurringItemResponse> UpdateRecurringItem(UpdateRecurringItemRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var from = read.PlanDay("amount_from", request.AmountFrom, clock.Today());
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var item = await LockAsync(id!.Value, ct);
        if (item.Version != request.Version) throw RpcErrors.Stale();
        var paid = (await occurrences.PaidAsync(item.FirstDue, ct)).Contains(item.Id);
        var (settled, payments) = (await occurrences.SettledAsync(ct), await PaymentsAsync(item, ct));
        var (before, text) = (Describe(item), item.MatchText);
        await ApplyAsync(item, new(
            request.Name, request.Kind, request.AccountId, request.OtherAccountId, request.CategoryId, request.PersonId, request.AmountCents,
            request.Varies, request.Frequency, request.FirstDue, request.LastDue, request.MatchText, request.TimeZone, request.HasRemindDays ? request.RemindDays : null), paid, ct);
        // An amount can be from a date that has stopped being due, when the dates changed after it was set.
        if (from is { } asked && item.Amounts.All(a => a.From != asked) && item.Schedule.CountBetween(asked, asked) == 0) throw RpcErrors.Invalid("amount_from", "Choose a date it is due.");
        // Without a date it is from the first one that is still waited for, because a payment made keeps its amount.
        var since = from ?? occurrences.NextUnpaid(item, settled);
        var old = item.AmountOn(since ?? clock.Today());
        // With a date, the same amount still replaces what was to come after it.
        if ((old.AmountCents, old.Varies) == (request.AmountCents, request.Varies) && !(from is not null && item.Amounts.Exists(a => a.From > from)))
        {
            await SaveChangedAsync(item, [.. before, .. Describe(old)], Describe(item, old), ct);
        }
        else
        {
            if (since is not { } start) throw RpcErrors.Invalid("amount_from", "Nothing more is due. Choose the date the new amount is from.");
            before = [.. before, .. Describe(old)];
            var now = SetAmount(item, start, request.AmountCents, request.Varies);
            await SaveChangedAsync(item, before, [.. Describe(item, now), RecordedField.Date("amount_from", start)], ct);
            await KeepPaymentsAsync(item, payments, text != item.MatchText, ct);
        }

        await transaction.CommitAsync(ct);
        return new() { Item = await ToMessageAsync(item, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<EndRecurringItemResponse> EndRecurringItem(EndRecurringItemRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var lastDue = read.PlanDay("last_due", request.LastDue, clock.Today(), "Enter the last date it is due.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var item = await LockAsync(id!.Value, ct);
        if (item.Version != request.Version) throw RpcErrors.Stale();
        if (lastDue < item.FirstDue) throw RpcErrors.Invalid("last_due", "This is before the first date it is due.");
        var amount = item.AmountNext(clock.Today());
        var before = Describe(item, amount);
        item.LastDue = lastDue;
        await SaveChangedAsync(item, before, Describe(item, amount), ct);
        await transaction.CommitAsync(ct);
        return new() { Item = await ToMessageAsync(item, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteRecurringItemResponse> DeleteRecurringItem(DeleteRecurringItemRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var item = await LockAsync(id, ct);
        if ((await occurrences.PaidAsync(item.FirstDue, ct)).Contains(id)) throw RpcErrors.Precondition("This has been paid at least once. End it instead.");
        changes.Record(RecordTypes.Recurring, id, "deleted", FieldChange.Between(Describe(item, item.AmountNext(clock.Today())), []));
        db.RecurringItems.Remove(item);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [AssistantMayRead]
    public override async Task<ListOccurrencesResponse> ListOccurrences(ListOccurrencesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var from = read.PlanDay("from", request.From, clock.Today(), "Enter a date.");
        var to = read.PlanDay("to", request.To, clock.Today(), "Enter a date.");
        if (to < from) read.Wrong("to", "This is before the first date.");
        else if (to?.DayNumber - from?.DayNumber > LongestPeriodDays) read.Wrong("to", "Choose at most two years.");
        var accountId = read.OptionalId("account_id", request.AccountId);
        var budgetId = read.OptionalId("budget_id", request.BudgetId);
        read.ThrowIfInvalid();

        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var due = await occurrences.BetweenAsync(from!.Value, to!.Value, ct);
        var budgets = budgetId is null ? null : await lines.AccountsAsync(ct);
        var hidden = request.OnMyCalendar && await current.GetAsync(ct) is { } me ? await HiddenAsync(me.Id, ct) : [];
        return new()
        {
            Occurrences =
            {
                due.Where(o => o.Item.Kind != RecurringKind.Bill || o.Item.CategoryId is not { } category || !hidden.Contains(category))
                    .Where(o => accountId is null || o.Item.AccountId == accountId || o.Item.OtherAccountId == accountId)
                    .Where(o => budgets is null || IsIn(o.Item.AccountId) || (o.Item.OtherAccountId is { } other && IsIn(other))).Select(ToMessage),
            },
        };

        bool IsIn(Guid id) => budgets!.TryGetValue(id, out var budget) && budget == budgetId;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SkipOccurrenceResponse> SkipOccurrence(SkipOccurrenceRequest request, ServerCallContext context) =>
        new() { Occurrence = await CorrectAsync(request.Id, request.Due, "skipped", _ => Task.FromResult<(ExceptionKind, Guid?)?>((ExceptionKind.Skipped, null)), context.CancellationToken) };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<MatchOccurrenceResponse> MatchOccurrence(MatchOccurrenceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var transactionId = RpcErrors.ParseId("transaction_id", request.TransactionId);
        return new()
        {
            Occurrence = await CorrectAsync(request.Id, request.Due, "matched", async item =>
            {
                var paid = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == transactionId, ct) ?? throw RpcErrors.NotFound("Transaction");
                var there = paid.AccountId == item.OtherAccountId;
                if (paid.AccountId != item.AccountId && !there) throw RpcErrors.Invalid("transaction_id", "Choose a transaction in one of this item's accounts.");
                if ((paid.AmountCents < 0) != ((item.Amounts[0].AmountCents < 0) != there)) throw RpcErrors.Invalid("transaction_id", "Choose a transaction that goes the same way as this item.");
                if (await db.Transactions.Where(t => t.Id == transactionId).ThatWentStraightThrough(db).AnyAsync(ct)) throw RpcErrors.Invalid("transaction_id", "This one went straight through its account, so it paid nothing. Undo that first.");
                return (ExceptionKind.PaidBy, transactionId);
            }, ct),
        };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ClearOccurrenceResponse> ClearOccurrence(ClearOccurrenceRequest request, ServerCallContext context) =>
        new() { Occurrence = await CorrectAsync(request.Id, request.Due, "cleared", _ => Task.FromResult<(ExceptionKind, Guid?)?>(null), context.CancellationToken) };

    /// <summary>Replaces what is stored about one date with a new correction, or with none.</summary>
    private async Task<Occurrence> CorrectAsync(
        string idText, Google.Type.Date? dueDate, string action, Func<RecurringItemEntity, Task<(ExceptionKind Kind, Guid? TransactionId)?>> correction, CancellationToken ct)
    {
        var read = new Fields();
        var id = read.Id("id", idText);
        var day = read.PlanDay("due", dueDate, clock.Today(), "Enter the date it is due.");
        read.ThrowIfInvalid();
        var due = day!.Value;
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var item = await LockAsync(id!.Value, ct);
        if (item.Schedule.CountBetween(due, due) == 0) throw RpcErrors.Invalid("due", "Nothing is due on this date.");
        var wanted = await correction(item);
        var stored = await db.RecurringExceptions.SingleOrDefaultAsync(x => x.ItemId == id && x.Due == due, ct);
        if (stored is null ? wanted is not null : wanted != (stored.Kind, stored.TransactionId))
        {
            if (wanted is null)
            {
                db.RecurringExceptions.Remove(stored!);
            }
            else
            {
                if (stored is null) db.RecurringExceptions.Add(stored = new RecurringExceptionEntity { ItemId = item.Id, Due = due });
                (stored.Kind, stored.TransactionId) = wanted.Value;
            }

            changes.Record(RecordTypes.Recurring, item.Id, action, [new("name", item.Name, item.Name), new("due", null, RecordedField.Date("due", due).Value)]);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (RpcErrors.IsDuplicate(ex))
            {
                throw RpcErrors.Precondition("This transaction was chosen for another date. Clear that one first.");
            }
        }

        await transaction.CommitAsync(ct);
        return ToMessage((await occurrences.BetweenAsync(due, due, ct)).Single(o => o.Item.Id == id));
    }

    /// <summary>Locks an item and loads it with everything it refers to. NOT_FOUND when it doesn't exist.</summary>
    private async Task<RecurringItemEntity> LockAsync(Guid id, CancellationToken ct)
    {
        await db.RecurringItems.Where(x => x.Id == id).ForUpdate().Select(x => x.Id).ToListAsync(ct);
        return await db.RecurringItems.Include(i => i.Account).Include(i => i.OtherAccount).Include(i => i.Category).Include(i => i.Person)
            .SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw RpcErrors.NotFound("Recurring item");
    }

    /// <summary>Saves an item's change, and forgets corrections to dates that are no longer due.</summary>
    private async Task SaveChangedAsync(RecurringItemEntity item, RecordedField[] before, RecordedField[] after, CancellationToken ct)
    {
        var fields = FieldChange.Between(before, after);
        if (fields.Count == 0) return;
        var corrections = await db.RecurringExceptions.Where(x => x.ItemId == item.Id).ToListAsync(ct);
        db.RecurringExceptions.RemoveRange(corrections.Where(x => item.Schedule.CountBetween(x.Due, x.Due) == 0));
        changes.Record(RecordTypes.Recurring, item.Id, "changed", fields);
        // Its amounts are in rows of their own: this moves the item's version when only they changed.
        db.Entry(item).Property(i => i.Name).IsModified = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>What has paid an item without anyone saying so.</summary>
    private async Task<IReadOnlyList<DueOccurrence>> PaymentsAsync(RecurringItemEntity item, CancellationToken ct)
    {
        var until = clock.Today().AddDays(occurrences.Match.DaysBefore);
        if (item.FirstDue > until) return [];
        return [.. (await occurrences.EnteredBetweenAsync(item.FirstDue, until, ct)).Where(o => o.Item.Id == item.Id).Select(o => o.Occurrence).Where(o => o is { State: OccurrenceState.Paid, Corrected: false })];
    }

    /// <summary>
    /// A date that was paid stays paid whatever the new amount: a payment that is no longer like it is stored as the one that paid
    /// it. Not when the item's text changed too and the payment hasn't got it, because then it was never this item's.
    /// </summary>
    private async Task KeepPaymentsAsync(RecurringItemEntity item, IReadOnlyList<DueOccurrence> before, bool textChanged, CancellationToken ct)
    {
        var still = (await PaymentsAsync(item, ct)).ToDictionary(o => o.Due);
        var lost = before.Where(o => item.Schedule.CountBetween(o.Due, o.Due) > 0
            && !(still.TryGetValue(o.Due, out var now) && (now.TransactionId, now.Other?.Id) == (o.TransactionId, o.Other?.Id))).ToList();
        if (lost.Count == 0) return;
        var ids = lost.Select(o => o.TransactionId!.Value).ToList();
        var known = textChanged ? await db.Transactions.Where(t => ids.Contains(t.Id) && t.MatchText.Contains(item.MatchText)).Select(t => t.Id).ToListAsync(ct) : ids;
        db.RecurringExceptions.AddRange(lost.Where(o => known.Contains(o.TransactionId!.Value))
            .Select(o => new RecurringExceptionEntity { ItemId = item.Id, Due = o.Due, Kind = ExceptionKind.PaidBy, TransactionId = o.TransactionId }));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Makes an amount the item's from a date on, in place of any that were to start then or later.</summary>
    private static RecurringAmountEntity SetAmount(RecurringItemEntity item, DateOnly from, long cents, bool varies)
    {
        if (cents < 0 != item.Amounts[0].AmountCents < 0) throw RpcErrors.Invalid("amount_cents", "Money in can't become money out, or the other way round. End this and add a new one.");
        if (item.Amounts.Where(a => a.From < from).MaxBy(a => a.From) is { } going && (going.AmountCents, going.Varies) == (cents, varies))
        {
            // Back to what it was before, which then simply goes on.
            item.Amounts.RemoveAll(a => a.From >= from);
            return going;
        }

        item.Amounts.RemoveAll(a => a.From > from);
        var amount = item.Amounts.Find(a => a.From == from);
        if (amount is null) item.Amounts.Add(amount = new() { ItemId = item.Id, From = from });
        (amount.AmountCents, amount.Varies) = (cents, varies);
        return amount;
    }

    /// <summary>What a create or update asks for, as it came.</summary>
    private sealed record Asked(
        string Name, RecurringKind Kind, string AccountId, string OtherAccountId, string CategoryId, string PersonId, long AmountCents,
        bool Varies, Contracts.V1.Frequency Frequency, Google.Type.Date? FirstDue, Google.Type.Date? LastDue, string MatchText, string TimeZone, int? RemindDays);

    /// <summary>
    /// Checks everything asked for, then puts it in the item. What the item already refers to may be closed or archived since;
    /// anything new may not. The amount is only checked.
    /// </summary>
    /// <param name="locked">Whether something has paid it already, so that when it is due and its accounts stay as they are.</param>
    private async Task ApplyAsync(RecurringItemEntity item, Asked asked, bool locked, CancellationToken ct)
    {
        var (read, today) = (new Fields(), clock.Today());
        var name = read.Line("name", asked.Name, RecurringItemEntity.NameMax, "Enter a name.");
        var text = MatchText.From(read.Line("match_text", asked.MatchText, RecurringItemEntity.TextMax, "Enter some text that its transactions contain."));
        if (text.Length > RecurringItemEntity.TextMax) read.Wrong("match_text", $"Use at most {RecurringItemEntity.TextMax} characters.");
        var kind = asked.Kind;
        if (kind is not (RecurringKind.Income or RecurringKind.Bill or RecurringKind.Transfer)) read.Wrong("kind", "Choose income, bill or transfer.");
        var frequency = Frequencies.FromProto(asked.Frequency);
        if (frequency is null or Frequency.Once) read.Wrong("frequency", "Choose how often it comes.");
        var firstDue = read.PlanDay("first_due", asked.FirstDue, today, "Enter the first date it is due.");
        var lastDue = read.PlanDay("last_due", asked.LastDue, today);
        if (lastDue < firstDue) read.Wrong("last_due", "This is before the first date it is due.");
        if (locked)
        {
            const string Dates = "This has payments already. To change when it is due, end it and add a new one.", Accounts = "This has payments already. To change its accounts, end it and add a new one.";
            if (frequency is { } often && often != Frequency.Once && often != item.Frequency) read.Wrong("frequency", Dates);
            if (firstDue is { } first && first != item.FirstDue) read.Wrong("first_due", Dates);
            if (Guid.TryParse(asked.AccountId, out var into) && into != item.AccountId) read.Wrong("account_id", Accounts);
            if (Guid.TryParse(asked.OtherAccountId, out var end) && end != item.OtherAccountId) read.Wrong("other_account_id", Accounts);
        }

        read.Cents("amount_cents", asked.AmountCents);
        if (asked.AmountCents == 0) read.Wrong("amount_cents", "Enter an amount.");
        else if (kind == RecurringKind.Income && asked.AmountCents < 0) read.Wrong("amount_cents", "Income is money in, so its amount is more than zero.");
        else if (kind == RecurringKind.Bill && asked.AmountCents > 0) read.Wrong("amount_cents", "A bill is money out, so its amount is less than zero.");

        var account = read.Id("account_id", asked.AccountId) is { } accountId ? await AccountAsync("account_id", accountId, item.AccountId) : null;
        if (account is not null && account.Source != BalanceSource.Transactions) read.Wrong("account_id", "Choose an account whose balance comes from transactions.");

        AccountEntity? other = null;
        CategoryEntity? category = null;
        PersonEntity? person = null;
        if (kind == RecurringKind.Transfer)
        {
            if (read.Id("other_account_id", asked.OtherAccountId) is { } otherId) other = await AccountAsync("other_account_id", otherId, item.OtherAccountId);
            if (other is not null && other.Id == account?.Id) read.Wrong("other_account_id", "Choose two different accounts.");
            if (asked.CategoryId.Length > 0) read.Wrong("category_id", "A transfer has no category.");
        }
        else
        {
            if (asked.OtherAccountId.Length > 0) read.Wrong("other_account_id", "Only a transfer has another account.");
            if (read.Id("category_id", asked.CategoryId) is { } categoryId)
            {
                category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, ct);
                var wanted = kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending;
                if (category is null || (category.Archived && category.Id != item.CategoryId)) read.Wrong("category_id", "Choose a category that isn't archived.");
                else if (category.Kind != wanted) read.Wrong("category_id", kind == RecurringKind.Income ? "Choose an income category." : "Choose a spending category.");
            }
        }

        if (read.OptionalId("person_id", asked.PersonId) is { } personId)
        {
            person = await db.People.SingleOrDefaultAsync(p => p.Id == personId, ct);
            if (kind != RecurringKind.Income) read.Wrong("person_id", "Only income has a person.");
            else if (person is null) read.Wrong("person_id", "This person doesn't exist.");
        }

        var zone = asked.TimeZone.Trim();
        // One it already has stays, should a newer list of zones leave it out.
        if (zone.Length > 0 && zone != item.TimeZone && !Foyer.Setting.TimeZones.Contains(zone)) read.Wrong("time_zone", "There is no such time zone. Choose one from the list.");

        if (asked.RemindDays is not (null or (>= RecurringItemEntity.RemindBySize and <= RecurringItemEntity.RemindDaysMax))) read.Wrong("remind_days", $"Choose at most {RecurringItemEntity.RemindDaysMax} days.");
        else if (asked.RemindDays is not (null or RecurringItemEntity.RemindBySize) && kind != RecurringKind.Bill) read.Wrong("remind_days", "Only a bill has reminders.");

        read.ThrowIfInvalid();
        // Left out, it stays as it is: whoever changes something else needn't know of it.
        item.RemindDays = kind != RecurringKind.Bill || asked.RemindDays == RecurringItemEntity.RemindBySize ? null : (short?)asked.RemindDays ?? item.RemindDays;
        (item.Name, item.Kind, item.MatchText, item.TimeZone) = (name, kind, text, zone.Length > 0 ? zone : null);
        (item.AccountId, item.Account, item.OtherAccountId, item.OtherAccount) = (account!.Id, account, other?.Id, other);
        (item.CategoryId, item.Category, item.PersonId, item.Person) = (category?.Id, category, person?.Id, person);
        (item.Frequency, item.FirstDue, item.LastDue) = (frequency!.Value, firstDue!.Value, lastDue);

        async Task<AccountEntity?> AccountAsync(string field, Guid id, Guid? already)
        {
            var found = await db.Accounts.SingleOrDefaultAsync(a => a.Id == id, ct);
            if (found is null) read.Wrong(field, "This account doesn't exist.");
            else if (found.ClosedOn is not null && found.Id != already) read.Wrong(field, "Choose an account that is open.");
            return found;
        }
    }

    /// <summary>What the change record keeps about a recurring item.</summary>
    private static RecordedField[] Describe(RecurringItemEntity item, RecurringAmountEntity amount) => [.. Describe(item), .. Describe(amount)];

    private static RecordedField[] Describe(RecurringAmountEntity amount) =>
        [RecordedField.Cents("amount_cents", amount.AmountCents), new("varies", amount.Varies ? "Yes" : "No")];

    /// <summary>An item apart from its amount.</summary>
    private static RecordedField[] Describe(RecurringItemEntity item) =>
    [
        new("name", item.Name),
        new("kind", item.Kind.ToString()),
        new("account", item.Account.Name),
        new("other_account", item.OtherAccount?.Name),
        new("category", item.Category?.Name),
        new("person", item.Person?.DisplayName),
        new("frequency", item.Frequency.Words()),
        RecordedField.Date("first_due", item.FirstDue),
        RecordedField.Date("last_due", item.LastDue),
        new("match_text", item.MatchText),
        new("time_zone", item.TimeZone),
        new("remind", item.RemindDays switch { null => null, RecurringItemEntity.NeverRemind => "Never", 0 => "On the day", 1 => "1 day before", { } days => $"{days} days before" }),
    ];

    private async Task<RecurringItem> ToMessageAsync(RecurringItemEntity item, CancellationToken ct) =>
        ToMessage(item, await occurrences.PastAsync([item], ct), occurrences.NextUnpaid(item, await occurrences.SettledAsync(ct)));

    private RecurringItem ToMessage(RecurringItemEntity item, PastPayments past, DateOnly? unpaid)
    {
        var (schedule, amount) = (item.Schedule, item.AmountOn(unpaid ?? clock.Today()));
        var message = new RecurringItem
        {
            Id = item.Id.ToString(),
            Name = item.Name,
            Kind = item.Kind,
            AccountId = item.AccountId.ToString(),
            OtherAccountId = item.OtherAccountId?.ToString() ?? "",
            CategoryId = item.CategoryId?.ToString() ?? "",
            PersonId = item.PersonId?.ToString() ?? "",
            AmountCents = amount.AmountCents,
            Varies = amount.Varies,
            Frequency = item.Frequency.ToProto(),
            FirstDue = item.FirstDue.ToProto(),
            LastDue = item.LastDue.ToProto(),
            MatchText = item.MatchText,
            NextDue = schedule.NextAfter(clock.Today().AddDays(-1)).ToProto(),
            WeeklyCents = BudgetCalendar.WeeklyEquivalent(Math.Abs(amount.AmountCents), schedule.PerYear, amount.AmountCents < 0),
            Version = item.Version,
            Amounts = { item.Amounts.OrderBy(a => a.From).Select(a => new RecurringAmount { From = a.From.ToProto(), AmountCents = a.AmountCents, Varies = a.Varies }) },
            HasPayments = past.Paid.Contains(item.Id),
            NextUnpaid = unpaid.ToProto(),
            TimeZone = item.TimeZone ?? "",
        };
        if (item.RemindDays is { } days) message.RemindDays = days;
        if (past.Last.GetValueOrDefault(item.Id) is { } last) (message.LastPaidOn, message.LastPaidCents) = (last.On.ToProto(), last.Cents);
        return message;
    }

    private static RecurringSuggestion ToMessage(FoundSuggestion found)
    {
        var suggestion = found.Suggestion;
        return new()
        {
            Kind = found.Kind,
            AccountId = suggestion.AccountId.ToString(),
            OtherAccountId = suggestion.OtherAccountId?.ToString() ?? "",
            Key = suggestion.Key,
            MatchText = suggestion.Text,
            CategoryId = found.CategoryId?.ToString() ?? "",
            Frequency = suggestion.Frequency.ToProto(),
            AmountCents = suggestion.AmountCents,
            Varies = suggestion.Varies,
            NextDue = suggestion.NextDue.ToProto(),
            SameDayCount = suggestion.SameDay,
            Evidence = { suggestion.Evidence.Select(s => new SuggestionEvidence { TransactionId = s.Id.ToString(), Date = s.Date.ToProto(), AmountCents = s.AmountCents }) },
        };
    }

    internal static Occurrence ToMessage(ItemOccurrence due)
    {
        var (item, occurrence) = due;
        var message = new Occurrence
        {
            ItemId = item.Id.ToString(),
            Due = occurrence.Due.ToProto(),
            Name = item.Name,
            Kind = item.Kind,
            AccountId = item.AccountId.ToString(),
            OtherAccountId = item.OtherAccountId?.ToString() ?? "",
            CategoryId = item.CategoryId?.ToString() ?? "",
            PlannedCents = occurrence.PlannedCents,
            State = occurrence.State,
            TransactionId = occurrence.TransactionId?.ToString() ?? "",
            PaidOn = occurrence.PaidOn.ToProto(),
            Corrected = occurrence.Corrected,
            InAccount = occurrence.InAccount,
            InOtherAccount = occurrence.Other is not null,
            EnteredOn = occurrence.State == OccurrenceState.Paid ? null : occurrence.Ahead?.PaidOn.ToProto(),
            TimeZone = item.TimeZone ?? "",
        };
        if (occurrence.ActualCents is { } actual) message.ActualCents = actual;
        return message;
    }
}
