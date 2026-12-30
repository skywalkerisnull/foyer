using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Holdings;
using Prospera.Server.Imports;
using Prospera.Server.Infrastructure;
using Prospera.Server.Reconciliations;
using Prospera.Server.Savings;

namespace Prospera.Server.Accounts;

/// <summary>Accounts, who owns them, and their recorded values. Every write locks the account's row first.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class AccountGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, AccountBalances balances, HouseholdClock clock, PersonClock theirs)
    : AccountService.AccountServiceBase
{
    [AssistantMayRead]
    public override async Task<ListAccountsResponse> ListAccounts(ListAccountsRequest request, ServerCallContext context)
    {
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Shares).ThenInclude(s => s.Person)
            .Where(a => request.IncludeClosed || a.ClosedOn == null).OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(context.CancellationToken);
        var today = await balances.DetailAsync(db.Accounts, clock.Today(), context.CancellationToken);
        var names = await db.OnlyNamesAsync(context.CancellationToken);
        var linked = await db.LinkedAsync([.. accounts.Select(a => a.Id)], context.CancellationToken);
        return new() { Accounts = { accounts.Select(a => ToMessage(a, today.GetValueOrDefault(a.Id), names.Contains(a.Id), linked[a.Id].On(clock.Today()))) } };
    }

    public override async Task<GetAccountResponse> GetAccount(GetAccountRequest request, ServerCallContext context)
    {
        var id = RpcErrors.ParseId("id", request.Id);
        var account = await db.Accounts.AsNoTracking().Include(a => a.Shares).ThenInclude(s => s.Person)
            .SingleOrDefaultAsync(a => a.Id == id, context.CancellationToken) ?? throw RpcErrors.NotFound("Account");
        return new() { Account = await ToMessageAsync(account, context.CancellationToken) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreateAccountResponse> CreateAccount(CreateAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        return new() { Account = await ToMessageAsync(await AddAsync(request, ct), ct) };
    }

    /// <summary>Checks, adds and saves an account. The caller has required a linked person.</summary>
    internal async Task<AccountEntity> AddAsync(CreateAccountRequest request, CancellationToken ct)
    {
        var details = await ReadAsync(request.Name, request.Institution, request.Kind, request.LastFour, request.Source,
            request.OpeningDate, request.OpeningBalanceCents, request.Owners, ct);

        var account = new AccountEntity { Id = Guid.CreateVersion7(), Name = "", Institution = "", OpeningDate = clock.Today() };
        Apply(details, account);
        db.Accounts.Add(account);
        changes.Record(RecordTypes.Account, account.Id, "created", FieldChange.Between([], Describe(account)));
        await db.SaveChangesAsync(ct);
        return account;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateAccountResponse> UpdateAccount(UpdateAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        var details = await ReadAsync(request.Name, request.Institution, request.Kind, request.LastFour, request.Source,
            request.OpeningDate, request.OpeningBalanceCents, request.Owners, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await MovedOpenings.LockAsync(db, id, ct);
        // The loans it is an offset of are locked with it, in the one order: it may stop being one.
        var loans = details.Kind == AccountKind.Offset ? [] : await db.AccountOffsets.Where(o => o.OffsetId == id).Select(o => o.LoanId).ToListAsync(ct);
        var account = (await db.LockAccountsAsync([id, .. loans], ct)).GetValueOrDefault(id) ?? throw RpcErrors.NotFound("Account");
        if (account.Version != request.Version) throw RpcErrors.Stale();
        account.RequireOpen();
        var before = Describe(account);
        // A goal counts up on money and down on a debt.
        if (details.Kind != account.Kind && (!details.Kind.CanHaveGoal() || details.Kind.IsDebt() != account.Kind.IsDebt()) && await db.Goals.AnyAsync(g => g.AccountId == id, ct))
        {
            throw RpcErrors.Invalid("kind", $"It has a goal, which needs {(account.Kind.IsDebt() ? "a debt" : "an account that holds money")}. Delete the goal first.");
        }

        var earliest = await EarliestEntryAsync(id, ct);
        // Between values and holdings nothing is lost: the values stay, and are its history up to its first entry.
        var toOrFromHoldings = details.Source is BalanceSource.Values or BalanceSource.Holdings && account.Source is BalanceSource.Values or BalanceSource.Holdings;
        if (toOrFromHoldings && account.Source == BalanceSource.Holdings && details.Source != account.Source && await HasHoldingEntriesAsync(id, ct))
        {
            throw RpcErrors.Precondition("This account has holdings. Delete their entries first, and its recorded values count again.");
        }

        if (earliest is not null && details.Source != account.Source && !toOrFromHoldings)
        {
            throw RpcErrors.Precondition("This account has transactions or values, so where its balance comes from is fixed.");
        }

        if (details.Source != account.Source && !toOrFromHoldings && await db.Transactions.AnyAsync(t => t.TransferAccountId == id, ct))
        {
            throw RpcErrors.Precondition("A transfer is marked to or from this account, so where its balance comes from is fixed.");
        }

        if (details.Source == BalanceSource.Transactions && earliest < details.OpeningDate)
        {
            throw RpcErrors.Precondition("This account has transactions or values before that opening date.");
        }

        var (openedOn, opened, was) = (account.OpeningDate, account.OpeningBalanceCents, account.Kind);
        Apply(details, account);
        if (request.NoInterest && !account.Kind.HoldsCash()) throw RpcErrors.Invalid("no_interest", "Only an account that holds cash can be paid no interest.");
        account.NoInterest = account.Kind.HoldsCash() && (request.HasNoInterest ? request.NoInterest : account.NoInterest);
        if (account.Source == BalanceSource.Transactions && account.OpeningDate == openedOn && account.OpeningBalanceCents != opened)
        {
            await MovedOpenings.CorrectedAsync(db, account, opened, ct);
            // How long the bank's balance has differed is counted anew from a correction: what differs next is something else.
            await db.FeedAccounts.Where(f => f.AccountId == id).ExecuteUpdateAsync(set => set.SetProperty(f => f.OffSince, (DateOnly?)null).SetProperty(f => f.OffCount, 0), ct);
        }

        var fields = FieldChange.Between(before, Describe(account));
        if (fields.Count > 0)
        {
            // Shares are rows of their own: this moves the account's version when only they changed.
            db.Entry(account).Property(a => a.Name).IsModified = true;
            changes.Record(RecordTypes.Account, id, "changed", fields);
            // An everyday account can be an offset too, so any other change to it leaves that alone.
            if (account.Kind != was && account.Kind != AccountKind.Offset) await EndOffsetsAsync(id, loans, ct);
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new() { Account = await ToMessageAsync(account, ct) };
    }

    /// <summary>
    /// Ends the times that an account is an offset the night before today, when it becomes another kind of account. What it was until then stays, so
    /// old interest is still checked with it.
    /// </summary>
    private async Task EndOffsetsAsync(Guid id, List<Guid> locked, CancellationToken ct)
    {
        var today = clock.Today();
        var open = await db.AccountOffsets.Where(o => o.OffsetId == id && (o.To == null || o.To >= today)).Select(o => o.LoanId).Distinct().ToListAsync(ct);
        if (open.Count == 0) return;
        if (open.Except(locked).Any()) throw RpcErrors.Stale();
        var names = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        foreach (var terms in await db.AccountTerms.Include(t => t.Offsets).Where(t => open.Contains(t.AccountId)).ToListAsync(ct))
        {
            var before = terms.Offsets.InWords(names);
            foreach (var one in terms.Offsets.Where(o => o.OffsetId == id && !(o.To < today)).ToList())
            {
                if (one.From >= today) terms.Offsets.Remove(one);
                else one.To = today.AddDays(-1);
            }

            // This moves the version of the loan's terms.
            db.Entry(terms).Property(t => t.Kind).IsModified = true;
            changes.Record(RecordTypes.Account, terms.AccountId, "terms_changed", [new("offset_accounts", before, terms.Offsets.InWords(names))]);
        }
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CloseAccountResponse> CloseAccount(CloseAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        var closedOn = read.PastDay("closed_on", request.ClosedOn, await theirs.LatestAsync(ct)) ?? clock.Today();
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = (await LockAsync(id, request.Version, ct)).RequireOpen();
        if (account.Source == BalanceSource.Transactions && closedOn < account.OpeningDate)
        {
            throw RpcErrors.Invalid("closed_on", "This is before the account's opening date.");
        }

        if (await HasEntriesAfterAsync(id, closedOn, ct)) throw RpcErrors.Precondition("This account has transactions or values after that date.");
        var balance = (await balances.DetailAsync(db.Accounts.Where(a => a.Id == id), closedOn, ct)).GetValueOrDefault(id);
        if (balance is { Cents: not 0 }) throw RpcErrors.Precondition("The account's balance must be zero on the day it closes.");
        // Units worth nothing are still held.
        if (account.Source == BalanceSource.Holdings && (await db.HoldingBooksAsync([id], onlyOn: closedOn, ct)).In(id).Any(h => h.Line.UnitsOn(closedOn) > 0))
        {
            throw RpcErrors.Precondition("The account still holds units on that day, though they are worth nothing. Enter where they went first, or correct them to none.");
        }

        account.ClosedOn = closedOn;
        // Its opening date says nothing while its balance comes from holdings, and it may not be after the last day.
        if (account.Source == BalanceSource.Holdings && account.OpeningDate > closedOn) account.OpeningDate = closedOn;
        changes.Record(RecordTypes.Account, id, "closed", FieldChange.Between([RecordedField.Date("closed_on", null)], [RecordedField.Date("closed_on", closedOn)]));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Account = await ToMessageAsync(account, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ReopenAccountResponse> ReopenAccount(ReopenAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await LockAsync(id, request.Version, ct);
        if (account.ClosedOn is { } closedOn)
        {
            account.ClosedOn = null;
            changes.Record(RecordTypes.Account, id, "reopened",
                [.. FieldChange.Between([RecordedField.Date("closed_on", closedOn)], [RecordedField.Date("closed_on", null)]), .. await MovedOffsetsAsync(id, ct)]);
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new() { Account = await ToMessageAsync(account, ct) };
    }

    /// <summary>The offset accounts that other loans took from a loan while it was closed: it is reopened without them.</summary>
    private async Task<IEnumerable<FieldChange>> MovedOffsetsAsync(Guid id, CancellationToken ct)
    {
        var closed = await db.Changes.Where(c => c.RecordId == id && c.Action == "closed").MaxAsync(c => (long?)c.Id, ct);
        var moves = await db.Changes.AsNoTracking().Include(c => c.Fields).Where(c => c.RecordId == id && (c.Action == "offset_moved" || c.Action == "offset_returned") && c.Id > closed).OrderBy(c => c.Id).ToListAsync(ct);
        var gone = new List<(string? Offsets, string? Loan)>();
        foreach (var move in moves)
        {
            var offsets = move.Fields.Single(f => f.Field == "offset_accounts");
            if (move.Action == "offset_moved") gone.Add((offsets.Old, move.Fields.Single(f => f.Field == "moved_to").New));
            // It was undone, so the loan has them again.
            else if (gone.FindLastIndex(g => g.Offsets == offsets.New) is >= 0 and var at) gone.RemoveAt(at);
        }

        return gone.Select(g => new FieldChange("without_offset", null, $"{g.Offsets}, now with {g.Loan}"));
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteAccountResponse> DeleteAccount(DeleteAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Its imports go with it, and a confirm locks its import before the account: the same order here, or the two could deadlock.
        var imports = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM imports WHERE account_id = {id} ORDER BY id FOR UPDATE").ToListAsync(ct);
        var reports = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM share_reports WHERE account_id = {id} ORDER BY id FOR UPDATE").ToListAsync(ct);
        var account = (await db.LockAccountAsync(id, ct)).RequireOpen();
        // A file uploaded between the two locks isn't held. None can be from here on.
        if (await db.Imports.AnyAsync(i => i.AccountId == id && !imports.Contains(i.Id), ct)) throw RpcErrors.Stale();
        if (await db.ShareReports.AnyAsync(r => r.AccountId == id && !reports.Contains(r.Id), ct)) throw RpcErrors.Stale();
        if (await EarliestEntryAsync(id, ct) is not null) throw RpcErrors.Precondition("This account has transactions or values. Close it instead.");
        changes.Record(RecordTypes.Account, id, "deleted", FieldChange.Between(Describe(account), []));
        db.Accounts.Remove(account);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (RpcErrors.IsBrokenReference(ex))
        {
            throw RpcErrors.Precondition("A rule, a transfer, the budget, a goal or another account's forecast details use this account. Change that first.");
        }

        await transaction.CommitAsync(ct);
        return new();
    }

    /// <summary>
    /// Deletes an account that was only ever there for some bank files, in the caller's transaction, which has locked it. It stays, and false is returned, when
    /// anything else is on it: an entry, a file of another time, its place in the budget, a reconciliation even if unfinished, or something that uses it.
    /// </summary>
    internal async Task<bool> DeleteUnusedAsync(Guid id, Guid batch, CancellationToken ct)
    {
        if (await EarliestEntryAsync(id, ct) is not null || await db.Imports.AnyAsync(i => i.AccountId == id && i.BatchId != batch && i.State != ImportState.Discarded, ct)
            || await db.BudgetAccounts.AnyAsync(b => b.AccountId == id, ct) || await db.Reconciliations.AnyAsync(r => r.AccountId == id, ct)) return false;
        db.ChangeTracker.Clear();
        var account = await db.Accounts.Include(a => a.Shares).ThenInclude(s => s.Person).SingleAsync(a => a.Id == id, ct);
        if (account.ClosedOn is not null) return false;
        changes.Record(RecordTypes.Account, id, "deleted", FieldChange.Between(Describe(account), []));
        db.Accounts.Remove(account);
        try
        {
            // Refused, this goes back to where it was before the save, and the caller's transaction goes on.
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (RpcErrors.IsBrokenReference(ex))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public override async Task<ListValuesResponse> ListValues(ListValuesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw RpcErrors.NotFound("Account");
        var values = await db.RecordedValues.AsNoTracking().Where(v => v.AccountId == id).OrderByDescending(v => v.Date).ToListAsync(ct);
        return new() { Values = { await ToMessagesAsync(account, values, ct) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RecordValueResponse> RecordValue(RecordValueRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        var read = new Fields();
        var day = read.PastDay("date", request.Date, await theirs.LatestAsync(ct), "Enter a date.");
        var cents = read.Cents("amount_cents", request.AmountCents);
        read.ThrowIfInvalid();
        var date = day!.Value;
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = (await db.LockAccountAsync(id, ct)).RequireOpen();
        if (account.Source == BalanceSource.Holdings) throw RpcErrors.Precondition("This account's balance comes from what it holds. Enter a price or a buy instead.");
        if (account.Source == BalanceSource.Transactions && date < account.OpeningDate)
        {
            throw RpcErrors.Invalid("date", "This is before the account's opening date.");
        }

        var value = await db.RecordedValues.SingleOrDefaultAsync(v => v.AccountId == id && v.Date == date, ct);
        if (value?.AmountCents != cents)
        {
            await RequireNotReconciledAsync(id, date, ct);
            // The date is always kept, though it is what stays the same: without it nobody could tell which value this was.
            changes.Record(RecordTypes.Account, id, "value_recorded",
            [
                new("date", value is null ? null : RecordedField.Date("date", date).Value, RecordedField.Date("date", date).Value),
                .. FieldChange.Between([RecordedField.Cents("amount_cents", value?.AmountCents)], [RecordedField.Cents("amount_cents", cents)]),
            ]);
            if (value is null) db.RecordedValues.Add(value = new RecordedValueEntity { AccountId = id, Date = date });
            value.AmountCents = cents;
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new() { Value = (await ToMessagesAsync(account, [value], ct)).Single() };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteValueResponse> DeleteValue(DeleteValueRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        var read = new Fields();
        var date = read.Day("date", request.Date, "Enter a date.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        (await db.LockAccountAsync(id, ct)).RequireOpen();
        var value = await db.RecordedValues.SingleOrDefaultAsync(v => v.AccountId == id && v.Date == date, ct) ?? throw RpcErrors.NotFound("Value");
        changes.Record(RecordTypes.Account, id, "value_deleted",
            FieldChange.Between([RecordedField.Date("date", value.Date), RecordedField.Cents("amount_cents", value.AmountCents)], []));
        await RequireNotReconciledAsync(id, value.Date, ct);
        db.RecordedValues.Remove(value);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    /// <summary>A reconciled statement's balance stays as it was reconciled, until that is undone.</summary>
    private async Task RequireNotReconciledAsync(Guid id, DateOnly date, CancellationToken ct)
    {
        if (await db.Reconciliations.AnyAsync(r => r.AccountId == id && r.IsFinished && r.StatementDate == date, ct))
        {
            throw RpcErrors.Precondition("This date's balance is from a reconciled statement. Undo that reconciliation to change it.");
        }
    }

    private async Task<AccountEntity> LockAsync(Guid id, uint version, CancellationToken ct)
    {
        var account = await db.LockAccountAsync(id, ct);
        return account.Version == version ? account : throw RpcErrors.Stale();
    }

    private Task<bool> HasHoldingEntriesAsync(Guid id, CancellationToken ct) => db.HoldingEntries.AnyAsync(e => e.AccountId == id || e.OtherAccountId == id, ct);

    /// <summary>The date of the account's first transaction, value or holding's entry; null when it has none.</summary>
    private async Task<DateOnly?> EarliestEntryAsync(Guid id, CancellationToken ct)
    {
        var entry = await db.HoldingEntries.Where(e => e.AccountId == id || e.OtherAccountId == id).MinAsync(e => (DateOnly?)e.Date, ct);
        var value = await db.RecordedValues.Where(v => v.AccountId == id).MinAsync(v => (DateOnly?)v.Date, ct);
        var transaction = await db.Transactions.Where(t => t.AccountId == id).MinAsync(t => (DateOnly?)t.Date, ct);
        return new[] { value, transaction, entry }.Min();
    }

    private async Task<bool> HasEntriesAfterAsync(Guid id, DateOnly date, CancellationToken ct) =>
        await db.RecordedValues.AnyAsync(v => v.AccountId == id && v.Date > date, ct)
        || await db.Transactions.AnyAsync(t => t.AccountId == id && t.Date > date, ct)
        || await db.HoldingEntries.AnyAsync(e => (e.AccountId == id || e.OtherAccountId == id) && e.Date > date, ct);

    /// <summary>What a create or update asks for, once every field is known to be right.</summary>
    private sealed record Details(
        string Name, string Institution, AccountKind Kind, string? LastFour, BalanceSource Source,
        DateOnly? OpeningDate, long OpeningBalanceCents, IReadOnlyList<(PersonEntity Person, int BasisPoints)> Owners);

    private async Task<Details> ReadAsync(
        string name, string institution, AccountKind kind, string lastFour, BalanceSource source,
        Google.Type.Date? openingDate, long openingBalanceCents, IReadOnlyList<AccountOwner> owners, CancellationToken ct)
    {
        var read = new Fields();
        name = read.Line("name", name, AccountEntity.NameMax, "Enter a name.");
        institution = read.Line("institution", institution, AccountEntity.InstitutionMax);
        lastFour = lastFour.Trim();
        if (lastFour.Length > 0 && (lastFour.Length != 4 || !lastFour.All(char.IsAsciiDigit))) read.Wrong("last_four", "Enter the last four digits, or leave this empty.");

        if (kind == AccountKind.Unspecified || !Enum.IsDefined(kind))
        {
            read.Wrong("kind", "Choose what the account is.");
        }
        else
        {
            var sources = kind.Sources();
            if (source == BalanceSource.Unspecified && sources.Count == 1) source = sources[0];
            if (!sources.Contains(source) && !(source == BalanceSource.Holdings && kind.CanHaveHoldings()))
            {
                read.Wrong("source", sources.Count > 1 ? "Choose where the balance comes from." : "This kind of account doesn't take its balance from there.");
            }
        }

        var fromValues = source is BalanceSource.Values or BalanceSource.Holdings;
        var opening = read.PastDay("opening_date", openingDate, await theirs.LatestAsync(ct), fromValues ? null : "Enter the opening date.");
        read.Cents("opening_balance_cents", openingBalanceCents);
        if (fromValues && openingBalanceCents != 0) read.Wrong("opening_balance_cents", "This kind of account has no opening balance. Record a value instead.");

        var shares = await ReadOwnersAsync(read, owners, ct);
        read.ThrowIfInvalid();
        return new(name, institution, kind, lastFour.Length == 0 ? null : lastFour, source, opening, openingBalanceCents, shares);
    }

    private async Task<IReadOnlyList<(PersonEntity Person, int BasisPoints)>> ReadOwnersAsync(Fields read, IReadOnlyList<AccountOwner> owners, CancellationToken ct)
    {
        const string field = "owners";
        if (owners.Count == 0)
        {
            read.Wrong(field, "Choose at least one owner.");
            return [];
        }

        if (owners.Any(o => o.BasisPoints is < 1 or > OwnershipShares.Whole) || owners.Sum(o => (long)o.BasisPoints) != OwnershipShares.Whole)
        {
            read.Wrong(field, "The owners' shares must each be more than zero and total 100%.");
        }

        var ids = owners.Select(o => Guid.TryParse(o.PersonId, out var id) ? id : Guid.Empty).ToList();
        if (ids.Distinct().Count() != ids.Count) read.Wrong(field, "Choose each owner once.");
        var people = await db.People.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        if (ids.Any(id => !people.ContainsKey(id)))
        {
            read.Wrong(field, "One of these people doesn't exist.");
            return [];
        }

        return [.. owners.Select((o, i) => (people[ids[i]], o.BasisPoints))];
    }

    private static void Apply(Details details, AccountEntity account)
    {
        (account.Name, account.Institution, account.Kind, account.LastFour) = (details.Name, details.Institution, details.Kind, details.LastFour);
        (account.Source, account.OpeningBalanceCents) = (details.Source, details.OpeningBalanceCents);
        account.OpeningDate = details.OpeningDate ?? account.OpeningDate;

        account.Shares.RemoveAll(s => details.Owners.All(o => o.Person.Id != s.PersonId));
        foreach (var (person, basisPoints) in details.Owners)
        {
            var share = account.Shares.Find(s => s.PersonId == person.Id);
            if (share is null) account.Shares.Add(share = new AccountShareEntity { AccountId = account.Id, PersonId = person.Id, Person = person });
            share.BasisPoints = basisPoints;
        }
    }

    /// <summary>What the change record keeps about an account.</summary>
    private static RecordedField[] Describe(AccountEntity account) =>
    [
        new("name", account.Name),
        new("institution", account.Institution.Length == 0 ? null : account.Institution),
        new("kind", account.Kind.ToString()),
        new("last_four", account.LastFour),
        new("source", account.Source.ToString()),
        RecordedField.Date("opening_date", account.OpeningDate),
        RecordedField.Cents("opening_balance_cents", account.OpeningBalanceCents),
        new(PaidRatesGrpcService.NoInterest, account.NoInterest ? PaidRatesGrpcService.Yes : null),
        new("owners", string.Join(", ", InOrder(account.Shares).Select(s => $"{s.Person.DisplayName} {Percent(s.BasisPoints)}"))),
    ];

    /// <summary>6667 as 66.67%, 5000 as 50%.</summary>
    private static string Percent(int basisPoints) =>
        basisPoints % 100 == 0 ? $"{basisPoints / 100}%" : $"{basisPoints / 100}.{$"{basisPoints % 100:00}".TrimEnd('0')}%";

    private static IEnumerable<AccountShareEntity> InOrder(IEnumerable<AccountShareEntity> shares) =>
        shares.OrderBy(s => s.Person.CreatedAt).ThenBy(s => s.PersonId);

    /// <summary>
    /// The values as messages. When the account's balance comes from transactions, each has what they give for its date.
    /// </summary>
    private async Task<IReadOnlyList<RecordedValue>> ToMessagesAsync(AccountEntity account, IReadOnlyList<RecordedValueEntity> values, CancellationToken ct)
    {
        var calculated = new Dictionary<DateOnly, long>();
        if (account.Source == BalanceSource.Transactions && values.Count > 0)
        {
            // One sum a day, added up here: not a query for each value.
            var last = values.Max(v => v.Date);
            var days = new Queue<(DateOnly Date, long Cents)>((await db.Transactions.Where(t => t.AccountId == account.Id && t.Date <= last)
                .GroupBy(t => t.Date).Select(g => new { Date = g.Key, Cents = g.Sum(t => t.AmountCents) }).OrderBy(d => d.Date).ToListAsync(ct)).Select(d => (d.Date, d.Cents)));
            var balance = account.OpeningBalanceCents;
            foreach (var date in values.Select(v => v.Date).Order())
            {
                while (days.TryPeek(out var day) && day.Date <= date) balance += days.Dequeue().Cents;
                calculated[date] = balance;
            }
        }

        // A reconciled one is held against what was ticked for it: what fell on the next statement isn't a difference.
        var reconciled = account.Source != BalanceSource.Transactions || values.Count == 0
            ? [] : (await db.StatementsAsync([account.Id], ct))[account.Id].ToDictionary(s => s.Date, s => s.ReconciledCents);

        return [.. values.Select(v =>
        {
            var message = new RecordedValue { Date = v.Date.ToProto(), AmountCents = v.AmountCents };
            if (calculated.TryGetValue(v.Date, out var cents)) message.CalculatedCents = cents;
            if (reconciled.TryGetValue(v.Date, out var ticked)) (message.Reconciled, message.CalculatedCents) = (true, ticked);
            return message;
        })];
    }

    internal async Task<Account> ToMessageAsync(AccountEntity account, CancellationToken ct)
    {
        var today = await balances.DetailAsync(db.Accounts.Where(a => a.Id == account.Id), clock.Today(), ct);
        return ToMessage(account, today.GetValueOrDefault(account.Id), await db.Accounts.Where(NamedAccounts.IsOnlyAName(db)).AnyAsync(a => a.Id == account.Id, ct),
            (await db.LinkedAsync([account.Id], ct))[account.Id].On(clock.Today()));
    }

    private static Account ToMessage(AccountEntity account, AccountBalance? balance, bool onlyAName, LinkedTime? linked)
    {
        var message = new Account
        {
            Id = account.Id.ToString(),
            Name = account.Name,
            Institution = account.Institution,
            Kind = account.Kind,
            LastFour = account.LastFour ?? "",
            Source = account.Source,
            OpeningDate = account.OpeningDate.ToProto(),
            OpeningBalanceCents = account.OpeningBalanceCents,
            ClosedOn = account.ClosedOn.ToProto(),
            Owners = { InOrder(account.Shares).Select(s => new AccountOwner { PersonId = s.PersonId.ToString(), BasisPoints = s.BasisPoints }) },
            IsDebt = account.Kind.IsDebt(),
            Version = account.Version,
            OnlyAName = onlyAName,
            NoInterest = account.NoInterest,
            OffsetLoanId = account.ClosedOn is null && linked is not null ? linked.LoanId.ToString() : "",
        };
        // An account closed today still has today's balance, zero, but a closed account shows none.
        if (balance is not null && account.ClosedOn is null)
        {
            message.BalanceCents = balance.Cents;
            message.ValueDate = balance.ValueDate.ToProto();
        }

        return message;
    }
}
