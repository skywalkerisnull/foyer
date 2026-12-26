using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Categories;
using Prospera.Server.Data;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using Prospera.Server.Reconciliations;
using Prospera.Server.Transactions;

namespace Prospera.Server.Imports;

/// <summary>
/// Bank files, from upload to undo. A write locks the import's row and then the accounts', so confirming twice at once saves
/// once and two files for one account are planned one after the other.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class ImportGrpcService(
    ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, AccountBalances balances, HouseholdClock clock, TimeProvider time)
    : ImportService.ImportServiceBase
{
    /// <summary>Room for the largest file as base64, and for one a little larger, which then gets a proper answer.</summary>
    public const int MaxRequestBytes = 8 * 1024 * 1024;

    private const int MaxColumn = 199;
    private const int DateFormatMax = 20;

    public override async Task<StartImportResponse> StartImport(StartImportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var accountId = RpcErrors.ParseId("account_id", request.AccountId);
        var me = await current.RequireAsync(ct);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct) ?? throw RpcErrors.NotFound("Account");
        account.RequireOpen();
        RequireTransactions(account);

        var content = request.Content.ToByteArray();
        CsvMapping? mapping = null;
        ImportFormat format;
        try
        {
            format = FileKind.Detect(request.FileName, content) ?? throw ImportText.Unrecognised();
            if (format == ImportFormat.Csv)
            {
                if (!ImportReader.HasRecords(content)) throw ImportText.NoRows();
                var remembered = await db.AccountCsvMappings.AsNoTracking().SingleOrDefaultAsync(m => m.AccountId == accountId, ct);
                mapping = ImportReader.ChooseMapping(content, ToMapping(remembered?.Mapping), clock.Today());
            }

            ImportReader.Read(format, content, mapping, clock.Today());
        }
        catch (ImportFileException ex)
        {
            throw RpcErrors.Invalid("content", ex.Message);
        }

        var import = new ImportEntity
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            FileName = ImportReader.FileName(request.FileName),
            Format = format,
            State = ImportState.Draft,
            CreatedBy = me.Id,
            CreatedAt = time.GetUtcNow(),
            Content = content,
            Mapping = ToColumns(mapping),
        };
        db.Imports.Add(import);
        await db.SaveChangesAsync(ct);
        return new() { Import = ToMessage(import, 0) };
    }

    public override async Task<GetImportPreviewResponse> GetImportPreview(GetImportPreviewRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var import = await db.Imports.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw RpcErrors.NotFound("Import");
        return new() { Preview = await PreviewAsync(RequireDraft(import), ct) };
    }

    public override async Task<SetCsvMappingResponse> SetCsvMapping(SetCsvMappingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var mapping = ReadMapping(request.Mapping);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var import = RequireDraft(await LockAsync(id, ct));
        if (import.Version != request.Version) throw RpcErrors.Stale();
        if (import.Format != ImportFormat.Csv) throw RpcErrors.Precondition("Only a CSV file has columns to choose.");
        try
        {
            ImportReader.Read(import.Format, import.Content!, mapping, clock.Today());
        }
        catch (ImportFileException ex)
        {
            // Such as taking the only line for a header.
            throw RpcErrors.Invalid("mapping", ex.Message);
        }

        import.Mapping = ToColumns(mapping);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Preview = await PreviewAsync(import, ct) };
    }

    public override async Task<ConfirmImportResponse> ConfirmImport(ConfirmImportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        var newOpening = ReadOpening(read, request.NewOpening);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var import = await LockAsync(id, ct);
        // The second of a double click: the first one did it.
        if (import.State == ImportState.Confirmed) return new() { Import = await ToMessageAsync(import, ct) };
        RequireDraft(import);
        if (import.Version != request.Version) throw RpcErrors.Stale();
        if (import.Format == ImportFormat.Csv && import.Mapping is null) throw RpcErrors.Precondition("Choose what the file's columns hold first.");
        var account = RequireTransactions((await db.LockAccountAsync(import.AccountId, ct)).RequireOpen());

        // Planned again under the lock: the account may have changed since the preview.
        var file = ImportReader.Read(import.Format, import.Content!, ToMapping(import.Mapping), clock.Today());
        var reading = await ImportReader.PlanAsync(db, account.Id, file, ct);
        var included = request.IncludeLines.ToHashSet();
        var excluded = request.ExcludeLines.ToHashSet();
        if (excluded.Overlaps(included)) throw RpcErrors.Invalid("exclude_lines", "A row can't be both imported and left out.");
        if (!excluded.IsSubsetOf(reading.Plan.Where(p => p.State == RowState.New).Select(p => p.Row.Line)))
        {
            throw RpcErrors.Invalid("exclude_lines", "Only new rows can be left out. Check the rows again.");
        }

        var saved = ImportPlanner.Choose(reading.Plan, p => p.State switch
        {
            RowState.New => !excluded.Contains(p.Row.Line),
            RowState.PossibleDuplicate => included.Contains(p.Row.Line),
            _ => false,
        });
        if (saved.Count == 0 && excluded.Count > 0) throw RpcErrors.Invalid("exclude_lines", "Nothing to import.");
        await MoveOpeningAsync(import, account, newOpening, reading, saved, ct);

        var rules = await db.ActiveRulesAsync(ct);
        var rows = saved.Select(p => ToTransaction(p, import, rules)).ToList();
        db.Transactions.AddRange(rows);
        await TickOlderAsync(import, rows, ct);

        import.State = ImportState.Confirmed;
        import.Content = null;
        import.SavedCount = saved.Count;
        import.AlreadyImportedCount = reading.Plan.Count(p => p.State == RowState.AlreadyImported);
        import.DuplicatesLeftOutCount = reading.Plan.Count - import.AlreadyImportedCount - excluded.Count - saved.Count;
        import.LeftOutCount = excluded.Count;
        import.ProblemCount = file.Problems.Count;
        if (import.Mapping is not null) await RememberMappingAsync(import, ct);
        changes.Record(RecordTypes.Import, import.Id, "confirmed", FieldChange.Between([], Describe(import, account)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Import = await ToMessageAsync(import, ct) };
    }

    public override async Task<DiscardImportResponse> DiscardImport(DiscardImportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var import = await LockAsync(id, ct);
        if (import.State != ImportState.Discarded)
        {
            if (import.State != ImportState.Draft) throw RpcErrors.Precondition("This import was already confirmed.");
            (import.State, import.Content) = (ImportState.Discarded, null);
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new();
    }

    public override async Task<UndoImportResponse> UndoImport(UndoImportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var import = await LockAsync(id, ct);
        if (import.State == ImportState.Undone) return new() { Import = await ToMessageAsync(import, ct) };
        if (import.State != ImportState.Confirmed) throw RpcErrors.Precondition("Only a confirmed import can be undone.");

        // The other sides of its transfers change too, so their accounts are locked and must be open as well.
        var linked = db.Transactions.Where(t => t.ImportId == id && t.TransferId != null);
        var otherSides = await db.Transactions.Where(t => linked.Any(l => l.TransferId == t.TransferId)).Select(t => t.AccountId).Distinct().ToListAsync(ct);
        var accounts = await db.LockAccountsAsync([import.AccountId, .. otherSides], ct);
        var account = accounts[import.AccountId].RequireOpen();
        foreach (var other in accounts.Values) other.RequireOpen();

        await RestoreOpeningAsync(import, account, ct);
        await TransferLinks.ClearAsync(db, changes, await linked.ToListAsync(ct), accounts, ct);
        import.State = ImportState.Undone;
        changes.Record(RecordTypes.Import, id, "undone", FieldChange.Between(Describe(import, account), []));
        await db.SaveChangesAsync(ct);
        await db.Transactions.Where(t => t.ImportId == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Import = await ToMessageAsync(import, ct) };
    }

    public override async Task<ListImportsResponse> ListImports(ListImportsRequest request, ServerCallContext context)
    {
        var read = new Fields();
        var accountId = read.OptionalId("account_id", request.AccountId);
        read.ThrowIfInvalid();
        var expiry = ImportDraftCleaner.Expiry(time);
        // Chosen column by column: a draft's content can be megabytes.
        var imports = await db.Imports.AsNoTracking()
            .Where(i => i.State != ImportState.Discarded && (i.State != ImportState.Draft || i.CreatedAt > expiry) && (accountId == null || i.AccountId == accountId))
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id)
            .Select(i => new
            {
                Import = new ImportEntity
                {
                    Id = i.Id, AccountId = i.AccountId, FileName = i.FileName, Format = i.Format, State = i.State, CreatedBy = i.CreatedBy, CreatedAt = i.CreatedAt,
                    NewOpeningDate = i.NewOpeningDate, SavedCount = i.SavedCount, AlreadyImportedCount = i.AlreadyImportedCount,
                    DuplicatesLeftOutCount = i.DuplicatesLeftOutCount, LeftOutCount = i.LeftOutCount, ProblemCount = i.ProblemCount, Version = i.Version,
                },
                Categorised = db.Transactions.Count(t => t.ImportId == i.Id && (t.CategoryId != null || t.IsSplit)),
                Reconciled = db.Transactions.Count(t => t.ImportId == i.Id && db.ReconciliationTicks.Any(k => k.TransactionId == t.Id && db.Reconciliations.Any(r => r.Id == k.ReconciliationId && r.IsFinished))),
            })
            .ToListAsync(context.CancellationToken);
        return new() { Imports = { imports.Select(i => ToMessage(i.Import, i.Categorised, i.Reconciled)) } };
    }

    /// <summary>Locks and loads an import until the transaction ends. NOT_FOUND when it doesn't exist.</summary>
    private async Task<ImportEntity> LockAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE id = {id} FOR UPDATE", ct);
        return await db.Imports.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw RpcErrors.NotFound("Import");
    }

    /// <summary>FAILED_PRECONDITION when the account's balance comes from values, which it may do since a draft was uploaded.</summary>
    private static AccountEntity RequireTransactions(AccountEntity account) => account.Source == BalanceSource.Transactions
        ? account
        : throw RpcErrors.Precondition("This account's balance comes from recorded values, so it has no transactions.");

    /// <summary>FAILED_PRECONDITION unless this is a draft whose file may still be used, whether or not the cleaner has been by.</summary>
    private ImportEntity RequireDraft(ImportEntity import) => import.State switch
    {
        ImportState.Draft when import.CreatedAt > ImportDraftCleaner.Expiry(time) => import,
        ImportState.Draft or ImportState.Discarded => throw RpcErrors.Precondition("This file is no longer held. Upload it again."),
        _ => throw RpcErrors.Precondition("This import was already confirmed."),
    };

    /// <summary>
    /// Sets the account's opening when a new one is given and allowed. Refused on the new_opening field when a row to save is
    /// before the opening, or the new one would leave something before it.
    /// </summary>
    private async Task MoveOpeningAsync(
        ImportEntity import, AccountEntity account, (DateOnly Date, long Cents)? opening, ImportReading reading, IReadOnlyList<PlannedRow> saved, CancellationToken ct)
    {
        const string field = "new_opening";
        var earliest = saved.Min(p => (DateOnly?)p.Row.Date);
        var required = earliest < account.OpeningDate;
        if (opening is not var (date, cents))
        {
            if (required) throw RpcErrors.Invalid(field, "Some transactions are before the account's opening date. Enter its balance at an earlier date.");
            return;
        }

        if (!required && !reading.FirstImport) throw RpcErrors.Invalid(field, "This import doesn't need a new opening balance. Change it on the account instead.");
        if (date > earliest) throw RpcErrors.Invalid(field, "The opening date must not be after the earliest transaction.");
        if (date > account.OpeningDate
            && (await db.Transactions.AnyAsync(t => t.AccountId == account.Id && t.Date < date, ct) || await db.RecordedValues.AnyAsync(v => v.AccountId == account.Id && v.Date < date, ct)))
        {
            throw RpcErrors.Invalid(field, "The account has something before that opening date.");
        }

        if ((date, cents) == (account.OpeningDate, account.OpeningBalanceCents)) return;
        (import.PreviousOpeningDate, import.PreviousOpeningBalanceCents) = (account.OpeningDate, account.OpeningBalanceCents);
        (import.NewOpeningDate, import.NewOpeningBalanceCents) = (date, cents);
        SetOpening(account, date, cents);
    }

    /// <summary>
    /// What is dated before the opening this import moved back was inside the old opening balance, which every reconciled
    /// statement started from. So it goes on the earliest of them, and they still come to what they did.
    /// </summary>
    private async Task TickOlderAsync(ImportEntity import, IReadOnlyList<TransactionEntity> rows, CancellationToken ct)
    {
        if (!(import.NewOpeningDate < import.PreviousOpeningDate)) return;
        var earliest = await db.Reconciliations.Where(r => r.AccountId == import.AccountId && r.IsFinished)
            .OrderBy(r => r.StatementDate).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        if (earliest is not { } statement) return;
        db.ReconciliationTicks.AddRange(rows.Where(t => t.Date < import.PreviousOpeningDate)
            .Select(t => new ReconciliationTickEntity { TransactionId = t.Id, ReconciliationId = statement }));
    }

    private async Task RestoreOpeningAsync(ImportEntity import, AccountEntity account, CancellationToken ct)
    {
        if (import is not { PreviousOpeningDate: { } date, PreviousOpeningBalanceCents: { } cents }) return;
        // Nothing it saved is left to hold the source in place when it only moved the opening.
        RequireTransactions(account);
        if (account.OpeningDate != import.NewOpeningDate || account.OpeningBalanceCents != import.NewOpeningBalanceCents)
        {
            throw RpcErrors.Precondition("The account's opening date or balance was changed after this import, so it can't be restored.");
        }

        if (await db.Transactions.AnyAsync(t => t.AccountId == account.Id && t.ImportId != import.Id && t.Date < date, ct)
            || await db.RecordedValues.AnyAsync(v => v.AccountId == account.Id && v.Date < date, ct))
        {
            throw RpcErrors.Precondition("The account has other transactions or values before the opening date this would restore. Undo or remove those first.");
        }

        SetOpening(account, date, cents);
    }

    private void SetOpening(AccountEntity account, DateOnly date, long cents)
    {
        changes.Record(RecordTypes.Account, account.Id, "changed", FieldChange.Between(
            [RecordedField.Date("opening_date", account.OpeningDate), RecordedField.Cents("opening_balance_cents", account.OpeningBalanceCents)],
            [RecordedField.Date("opening_date", date), RecordedField.Cents("opening_balance_cents", cents)]));
        (account.OpeningDate, account.OpeningBalanceCents) = (date, cents);
    }

    private static TransactionEntity ToTransaction(PlannedRow planned, ImportEntity import, IReadOnlyList<Rule> rules)
    {
        var matchText = MatchText.From(planned.Row.Description);
        var categoryId = RuleMatcher.Match(matchText, import.AccountId, rules);
        return new TransactionEntity
        {
            Id = Guid.CreateVersion7(),
            AccountId = import.AccountId,
            Date = planned.Row.Date,
            AmountCents = planned.Row.AmountCents,
            Description = planned.Row.Description,
            MatchText = matchText,
            CategoryId = categoryId,
            CategorisedBy = categoryId is null ? CategorySource.None : CategorySource.Rule,
            ImportId = import.Id,
            BankId = planned.Row.BankId,
            Occurrence = planned.Occurrence,
        };
    }

    private async Task RememberMappingAsync(ImportEntity import, CancellationToken ct)
    {
        var remembered = await db.AccountCsvMappings.SingleOrDefaultAsync(m => m.AccountId == import.AccountId, ct);
        var columns = ToColumns(ToMapping(import.Mapping))!;
        if (remembered is null) db.AccountCsvMappings.Add(new AccountCsvMappingEntity { AccountId = import.AccountId, Mapping = columns });
        else remembered.Mapping = columns;
    }

    private async Task<ImportPreview> PreviewAsync(ImportEntity import, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == import.AccountId, ct);
        var mapping = ToMapping(import.Mapping);
        var file = ImportReader.Read(import.Format, import.Content!, mapping, clock.Today());
        var reading = await ImportReader.PlanAsync(db, account.Id, file, ct);
        var similarIds = reading.Plan.Where(p => p.SimilarTo is not null).Select(p => p.SimilarTo!.Value).ToList();
        var similar = await db.Transactions.Where(t => similarIds.Contains(t.Id)).Select(t => new { t.Id, t.Date, t.Description }).ToDictionaryAsync(t => t.Id, ct);

        var newRows = reading.Plan.Where(p => p.State == RowState.New).Select(p => p.Row).ToList();
        var before = newRows.Count(r => r.Date < account.OpeningDate);
        var preview = new ImportPreview
        {
            Import = ToMessage(import, 0),
            Counts = new ImportCounts
            {
                NewRows = newRows.Count,
                AlreadyImported = reading.Plan.Count(p => p.State == RowState.AlreadyImported),
                PossibleDuplicates = similarIds.Count,
                Problems = file.Problems.Count,
            },
            FirstImport = reading.FirstImport,
            OpeningRequired = before > 0,
            RowsBeforeOpening = before,
            EarliestDate = reading.Earliest.ToProto(),
        };
        preview.Rows.AddRange(reading.Plan.Select(p =>
        {
            var row = new ImportRow
            {
                Line = p.Row.Line,
                State = p.State switch
                {
                    RowState.New => ImportRowState.New,
                    RowState.AlreadyImported => ImportRowState.AlreadyImported,
                    _ => ImportRowState.PossibleDuplicate,
                },
                Date = p.Row.Date.ToProto(),
                AmountCents = p.Row.AmountCents,
                Description = p.Row.Description,
                BeforeOpening = p.Row.Date < account.OpeningDate,
                SkippedReason = p.State != RowState.AlreadyImported ? "" : p.RepeatsInFile ? "The file has this transaction twice." : "Already in the account.",
            };
            if (p.SimilarTo is { } id && similar.TryGetValue(id, out var s)) row.Similar = new SimilarTransaction { Id = s.Id.ToString(), Date = s.Date.ToProto(), Description = s.Description };
            return row;
        }).Concat(file.Problems.Select(p => new ImportRow { Line = p.Line, State = ImportRowState.Problem, Problem = p.Reason })).OrderBy(r => r.Line));

        if (file.Rows.Count > 0)
        {
            var last = file.Rows.Max(r => r.Date);
            if (before == 0) preview.BalanceCheck = await CheckBalanceAsync(account, last, newRows.Sum(r => r.AmountCents), file.ClosingBalanceCents, ct);
            var first = file.Rows.Min(r => r.Date);
            if ((reading.FirstImport || before > 0) && file.ImpliedOpeningCents is { } opening and >= -Fields.MaxCents and <= Fields.MaxCents
                && (first, opening) != (account.OpeningDate, account.OpeningBalanceCents))
            {
                preview.SuggestedOpening = new OpeningBalance { Date = first.ToProto(), BalanceCents = opening };
            }
        }

        if (import.Format == ImportFormat.Csv)
        {
            preview.Mapping = ToMessage(mapping);
            preview.Columns.AddRange(ImportReader.Columns(import.Content!, mapping));
        }

        return preview;
    }

    /// <summary>The balances on the file's last date; null when the account wasn't open then.</summary>
    private async Task<ImportBalanceCheck?> CheckBalanceAsync(AccountEntity account, DateOnly date, long newCents, long? fileCents, CancellationToken ct)
    {
        if ((await balances.DetailAsync(db.Accounts.Where(a => a.Id == account.Id), date, ct)).GetValueOrDefault(account.Id) is not { } now) return null;
        var check = new ImportBalanceCheck { AsOf = date.ToProto(), BalanceNowCents = now.Cents, NewRowsCents = newCents, BalanceAfterCents = now.Cents + newCents };
        if (fileCents is { } cents and >= -Fields.MaxCents and <= Fields.MaxCents)
        {
            check.FileBalanceCents = cents;
            check.DifferenceCents = cents - check.BalanceAfterCents;
        }

        return check;
    }

    private (DateOnly Date, long Cents)? ReadOpening(Fields read, OpeningBalance? opening)
    {
        if (opening is null) return null;
        var date = read.PastDay("new_opening", opening.Date, clock.Today(), "Enter the opening date.");
        var cents = read.Cents("new_opening", opening.BalanceCents);
        return date is null ? null : (date.Value, cents);
    }

    private static CsvMapping ReadMapping(CsvFileMapping? message)
    {
        if (message is null) throw RpcErrors.Invalid("mapping", "Choose what the columns hold.");
        var read = new Fields();
        int? Column(string field, bool given, int value)
        {
            if (!given) return null;
            if (value is < 0 or > MaxColumn) read.Wrong(field, "The file has no such column.");
            return value;
        }

        var mapping = new CsvMapping(
            message.HasHeader,
            Column("mapping.date_column", true, message.DateColumn)!.Value,
            Column("mapping.description_column", true, message.DescriptionColumn)!.Value,
            Column("mapping.amount_column", message.HasAmountColumn, message.AmountColumn),
            Column("mapping.debit_column", message.HasDebitColumn, message.DebitColumn),
            Column("mapping.credit_column", message.HasCreditColumn, message.CreditColumn),
            Column("mapping.balance_column", message.HasBalanceColumn, message.BalanceColumn),
            message.DateFormat.Trim(),
            message.FlipSigns);
        var whole = mapping switch
        {
            { AmountColumn: not null, DebitColumn: null, CreditColumn: null } => true,
            { AmountColumn: null, DebitColumn: { } debit, CreditColumn: { } credit } => debit != credit,
            _ => false,
        };
        if (!whole) read.Wrong("mapping.amount_column", "Choose one amount column, or a debit and a credit column.");
        // Only these letters: .NET gives others meanings of their own, and one letter alone is a whole format.
        var format = mapping.DateFormat;
        if (format.Length > DateFormatMax || !"dMy".All(format.Contains) || !format.All(c => "dMy /-.,".Contains(c)))
        {
            read.Wrong("mapping.date_format", "Write how dates look with d, M and y, such as dd/MM/yyyy.");
        }

        read.ThrowIfInvalid();
        return mapping;
    }

    private static CsvMapping? ToMapping(CsvMappingColumns? c) => c is null
        ? null
        : new(c.HasHeader, c.DateColumn, c.DescriptionColumn, c.AmountColumn, c.DebitColumn, c.CreditColumn, c.BalanceColumn, c.DateFormat, c.FlipSigns);

    private static CsvMappingColumns? ToColumns(CsvMapping? m) => m is null
        ? null
        : new()
        {
            HasHeader = m.HasHeader,
            DateColumn = m.DateColumn,
            DescriptionColumn = m.DescriptionColumn,
            AmountColumn = m.AmountColumn,
            DebitColumn = m.DebitColumn,
            CreditColumn = m.CreditColumn,
            BalanceColumn = m.BalanceColumn,
            DateFormat = m.DateFormat,
            FlipSigns = m.FlipSigns,
        };

    private static CsvFileMapping? ToMessage(CsvMapping? m)
    {
        if (m is null) return null;
        var message = new CsvFileMapping
        {
            HasHeader = m.HasHeader, DateColumn = m.DateColumn, DescriptionColumn = m.DescriptionColumn, DateFormat = m.DateFormat, FlipSigns = m.FlipSigns,
        };
        if (m.AmountColumn is { } amount) message.AmountColumn = amount;
        if (m.DebitColumn is { } debit) message.DebitColumn = debit;
        if (m.CreditColumn is { } credit) message.CreditColumn = credit;
        if (m.BalanceColumn is { } balance) message.BalanceColumn = balance;
        return message;
    }

    /// <summary>What the change record keeps about an import: never what was in the file.</summary>
    private static RecordedField[] Describe(ImportEntity import, AccountEntity account) =>
    [
        new("account", account.Name),
        new("file_name", import.FileName),
        new("saved_count", import.SavedCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    ];

    private async Task<Import> ToMessageAsync(ImportEntity import, CancellationToken ct)
    {
        var categorised = await db.Transactions.CountAsync(t => t.ImportId == import.Id && (t.CategoryId != null || t.IsSplit), ct);
        // Those from before an opening it moved back leave the statements agreeing when they go with it.
        var movedBackFrom = import.NewOpeningDate < import.PreviousOpeningDate ? import.PreviousOpeningDate : null;
        var ids = await db.Transactions.Where(t => t.ImportId == import.Id && (movedBackFrom == null || t.Date >= movedBackFrom))
            .Select(t => t.Id).ToListAsync(ct);
        return ToMessage(import, categorised, (await db.ReconciledOnAsync(ids, ct)).Count);
    }

    private static Import ToMessage(ImportEntity import, int categorised, int reconciled = 0) => new()
    {
        Id = import.Id.ToString(),
        AccountId = import.AccountId.ToString(),
        FileName = import.FileName,
        Format = import.Format switch
        {
            ImportFormat.Csv => ImportFileFormat.Csv,
            ImportFormat.Ofx => ImportFileFormat.Ofx,
            _ => ImportFileFormat.Qif,
        },
        State = import.State,
        CreatedBy = import.CreatedBy.ToString(),
        CreatedAt = import.CreatedAt.ToTimestamp(),
        Result = import.State is ImportState.Confirmed or ImportState.Undone
            ? new ImportResult
            {
                Saved = import.SavedCount,
                AlreadyImported = import.AlreadyImportedCount,
                DuplicatesLeftOut = import.DuplicatesLeftOutCount,
                Problems = import.ProblemCount,
                LeftOut = import.LeftOutCount,
            }
            : null,
        CategorisedCount = categorised,
        ReconciledCount = reconciled,
        MovedOpening = import.NewOpeningDate is not null,
        Version = import.Version,
    };
}
