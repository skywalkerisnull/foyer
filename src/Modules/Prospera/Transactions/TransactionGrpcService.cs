using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Categories;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using Prospera.Server.Infrastructure;
using Prospera.Server.Reconciliations;
using Prospera.Server.Search;

namespace Prospera.Server.Transactions;

/// <summary>Transactions and what the household says about them. Every write locks the accounts it touches first.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class TransactionGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, HouseholdClock clock, PersonClock theirs, PaymentLinker linker, StraightThroughFinder through, HouseholdMemory memory, TimeProvider time, PaymentSettler settler, BudgetLines budgetLines, HomeChoices home, Accounts.AccountGrpcService accountService)
    : TransactionService.TransactionServiceBase
{
    private const int PageSize = 50;
    private const int CategoriseMax = 1000;

    public override async Task<ListTransactionsResponse> ListTransactions(ListTransactionsRequest request, ServerCallContext context)
    {
        var read = new Fields();
        var personId = read.OptionalId("person_id", request.PersonId);
        var accountId = read.OptionalId("account_id", request.AccountId);
        var categoryId = read.OptionalId("category_id", request.CategoryId);
        if (categoryId is not null && request.Uncategorised) read.Wrong("uncategorised", "Choose a category or uncategorised, not both.");
        var from = read.Day("from", request.From);
        var to = read.Day("to", request.To);
        var after = ReadPageToken(read, request.PageToken);
        if (request.Search.Length > SearchTerms.TextMax) read.Wrong("search", $"Use at most {SearchTerms.TextMax} characters.");
        var largest = home.Get(ProsperaSettings.PageMost);
        if (request.PageSize < 0 || request.PageSize > largest) read.Wrong("page_size", $"Ask for 1 to {largest}, or 0 for {PageSize}.");
        read.ThrowIfInvalid();

        var query = db.Transactions.AsNoTracking();
        if (personId is not null) query = query.Where(t => db.Set<AccountShareEntity>().Any(s => s.AccountId == t.AccountId && s.PersonId == personId));
        if (accountId is not null) query = query.Where(t => t.AccountId == accountId);
        if (from is not null) query = query.Where(t => t.Date >= from);
        if (to is not null) query = query.Where(t => t.Date <= to);
        if (MatchText.From(request.Text) is { Length: > 0 } text) query = query.Where(t => t.MatchText.Contains(text) || t.Note.ToUpper().Contains(text));
        query = query.Matching(SearchTerms.Parse(request.Search));
        if (MatchText.From(request.RuleText) is { Length: > 0 } ruleText)
        {
            query = query.Where(t => t.MatchText.Contains(ruleText) && (request.RuleMoneyBack == MoneyBack.Unspecified || t.AmountCents > 0) && db.Accounts.Any(a => a.Id == t.AccountId && a.ClosedOn == null));
        }

        // Both counts are of every page, so before the page token.
        // A bank's note of no money needs none.
        var uncategorised = query.Where(t => t.AmountCents != 0 && t.CategoryId == null && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit);
        var uncategorisedCount = await uncategorised.CountAsync(context.CancellationToken);
        if (categoryId is not null) query = query.InCategory(db, categoryId.Value);
        if (request.Uncategorised) query = uncategorised;
        var totalCount = request.Uncategorised ? uncategorisedCount : await query.CountAsync(context.CancellationToken);

        var (page, next) = await PageAsync(query, after, context.CancellationToken, request.PageSize == 0 ? PageSize : request.PageSize, request.OldestFirst);
        return new()
        {
            Transactions = { await ToMessagesAsync(page, context.CancellationToken) },
            NextPageToken = next,
            TotalCount = totalCount,
            UncategorisedCount = uncategorisedCount,
        };
    }

    public override async Task<GetTransactionResponse> GetTransaction(GetTransactionRequest request, ServerCallContext context)
    {
        var id = RpcErrors.ParseId("id", request.Id);
        var row = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, context.CancellationToken) ?? throw RpcErrors.NotFound("Transaction");
        return new() { Transaction = await ToMessageAsync(row, context.CancellationToken) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreateTransactionResponse> CreateTransaction(CreateTransactionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var accountId = read.Id("account_id", request.AccountId);
        var date = read.PastDay("date", request.Date, await theirs.LatestAsync(ct), "Enter a date.");
        var cents = ReadAmount(read, request.AmountCents);
        var description = ReadDescription(read, request.Description);
        var categoryId = read.OptionalId("category_id", request.CategoryId);
        var note = ReadNote(read, request.Note);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = (await db.LockAccountAsync(accountId!.Value, ct)).RequireOpen();
        var row = await AddAsync(account, Guid.CreateVersion7(), date!.Value, cents, description, categoryId, note, ct);
        await transaction.CommitAsync(ct);
        await linker.LinkAsync([row.Id], ct);
        row = await db.Transactions.AsNoTracking().SingleAsync(t => t.Id == row.Id, ct);
        return new() { Transaction = await ToMessageAsync(row, ct) };
    }

    /// <summary>
    /// Checks a typed transaction against its account, adds and saves it. The caller has locked the account and read the
    /// fields, inside a database transaction.
    /// </summary>
    internal async Task<TransactionEntity> AddAsync(
        AccountEntity account, Guid id, DateOnly date, long cents, string description, Guid? categoryId, string note, CancellationToken ct)
    {
        if (account.Source != BalanceSource.Transactions) throw RpcErrors.Precondition("This account's balance doesn't come from transactions, so it has none.");
        RequireSinceOpening(account, date);
        await RequireActiveCategoryAsync(categoryId, ct);

        var row = new TransactionEntity
        {
            Id = id,
            AccountId = account.Id,
            Date = date,
            AmountCents = cents,
            Description = description,
            MatchText = MatchText.From(description),
            CategoryId = categoryId,
            CategorisedBy = categoryId is null ? CategorySource.None : CategorySource.Person,
            Note = note,
        };
        row.Occurrence = await NextOccurrenceAsync(row, ct);
        db.Transactions.Add(row);
        changes.Record(RecordTypes.Transaction, row.Id, "created", FieldChange.Between([], Describe(row, account)));
        await db.SaveChangesAsync(ct);
        return row;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateTransactionResponse> UpdateTransaction(UpdateTransactionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        var newDate = read.PastDay("date", request.Date, await theirs.LatestAsync(ct));
        long? newCents = request.HasAmountCents ? ReadAmount(read, request.AmountCents) : null;
        var newDescription = request.HasDescription ? ReadDescription(read, request.Description) : null;
        var newCategoryId = request.HasCategoryId ? read.OptionalId("category_id", request.CategoryId) : null;
        var newNote = request.HasNote ? ReadNote(read, request.Note) : null;
        var newBack = request.HasMoneyBack ? MoneyBackKinds.Read(read, request.MoneyBack) : (MoneyBackKind?)null;
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (rows, accounts) = await LockAsync([id], ct);
        var row = rows[0];
        var account = accounts[row.AccountId];
        if (row.Version != request.Version) throw RpcErrors.Stale();

        var (date, cents, description) = (newDate ?? row.Date, newCents ?? row.AmountCents, newDescription ?? row.Description);
        var before = Describe(row, account);
        if ((date, cents, description) != (row.Date, row.AmountCents, row.Description))
        {
            if (row.ImportId is not null) throw RpcErrors.Precondition("This came from a bank file, so its date, amount and description can't change.");
            if (cents != row.AmountCents && row.TransferId is not null) throw RpcErrors.Precondition("This is one side of a transfer. Unlink it before changing its amount.");
            if (cents != row.AmountCents && row.IsSplit) throw RpcErrors.Precondition("This is split between categories. Remove the split before changing its amount.");
            RequireSinceOpening(account, date);
            var matchText = MatchText.From(description);
            // It isn't the sum it was any more, or not of those days.
            if ((date, cents) != (row.Date, row.AmountCents)) await PaymentSettler.DissolveAsync(db, changes, rows, ct);
            var moved = (date, cents, matchText) != (row.Date, row.AmountCents, row.MatchText);
            (row.Date, row.AmountCents, row.Description, row.MatchText) = (date, cents, description, matchText);
            if (moved) row.Occurrence = await NextOccurrenceAsync(row, ct);
        }

        // The category already there stays as it is, even when it is archived or a rule chose it.
        if (request.HasCategoryId && newCategoryId != row.CategoryId) await CategoriseAsync([row], newCategoryId, ct);
        if (newBack is { } back) await SayMoneyBackAsync(row, back, ct);
        else if (row.AmountCents <= 0) row.MoneyBack = MoneyBackKind.None;
        row.Note = newNote ?? row.Note;

        // Only manual transactions are recorded, and never their category.
        var fields = FieldChange.Between(before, Describe(row, account));
        if (row.ImportId is null && fields.Count > 0) changes.Record(RecordTypes.Transaction, row.Id, "changed", fields);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Transaction = await ToMessageAsync(row, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteTransactionResponse> DeleteTransaction(DeleteTransactionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (rows, accounts) = await LockAsync([id], ct, bothSides: true);
        var row = rows[0];
        // A file has it again when it is dropped again. A feed is told once, below, and doesn't bring it back.
        if (row.ImportId is { } from && !await db.Imports.AnyAsync(i => i.Id == from && i.Format == ImportFormat.Feed, ct)) throw RpcErrors.Precondition("This came from a bank file, so it can't be deleted by itself. Remove its import instead.");
        await UnlinkPairsAsync(rows, accounts, ct);
        await PaymentSettler.DissolveAsync(db, changes, rows, ct);
        changes.Record(RecordTypes.Transaction, row.Id, "deleted", FieldChange.Between(Describe(row, accounts[row.AccountId]), []));
        // A bank feed that found it here too doesn't bring it back.
        var payment = Guid.CreateVersion7();
        db.FeedLeftOut.AddRange((await db.FeedIds.Where(i => i.TransactionId == row.Id).ToListAsync(ct)).Select(i => new FeedLeftOutEntity
        {
            // By the bank's day, amount and words, which are those it comes with under another id. The transaction may be typed by hand and have others.
            AccountId = row.AccountId, FeedId = i.FeedId, Payment = payment, Date = i.BankDate ?? row.Date, AmountCents = i.BankCents ?? row.AmountCents, Description = row.Description, BankWords = i.BankWords,
        }));
        db.Transactions.Remove(row);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CategoriseTransactionsResponse> CategoriseTransactions(CategoriseTransactionsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        if (request.Ids.Count == 0) read.Wrong("ids", "Choose at least one transaction.");
        if (request.Ids.Count > CategoriseMax) read.Wrong("ids", $"Choose at most {CategoriseMax} transactions at once.");
        var ids = request.Ids.Select(id => read.Id("ids", id) ?? Guid.Empty).Distinct().ToList();
        var categoryId = read.OptionalId("category_id", request.CategoryId);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (rows, _) = await LockAsync(ids, ct);
        await CategoriseAsync(rows, categoryId, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = rows.Count };
    }

    /// <summary>
    /// Locks these transactions' accounts, which must all be open, then loads the transactions as they are now. NOT_FOUND when
    /// one doesn't exist. With <paramref name="bothSides"/>, the accounts they are linked to by transfers are locked too and must
    /// be open.
    /// </summary>
    private async Task<(IReadOnlyList<TransactionEntity> Rows, IReadOnlyDictionary<Guid, AccountEntity> Accounts)> LockAsync(
        IReadOnlyList<Guid> ids, CancellationToken ct, bool bothSides = false)
    {
        // Asked in two steps, because one query for both could look for the other side of every transfer there is.
        var found = await db.Transactions.Where(t => ids.Contains(t.Id)).Select(t => new { t.AccountId, t.TransferId }).ToListAsync(ct);
        var accountIds = found.Select(t => t.AccountId).ToList();
        var transferIds = found.Where(t => bothSides && t.TransferId is not null).Select(t => t.TransferId).ToList();
        if (transferIds.Count > 0) accountIds.AddRange(await db.Transactions.Where(t => transferIds.Contains(t.TransferId)).Select(t => t.AccountId).ToListAsync(ct));
        var accounts = await db.LockAccountsAsync(accountIds, ct);
        foreach (var account in accounts.Values) account.RequireOpen();
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        return rows.Count == ids.Count ? (rows, accounts) : throw RpcErrors.NotFound("Transaction");
    }

    private async Task CategoriseAsync(IReadOnlyList<TransactionEntity> rows, Guid? categoryId, CancellationToken ct)
    {
        await RequireActiveCategoryAsync(categoryId, ct);
        foreach (var row in rows)
        {
            if (categoryId is not null && row.IsTransfer) throw RpcErrors.Precondition("A transfer has no category. Unlink it first.");
            if (categoryId is not null && row.IsSplit) throw AlreadySplit();
            // It was money back on the category it had.
            if (categoryId != row.CategoryId) row.MoneyBack = MoneyBackKind.None;
            (row.CategoryId, row.CategorisedBy) = (categoryId, categoryId is null ? CategorySource.None : CategorySource.Person);
        }
    }

    /// <summary>Says what money in is, or that it is no money back. A person who says so means its category too, so no rule changes it afterwards.</summary>
    private async Task SayMoneyBackAsync(TransactionEntity row, MoneyBackKind back, CancellationToken ct)
    {
        if (back != MoneyBackKind.None)
        {
            if (row.AmountCents <= 0) throw RpcErrors.Invalid(MoneyBackKinds.Field, "Only money that came in can be a refund or a rebate.");
            if (!await db.Categories.AnyAsync(c => c.Id == row.CategoryId && c.Kind == CategoryKind.Spending, ct)) throw RpcErrors.Invalid(MoneyBackKinds.Field, MoneyBackKinds.NeedsSpending);
            row.CategorisedBy = back == row.MoneyBack ? row.CategorisedBy : CategorySource.Person;
        }

        row.MoneyBack = back;
    }

    private async Task RequireActiveCategoryAsync(Guid? id, CancellationToken ct)
    {
        if (id is not null && !await db.Categories.AnyAsync(c => c.Id == id && !c.Archived, ct)) throw RpcErrors.Invalid("category_id", "Choose a category that isn't archived.");
    }

    private static void RequireSinceOpening(AccountEntity account, DateOnly date)
    {
        if (date < account.OpeningDate) throw RpcErrors.Invalid("date", "This is before the account's opening date.");
    }

    /// <summary>The number after the last of the transactions identical to this one. The account's lock keeps it free.</summary>
    private async Task<int> NextOccurrenceAsync(TransactionEntity row, CancellationToken ct) =>
        (await db.Transactions
            .Where(t => t.BankId == null && t.Id != row.Id && t.AccountId == row.AccountId && t.Date == row.Date && t.AmountCents == row.AmountCents && t.MatchText == row.MatchText)
            .MaxAsync(t => (int?)t.Occurrence, ct) ?? 0) + 1;

    internal static long ReadAmount(Fields read, long value, string field = "amount_cents")
    {
        if (value == 0) read.Wrong(field, "Enter an amount.");
        return read.Cents(field, value);
    }

    internal static string ReadDescription(Fields read, string value) =>
        read.Line("description", value, TransactionEntity.DescriptionMax, "Enter a description.");

    private static string ReadNote(Fields read, string value, string field = "note")
    {
        var note = value.Trim();
        if (note.Length > TransactionEntity.NoteMax) read.Wrong(field, $"Use at most {TransactionEntity.NoteMax} characters.");
        else if (note.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) read.Wrong(field, "Use ordinary text.");
        return note;
    }

    /// <summary>A page of transactions, newest first unless asked otherwise, and the token for the next; empty on the last.</summary>
    private static async Task<(IReadOnlyList<TransactionEntity> Page, string Next)> PageAsync(
        IQueryable<TransactionEntity> query, (DateOnly Date, Guid Id)? after, CancellationToken ct, int size = PageSize, bool oldestFirst = false)
    {
        if (after is var (date, id)) query = oldestFirst ? query.Where(t => t.Date >= date && (t.Date > date || t.Id < id)) : query.Where(t => t.Date <= date && (t.Date < date || t.Id > id));
        // One more than a page, to know whether there is another.
        var ordered = oldestFirst ? query.OrderBy(t => t.Date).ThenByDescending(t => t.Id) : query.OrderByDescending(t => t.Date).ThenBy(t => t.Id);
        var rows = await ordered.Take(size + 1).ToListAsync(ct);
        var page = rows.Take(size).ToList();
        return (page, rows.Count > size ? $"{page[^1].Date:yyyyMMdd}-{page[^1].Id:N}" : "");
    }

    /// <summary>The last transaction of the page before; null for the first page.</summary>
    private static (DateOnly Date, Guid Id)? ReadPageToken(Fields read, string token)
    {
        if (token.Length == 0) return null;
        if (token.Split('-') is [var day, var last]
            && DateOnly.TryParseExact(day, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && Guid.TryParseExact(last, "N", out var id))
        {
            return (date, id);
        }

        read.Wrong("page_token", "This page doesn't exist. Start from the first one.");
        return null;
    }

    /// <summary>What the change record keeps about a manual transaction.</summary>
    private static RecordedField[] Describe(TransactionEntity row, AccountEntity account) =>
    [
        new("account", account.Name),
        RecordedField.Date("date", row.Date),
        RecordedField.Cents("amount_cents", row.AmountCents),
        new("description", row.Description),
        new("note", row.Note.Length == 0 ? null : row.Note),
    ];

    private async Task<Transaction> ToMessageAsync(TransactionEntity row, CancellationToken ct) => (await ToMessagesAsync([row], ct))[0];

    /// <summary>The transactions as messages, with what is at the other end of each transfer and the parts of each split, found in a query each.</summary>
    private async Task<IReadOnlyList<Transaction>> ToMessagesAsync(IReadOnlyList<TransactionEntity> rows, CancellationToken ct)
    {
        var transferIds = rows.Where(r => r.TransferId is not null).Select(r => r.TransferId).Distinct().ToList();
        var sides = transferIds.Count == 0
            ? []
            : await db.Transactions.Where(t => transferIds.Contains(t.TransferId)).Select(t => new { t.Id, t.AccountId, t.TransferId }).ToListAsync(ct);
        var splitIds = rows.Where(r => r.IsSplit).Select(r => r.Id).ToList();
        var splits = (splitIds.Count == 0 ? [] : await db.TransactionSplits.AsNoTracking().Where(s => splitIds.Contains(s.TransactionId)).OrderBy(s => s.Part).ToListAsync(ct)).ToLookup(s => s.TransactionId);
        var whose = await ForAsync(rows, splits, row => row.TransferAccountId ?? (row.TransferId is null ? null : sides.Find(s => s.TransferId == row.TransferId && s.Id != row.Id)?.AccountId), ct);
        var payments = await PaymentSettler.PaymentsOfAsync(db, rows, ct);
        var free = rows.Where(r => !r.IsTransfer && r.AmountCents != 0).Select(r => r.Id).ToArray();
        var asked = free.Length > 0 ? await StraightThrough.MayBelongToAsync(db, free, TransferRules.Of(home).DaysApart, ct) : new Dictionary<Guid, Guid>();
        var importIds = rows.Select(r => r.ImportId).OfType<Guid>().Distinct().ToList();
        var fetched = importIds.Count == 0 ? [] : (await db.Imports.Where(i => importIds.Contains(i.Id) && i.Format == ImportFormat.Feed).Select(i => i.Id).ToListAsync(ct)).ToHashSet();
        var reconciled = await db.ReconciledOnAsync([.. rows.Select(r => r.Id)], ct);
        var suggested = await SuggestedAsync([.. rows.Where(r => !asked.ContainsKey(r.Id))], ct);
        return [.. rows.Select(row =>
        {
            var other = row.TransferId is null ? null : sides.Find(s => s.TransferId == row.TransferId && s.Id != row.Id);
            return new Transaction
            {
                Id = row.Id.ToString(),
                AccountId = row.AccountId.ToString(),
                Date = row.Date.ToProto(),
                AmountCents = row.AmountCents,
                Description = row.Description,
                CategoryId = row.CategoryId?.ToString() ?? "",
                SuggestedCategoryId = suggested.TryGetValue(row.Id, out var may) ? may.ToString() : "",
                MoneyBack = row.MoneyBack.ToProto(),
                CategorisedByRule = row.CategorisedBy == CategorySource.Rule,
                CategorisedByBank = row.CategorisedBy == CategorySource.Bank,
                Note = row.Note,
                Imported = row.ImportId is not null,
                IsFetched = row.ImportId is { } its && fetched.Contains(its),
                ImportId = row.ImportId?.ToString() ?? "",
                Version = row.Version,
                TransferAccountId = (other?.AccountId ?? row.TransferAccountId)?.ToString() ?? "",
                TransferTransactionId = other?.Id.ToString() ?? "",
                StraightThrough = other is not null && StraightThrough.Is(row.AccountId, other.AccountId),
                MayBeTransferWithAccountId = !row.IsTransfer && asked.TryGetValue(row.Id, out var passing) ? passing.ToString() : "",
                Parts =
                {
                    splits[row.Id].Select(s => new SplitPart
                    {
                        AmountCents = s.AmountCents, CategoryId = s.CategoryId.ToString(), Note = s.Note, ForBudgetId = s.ForBudgetId?.ToString() ?? "",
                        CountsForBudgetId = CountsFor(row.Id, s.Part), ForReason = whose.GetValueOrDefault((row.Id, s.Part)).Why,
                    }),
                },
                ForBudgetId = row.ForBudgetId?.ToString() ?? "",
                SettledById = row.SettledBy?.ToString() ?? "",
                SettledOn = row.SettledBy is { } by && payments.TryGetValue(by, out var paid) ? paid.On.ToProto() : null,
                SettledFromAccountId = row.SettledBy is { } from && payments.TryGetValue(from, out var payer) ? payer.From.ToString() : "",
                CountsForBudgetId = CountsFor(row.Id, 0),
                ForReason = whose.GetValueOrDefault((row.Id, 0)).Why,
                ReconciledOn = reconciled.TryGetValue(row.Id, out var statement) ? statement.ToProto() : null,
                LinkedBy = !row.IsTransfer ? TransferLinker.Unspecified : row.LinkedBy switch
                {
                    LinkSource.Prospera => TransferLinker.Prospera,
                    LinkSource.Person => TransferLinker.Person,
                    _ => TransferLinker.Unspecified,
                },
                LinkedReason = row.IsTransfer ? row.LinkedReason : "",
            };
        })];

        string CountsFor(Guid id, int part) => whose.TryGetValue((id, part), out var found) ? found.Budget.ToString() : "";
    }
}
