using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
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
/// Bank files, from upload to removal. A write locks the import's row and then the accounts', so confirming twice at once saves
/// once and two files for one account are planned one after the other.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class ImportGrpcService(
    ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, AccountBalances balances, ImportSecrets secrets, PersonClock theirs, TimeProvider time,
    PaymentLinker linker, AccountGrpcService accountService, HouseholdClock household, ISettings settings, ILogger<ImportGrpcService> logger)
    : ImportService.ImportServiceBase
{
    private const int MaxColumn = 199;
    private const int DateFormatMax = 20;
    private const int FirstRows = 5;
    private const int ShownTransactions = 500;
    // Refusals are logged, so this names neither the account nor any digits; the preview says which.
    private const string Disagrees = "The file's account number doesn't match this account. Check it, and confirm that it is the right one.";

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<StartImportResponse> StartImport(StartImportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        Guid? aimedAt = request.AccountId.Length == 0 ? null : RpcErrors.ParseId("account_id", request.AccountId);
        var me = await current.RequireAsync(ct);
        AccountEntity? aimed = null;
        if (aimedAt is { } wanted)
        {
            aimed = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == wanted, ct) ?? throw RpcErrors.NotFound("Account");
            aimed.RequireOpen();
            RequireTransactions(aimed);
        }

        var content = request.Content.ToByteArray();
        CsvMapping? mapping = null;
        ImportFormat format;
        IReadOnlyList<ParsedFile> files;
        var limits = ImportLimits.Of(settings);
        try
        {
            if (content.Length > limits.Bytes) throw new ImportFileException(limits.TooLarge);
            format = FileKind.Detect(request.FileName, content) ?? throw ImportText.Unrecognised();
            if (format == ImportFormat.Csv)
            {
                if (!ImportReader.HasRecords(content)) throw ImportText.NoRows();
                mapping = ImportReader.ChooseMapping(content, await RememberedAsync(aimedAt, ct), await theirs.LatestAsync(ct));
            }

            files = ImportReader.ReadAll(format, content, mapping, await theirs.LatestAsync(ct), limits);
        }
        catch (ImportFileException ex)
        {
            throw RpcErrors.Invalid("content", ex.Message);
        }

        var accounts = await MatchAccountsAsync(ct);
        var numbers = await secrets.NumbersAsync(ct);
        var about = files.Select(f => f.Account).ToList();
        // The file's name is the last place to look, and only when the file is one account's.
        if (about is [{ LastFour: null } only] && FileAccount.EndingInFileName(request.FileName) is { } ending)
        {
            about[0] = new FileAccount
            {
                Number = only.Number, Bsb = only.Bsb, LastFour = ending, Kind = only.Kind, Bank = only.Bank, Name = only.Name, FromFileName = true,
            };
        }

        var seen = new List<(MatchFile File, Matched Match)>();
        foreach (var account in about)
        {
            var (number, bsb) = await secrets.PrintsAsync(account, ct);
            var file = new MatchFile(number, bsb, account.LastFour, account.Kind, account.FromFileName);
            seen.Add((file, AccountMatcher.Match(file, accounts, numbers)));
        }

        var chosen = seen.Select(s => s.Match).ToArray();
        // Two of the file's accounts can't both be the same one: then neither is settled.
        foreach (var twice in chosen.Where(m => m.AccountId is not null).GroupBy(m => m.AccountId).Where(g => g.Count() > 1).Select(g => g.Key).ToList())
        {
            for (var i = 0; i < chosen.Length; i++)
            {
                if (chosen[i].AccountId == twice) chosen[i] = new(null, ImportAccountMatch.Unspecified);
            }
        }

        if (aimed is not null)
        {
            var at = Array.FindIndex(chosen, m => m.AccountId == aimed.Id);
            if (at < 0 && files.Count == 1) at = 0;
            if (at < 0 && about.Count(a => a.LastFour == aimed.LastFour) == 1) at = about.FindIndex(a => a.LastFour == aimed.LastFour);
            if (at >= 0 && chosen[at].AccountId != aimed.Id) chosen[at] = new(aimed.Id, ImportAccountMatch.Chosen);
        }

        var stored = secrets.Protect(content);
        var group = files.Count > 1 ? Guid.CreateVersion7() : (Guid?)null;
        var now = time.GetUtcNow();
        var imports = new List<ImportEntity>();
        for (var i = 0; i < files.Count; i++)
        {
            var (file, account) = (seen[i].File, about[i]);
            var accountId = chosen[i].AccountId;
            var columns = mapping;
            if (format == ImportFormat.Csv && accountId != aimedAt && await RememberedAsync(accountId, ct) is { } remembered)
            {
                columns = ImportReader.ChooseMapping(content, remembered, await theirs.LatestAsync(ct));
            }

            imports.Add(new ImportEntity
            {
                Id = Guid.CreateVersion7(),
                AccountId = accountId,
                Match = chosen[i].How,
                Section = i,
                GroupId = group,
                FileNumberPrint = file.NumberPrint,
                FileBsbPrint = file.BsbPrint,
                FileLastFour = account.LastFour,
                FileKind = account.Kind,
                FileBank = account.Bank,
                FileAccountName = account.Name,
                FileEndingFromName = account.FromFileName,
                FileName = ImportReader.FileName(request.FileName),
                Format = format,
                State = ImportState.Draft,
                CreatedBy = me.Id,
                // Listed newest first, so the file's first account comes first.
                CreatedAt = now.AddMicroseconds(-i),
                Content = group is null ? stored : null,
                Mapping = ToColumns(columns),
            });
        }

        if (group is { } shared) db.ImportFiles.Add(new ImportFileEntity { Id = shared, Content = stored });
        db.Imports.AddRange(imports);
        await db.SaveChangesAsync(ct);
        return new() { Import = ToMessage(imports[0], 0), Imports = { imports.Select(i => ToMessage(i, 0)) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetImportAccountResponse> SetImportAccount(SetImportAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var accountId = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var import = RequireDraft(await LockAsync(id, ct));
        if (import.Version != request.Version) throw RpcErrors.Stale();
        if (import.Format == ImportFormat.Feed) throw RpcErrors.Precondition("This came from a bank feed. Match its account again there.");
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct) ?? throw RpcErrors.NotFound("Account");
        account.RequireOpen();
        RequireTransactions(account);
        var mismatch = AccountMatcher.Mismatch(
            About(import), new(account.Id, account.Name, account.LastFour, account.Kind, true), await secrets.NumbersAsync(ct));
        if (mismatch.Length > 0 && !request.AcceptMismatch) throw RpcErrors.Precondition(Disagrees);

        // The account that was added for it, if any, isn't its own any more.
        if (import.AccountId != accountId) (import.AccountId, import.Match, import.MadeAccount) = (accountId, ImportAccountMatch.Chosen, false);
        import.MismatchAccepted = mismatch.Length > 0;
        if (import.Format == ImportFormat.Csv && !import.MappingChosen)
        {
            import.Mapping = ToColumns(ImportReader.MappingFor(null, false, await RememberedAsync(accountId, ct), await ContentAsync(import, ct), await theirs.LatestAsync(ct)));
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Preview = await PreviewAsync(import, ct) };
    }

    public override async Task<GetImportPreviewResponse> GetImportPreview(GetImportPreviewRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var import = await db.Imports.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw RpcErrors.NotFound("Import");
        return new() { Preview = await PreviewAsync(RequireDraft(import), ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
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
            // Its rows were never counted while nobody knew its columns.
            var limits = import.Mapping is null ? ImportLimits.Widest with { Rows = settings.Get(ProsperaSettings.ImportRows) } : null;
            ImportReader.ReadAll(import.Format, await ContentAsync(import, ct), mapping, await theirs.LatestAsync(ct), limits);
        }
        catch (ImportFileException ex)
        {
            // Such as taking the only line for a header.
            throw RpcErrors.Invalid("mapping", ex.Message);
        }

        import.Mapping = ToColumns(mapping);
        import.MappingChosen = true;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Preview = await PreviewAsync(import, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ConfirmImportResponse> ConfirmImport(ConfirmImportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        var newOpening = ReadOpening(read, request.NewOpening, await theirs.LatestAsync(ct));
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var import = await LockAsync(id, ct);
        // The second of a double click: the first one did it, but for the linking when that was cut off or is still going on.
        if (import.State == ImportState.Confirmed)
        {
            await transaction.CommitAsync(ct);
            return await LinkedAsync(id, ct);
        }

        RequireDraft(import);
        if (import.Version != request.Version) throw import.Format == ImportFormat.Feed ? RpcErrors.Precondition(Newer) : RpcErrors.Stale();
        if (import.Format == ImportFormat.Csv && import.Mapping is null) throw RpcErrors.Precondition("Choose what the file's columns hold first.");
        if (import.AccountId is not { } accountId) throw RpcErrors.Precondition("Choose which account the file is from first.");
        var account = RequireTransactions((await db.LockAccountAsync(accountId, ct)).RequireOpen());
        if ((await MismatchAsync(import, account, ct)).Length > 0) throw RpcErrors.Precondition(Disagrees);

        if (import.Format == ImportFormat.Feed)
        {
            await ConfirmFetchedAsync(import, account, request, newOpening, ct);
            await transaction.CommitAsync(ct);
            return await LinkedAsync(id, ct);
        }

        // Planned again under the lock: the account may have changed since the preview.
        var file = ImportReader.Read(import.Format, await ContentAsync(import, ct), ToMapping(import.Mapping), await theirs.LatestAsync(ct), import.Section);
        // Once, for both plans below: the token says whether it is still what they were shown.
        var similarDays = await SimilarDaysAsync(account.Id, ct);
        var reading = await PlanAsync(account, file, similarDays, ct);
        if (request.PlanToken.Length > 0 && request.PlanToken != PlanToken(reading)) throw RpcErrors.Stale();
        var included = request.IncludeLines.ToHashSet();
        var excluded = request.ExcludeLines.ToHashSet();
        // Rows passed over only for what was answered before, and ticked all the same, are planned as if it never was.
        var insisted = reading.Plan.Where(p => p.Answered && included.Contains(p.Row.Line)).Select(p => p.Row.Line).ToHashSet();
        if (insisted.Count > 0) reading = await ImportReader.PlanAsync(db, account.Id, file, similarDays, ct, insisted);
        RequireSaneChoice(reading, included, excluded);

        var saved = ImportPlanner.Choose(reading.Plan, p => p.State switch
        {
            RowState.New => !excluded.Contains(p.Row.Line),
            RowState.PossibleDuplicate => included.Contains(p.Row.Line),
            _ => false,
        });
        if (saved.Count == 0 && excluded.Count > 0) throw RpcErrors.Invalid("exclude_lines", "Nothing to import.");
        await MoveOpeningAsync(import, account, newOpening, reading, saved, ct);

        var rules = await db.ActiveRulesAsync(ct);
        var words = await AnswersAsync(saved.Select(p => p.Row), ct);
        var rows = saved.Select(p => ToTransaction(p, import, rules, words)).ToList();
        db.Transactions.AddRange(rows);
        await TickOlderAsync(import, rows, ct);
        await GiveIdsAsync(import, reading, ct);
        RememberRecognised(import, reading, included);
        // A caller who saw these as possible duplicates and left them out has said what they are.
        if (request.PlanToken.Length > 0) RememberAnswers(import, reading, included);
        await RememberNumberAsync(import, account, ct);

        import.State = ImportState.Confirmed;
        import.Content = null;
        import.RecordsShared = true;
        import.LinkDue = saved.Count > 0 ? time.GetUtcNow() : null;
        import.SavedCount = saved.Count;
        import.AlreadyImportedCount = reading.Plan.Count(p => p.State == RowState.AlreadyImported);
        import.DuplicatesLeftOutCount = reading.Plan.Count - import.AlreadyImportedCount - excluded.Count - saved.Count;
        import.LeftOutCount = excluded.Count;
        import.ProblemCount = file.Problems.Count;
        (import.BankBalanceCents, import.BankBalanceOn) = (file.LastBalance?.Cents, file.LastBalance?.On);
        if (import.Mapping is not null) await RememberMappingAsync(accountId, import, ct);
        changes.Record(RecordTypes.Import, import.Id, "confirmed", FieldChange.Between([], Describe(import, account)));
        await db.SaveChangesAsync(ct);
        await ReleaseFileAsync(import, ct);
        await transaction.CommitAsync(ct);
        // Cut off here, ImportLinker does it soon.
        return await LinkedAsync(id, ct);
    }

    private static void RequireSaneChoice(ImportReading reading, HashSet<int> included, HashSet<int> excluded)
    {
        if (excluded.Overlaps(included)) throw RpcErrors.Invalid("exclude_lines", "A row can't be both imported and left out.");
        if (!excluded.IsSubsetOf(reading.Plan.Where(p => p.State == RowState.New).Select(p => p.Row.Line)))
        {
            throw RpcErrors.Invalid("exclude_lines", "Only new rows can be left out. Check the rows again.");
        }
    }

    /// <summary>The import as it is once it is linked. It is saved already, so linking that fails or takes too long is no failure of it: <see cref="ImportLinker"/> does it later.</summary>
    private async Task<ConfirmImportResponse> LinkedAsync(Guid id, CancellationToken ct)
    {
        try
        {
            await linker.LinkImportAsync(id, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Linking the transfers of import {Import} failed as it was confirmed. It is tried again soon.", id);
            db.ChangeTracker.Clear();
        }

        // Gone when everything was cleared meanwhile.
        var import = await db.Imports.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw RpcErrors.NotFound("Import");
        return new() { Import = await ToMessageAsync(import, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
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
            await ReleaseFileAsync(import, ct);
        }

        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UndoImportResponse> UndoImport(UndoImportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var me = await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var import = await UndoAsync(id, request, me.Id, ct);
        await transaction.CommitAsync(ct);
        return new() { Import = await ToMessageAsync(import, ct) };
    }

    /// <summary>Removes one confirmed import, in the caller's transaction. With no request it is what shows by itself: what other imports have too is kept.</summary>
    private async Task<ImportEntity> UndoAsync(Guid id, UndoImportRequest? request, Guid me, CancellationToken ct)
    {
        // A removal can pass the account's opening to another import. So two of them must not each hold their own and wait for
        // the other's: they take all of the account's, in one order, before the account.
        var its = await db.Imports.AsNoTracking().Where(i => i.Id == id).Select(i => i.AccountId).SingleOrDefaultAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE id = {id} OR (account_id = {its} AND (state = 'Confirmed' OR (state = 'Draft' AND format = 'Feed'))) ORDER BY id FOR NO KEY UPDATE", ct);
        var import = await LockAsync(id, ct);
        if (import.State == ImportState.Undone) return import;
        if (import.State != ImportState.Confirmed) throw RpcErrors.Precondition("Only a confirmed import can be removed.");

        // The other sides of its transfers change too, so their accounts are locked.
        var accountId = import.AccountId!.Value;
        var transferIds = db.Transactions.Where(t => t.ImportId == id && t.TransferId != null).Select(t => t.TransferId);
        var otherSides = await db.Transactions.Where(t => transferIds.Contains(t.TransferId)).Select(t => t.AccountId).Distinct().ToListAsync(ct);
        var accounts = await db.LockAccountsAsync([accountId, .. otherSides], ct);
        var account = accounts[accountId];

        var plan = await PlanRemovalAsync(import, account, request?.RemoveShared == true, ct);
        if (request?.PlanToken.Length == 0) throw RpcErrors.Invalid("plan_token", "Look at what removing this would do, and send its token.");
        if (request is not null && request.PlanToken != plan.Token) throw RpcErrors.Stale();
        if (plan.Message.NeedsReopen)
        {
            if (request?.ReopenAccount != true)
            {
                throw RpcErrors.Precondition("The account is closed, and removing this would leave it with a balance. Choose to reopen it as well.");
            }

            changes.Record(RecordTypes.Account, account.Id, "changed", FieldChange.Between([RecordedField.Date("closed_on", account.ClosedOn)], [RecordedField.Date("closed_on", null)]));
            account.ClosedOn = null;
        }

        var goingIds = plan.Going;
        var linked = await db.Transactions.Where(t => goingIds.Contains(t.Id) && t.TransferId != null).ToListAsync(ct);
        await TransferLinks.ClearAsync(db, changes, linked, accounts, ct, leaving: goingIds);
        await PaymentSettler.DissolveAsync(db, changes, await db.Transactions.Where(t => goingIds.Contains(t.Id) && (t.SettledBy != null || t.Settling != Settling.None)).ToListAsync(ct), ct);
        // What another import vouches for is that import's from now on.
        foreach (var (owner, kept) in plan.Kept)
        {
            foreach (var row in await db.Transactions.Where(t => kept.Contains(t.Id)).ToListAsync(ct)) row.ImportId = owner;
            await db.ImportRecognised.Where(r => r.ImportId == owner && kept.Contains(r.TransactionId)).ExecuteDeleteAsync(ct);
            // Not linked yet, they wait with their new import.
            if (import.LinkDue is { } due) (await db.Imports.SingleAsync(i => i.Id == owner, ct)).LinkDue ??= due;
        }

        if (plan.Message.OpeningRestored) SetOpening(account, import.PreviousOpeningDate!.Value, import.PreviousOpeningBalanceCents!.Value);
        if (plan.Heir is { } heirId)
        {
            // What this import's move rests on now rests on the heir, which restores it when it goes.
            var heir = await db.Imports.SingleAsync(i => i.Id == heirId, ct);
            heir.NewOpeningDate ??= import.NewOpeningDate;
            heir.NewOpeningBalanceCents ??= import.NewOpeningBalanceCents;
            (heir.PreviousOpeningDate, heir.PreviousOpeningBalanceCents) = (import.PreviousOpeningDate, import.PreviousOpeningBalanceCents);
        }
        import.State = ImportState.Undone;
        var now = time.GetUtcNow();
        (import.RemovedAt, import.RemovedBy, import.RemovedCount, import.KeptCount) = (now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)), me, plan.Message.Removed, plan.Message.Kept);
        var about = Describe(import, account);
        about[^1] = new("saved_count", plan.Message.Removed.ToString(CultureInfo.InvariantCulture));
        changes.Record(RecordTypes.Import, id, "undone", FieldChange.Between(about, []));
        await db.SaveChangesAsync(ct);
        await StopFeedAsync(import, await db.Transactions.Where(t => goingIds.Contains(t.Id)).MinAsync(t => (DateOnly?)t.Date, ct), ct);
        await db.ImportRecognised.Where(r => r.ImportId == id).ExecuteDeleteAsync(ct);
        await MoveTicksAsync(plan.Moves, ct);
        await db.Transactions.Where(t => goingIds.Contains(t.Id)).ExecuteDeleteAsync(ct);
        foreach (var (rowId, wrote) in plan.Rewritten) await RewriteAsync(rowId, wrote, account, ct);
        await ForgetAsync(import, account, ct);
        return import;
    }

    public override async Task<GetImportResponse> GetImport(GetImportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var import = await db.Imports.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw RpcErrors.NotFound("Import");
        var holdings = await HoldingsAsync(import.AccountId is { } a ? [a] : [], ct);
        var message = ToMessage(import, 0, await ReconciledCountAsync(import, ct));
        Fill(message, holdings);
        await CountTransfersAsync(message, id, ct);
        var response = new GetImportResponse { Import = message };
        if (import.AccountId is not { } accountId) return response;

        var rows = await db.Transactions.AsNoTracking().Where(t => t.ImportId == id).OrderByDescending(t => t.Date).ThenBy(t => t.Id).ToListAsync(ct);
        var alike = holdings.Repeats.GetValueOrDefault(id) ?? [];
        var otherIds = alike.Values.ToList();
        var others = await db.Transactions.AsNoTracking().Where(t => otherIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        response.Transactions.AddRange(rows.OrderBy(r => alike.ContainsKey(r.Id) ? 0 : 1).Take(ShownTransactions).Select(r =>
        {
            var row = new ImportedTransaction { Id = r.Id.ToString(), Date = r.Date.ToProto(), Description = r.Description, AmountCents = r.AmountCents };
            if (alike.TryGetValue(r.Id, out var otherId) && others.TryGetValue(otherId, out var other))
            {
                row.Similar = new SimilarTransaction { Id = other.Id.ToString(), Date = other.Date.ToProto(), Description = other.Description };
                row.SimilarImportId = other.ImportId?.ToString() ?? "";
            }

            return row;
        }));

        var aside = await (
            from r in db.ImportRecognised.AsNoTracking()
            join t in db.Transactions.AsNoTracking() on r.TransactionId equals t.Id
            where r.ImportId == id && r.AsDate != null
            orderby r.AsDate descending, t.Id
            select new { r.AsDate, r.AsDescription, r.AsAmountCents, Taken = t }).Take(ShownTransactions).ToListAsync(ct);
        response.LeftOut.AddRange(aside.Select(a => new ImportedTransaction
        {
            Date = a.AsDate!.Value.ToProto(), Description = a.AsDescription, AmountCents = a.AsAmountCents ?? a.Taken.AmountCents,
            Similar = new SimilarTransaction { Id = a.Taken.Id.ToString(), Date = a.Taken.Date.ToProto(), Description = a.Taken.Description, AmountCents = a.Taken.AmountCents },
            SimilarImportId = a.Taken.ImportId?.ToString() ?? "",
        }));

        if (import.State == ImportState.Confirmed)
        {
            var account = await db.Accounts.AsNoTracking().SingleAsync(x => x.Id == accountId, ct);
            var keeping = await PlanRemovalAsync(import, account, false, ct);
            (response.Keeping, response.PlanToken) = (keeping.Message, keeping.Token);
            if (response.Keeping.Kept > 0)
            {
                var all = await PlanRemovalAsync(import, account, true, ct);
                (response.RemovingAll, response.RemovingAllPlanToken) = (all.Message, all.Token);
            }
        }

        return response;
    }

    /// <summary>How the import that keeps a transaction wrote it.</summary>
    private sealed record Wrote(DateOnly Date, string Description, string? BankId, long? AmountCents);

    /// <summary>
    /// What removing an import takes out, what another import keeps, and what that does to the account. The heir is the import
    /// the earlier opening passes to; the token changes with anything the removal was worked out from.
    /// </summary>
    private sealed record Removal(
        ImportRemoval Message, List<Guid> Going, List<(Guid Owner, List<Guid> Rows)> Kept, Dictionary<Guid, Wrote> Rewritten, Guid? Heir, List<TickMove> Moves, string Token);

    /// <summary>A tick that would go with its transaction.</summary>
    private sealed record LostTick(Guid TransactionId, Guid Statement, DateOnly StatementDate, DateOnly Date, long AmountCents);

    /// <summary>A tick passing from a copy that goes to the same transaction that stays.</summary>
    private sealed record TickMove(Guid From, Guid To, Guid Statement, long AmountCents);

    /// <summary>
    /// The same transaction from another import, for each ticked one that goes: the same amount, a few days away at most, dated
    /// within the statement, and on none itself. Each takes one tick.
    /// </summary>
    private async Task<List<TickMove>> TickMovesAsync(Guid importId, Guid accountId, HashSet<Guid> going, HashSet<Guid> ticked, List<LostTick> lost, CancellationToken ct)
    {
        if (lost.Count == 0) return [];
        var amounts = lost.Select(t => t.AmountCents).Distinct().ToList();
        // One kept for another import is still under this one's id here, and is another import's once this one is removed.
        var staying = (await db.Transactions.Where(t => t.AccountId == accountId && t.ImportId != null && amounts.Contains(t.AmountCents))
                .OrderBy(t => t.Date).ThenBy(t => t.Id).Select(t => new { t.Id, t.Date, t.AmountCents }).ToListAsync(ct))
            .Where(t => !going.Contains(t.Id) && !ticked.Contains(t.Id)).ToList();
        var moves = new List<TickMove>();
        foreach (var tick in lost)
        {
            var same = staying.Where(t => t.AmountCents == tick.AmountCents && t.Date <= tick.StatementDate
                    && Math.Abs(t.Date.DayNumber - tick.Date.DayNumber) <= ImportPlanner.AroundDays)
                .MinBy(t => Math.Abs(t.Date.DayNumber - tick.Date.DayNumber));
            if (same is null) continue;
            staying.Remove(same);
            moves.Add(new(tick.TransactionId, same.Id, tick.Statement, tick.AmountCents));
        }

        return moves;
    }

    private async Task MoveTicksAsync(List<TickMove> moves, CancellationToken ct)
    {
        if (moves.Count == 0) return;
        var ids = moves.SelectMany(m => new[] { m.From, m.To }).ToList();
        // One left on a statement by a date since moved past it gives way.
        await db.ReconciliationTicks.Where(k => ids.Contains(k.TransactionId)).ExecuteDeleteAsync(ct);
        db.ReconciliationTicks.AddRange(moves.Select(m => new ReconciliationTickEntity { TransactionId = m.To, ReconciliationId = m.Statement }));
        var statements = moves.Select(m => m.Statement).Distinct().ToList();
        // So that a page showing one of these as it was is refused.
        foreach (var statement in await db.Reconciliations.Where(r => statements.Contains(r.Id)).ToListAsync(ct)) statement.Revision++;
        await db.SaveChangesAsync(ct);
    }

    private async Task<Removal> PlanRemovalAsync(ImportEntity import, AccountEntity account, bool removeShared, CancellationToken ct)
    {
        var id = import.Id;
        var rows = await db.Transactions.Where(t => t.ImportId == id).OrderBy(t => t.Id)
            .Select(t => new { t.Id, t.AmountCents, Sorted = t.CategoryId != null || t.IsSplit, t.IsSplit, Noted = t.Note != "", t.TransferId, t.Version, IsAnswered = db.PaymentAnswers.Any(a => a.TransactionId == t.Id) })
            .ToListAsync(ct);
        var shared = await (
            from r in db.ImportRecognised
            join other in db.Imports on r.ImportId equals other.Id
            join t in db.Transactions on r.TransactionId equals t.Id
            where t.ImportId == id && other.Id != id && other.State == ImportState.Confirmed
            orderby r.AsDate != null, other.CreatedAt, other.Id
            select new { r.TransactionId, other.Id, other.FileName, r.AsDate, r.AsDescription, r.AsBankId, r.AsAmountCents }).ToListAsync(ct);
        // Each goes to an import that had it as it is, when one did, otherwise to the earliest that had it some way.
        var owners = shared.GroupBy(s => s.TransactionId).ToDictionary(g => g.Key, g => g.First());
        var kept = removeShared ? [] : owners;
        var going = rows.Where(r => !kept.ContainsKey(r.Id)).ToList();
        var goingIds = going.Select(r => r.Id).ToList();

        var moved = import is { PreviousOpeningDate: not null, PreviousOpeningBalanceCents: not null };
        var restore = false;
        ImportEntity? heir = null;
        if (moved && account.Source == BalanceSource.Transactions)
        {
            var date = import.PreviousOpeningDate!.Value;
            restore = account.OpeningDate == import.NewOpeningDate && account.OpeningBalanceCents == import.NewOpeningBalanceCents
                && (account.ClosedOn is null || date <= account.ClosedOn)
                && !await db.Transactions.AnyAsync(t => t.AccountId == account.Id && t.Date < date && !goingIds.Contains(t.Id), ct)
                && !await db.RecordedValues.AnyAsync(v => v.AccountId == account.Id && v.Date < date, ct);
            if (!restore) heir = await HeirAsync(import, account, kept.ToDictionary(k => k.Key, k => k.Value.Id), goingIds, ct);
        }

        // Reconciliation: which of those going are on a statement, where their ticks can go, and what stops agreeing.
        var ticks = await (from k in db.ReconciliationTicks
                           join t in db.Transactions on k.TransactionId equals t.Id
                           join r in db.Reconciliations on k.ReconciliationId equals r.Id
                           where t.AccountId == account.Id
                           orderby t.Date, t.Id
                           select new { k.TransactionId, k.ReconciliationId, r.StatementDate, r.IsFinished, t.Date, t.AmountCents }).ToListAsync(ct);
        var gone = goingIds.ToHashSet();
        var lostTicks = ticks.Where(k => gone.Contains(k.TransactionId) && k.Date <= k.StatementDate).ToList();
        var moves = await TickMovesAsync(
            id, account.Id, gone, ticks.Where(k => k.Date <= k.StatementDate).Select(k => k.TransactionId).ToHashSet(),
            [.. lostTicks.Select(k => new LostTick(k.TransactionId, k.ReconciliationId, k.StatementDate, k.Date, k.AmountCents))], ct);
        var statements = (await db.StatementsAsync([account.Id], ct))[account.Id].ToList();
        var disagreeing = new List<DateOnly>();
        var balance = restore ? import.PreviousOpeningBalanceCents!.Value : account.OpeningBalanceCents;
        foreach (var statement in statements)
        {
            balance += ticks.Where(k => k.ReconciliationId == statement.Id && k.Date <= k.StatementDate && !gone.Contains(k.TransactionId)).Sum(k => k.AmountCents)
                + moves.Where(m => m.Statement == statement.Id).Sum(m => m.AmountCents);
            if (statement.DifferenceCents == 0 && statement.ClosingCents != balance) disagreeing.Add(statement.Date);
        }

        // An amount that a split, a transfer or a statement rests on stays as it is.
        var fixedAmounts = rows.Where(r => r.IsSplit || r.TransferId != null).Select(r => r.Id)
            .Concat(ticks.Where(k => k.Date <= k.StatementDate).Select(k => k.TransactionId)).Concat(moves.Select(m => m.To)).ToHashSet();
        var otherAmounts = rows.Join(kept, r => r.Id, k => k.Key, (r, k) => (r.Id, Change: (k.Value.AsAmountCents ?? r.AmountCents) - r.AmountCents))
            .Where(a => a.Change != 0).ToList();
        var changed = otherAmounts.Where(a => !fixedAmounts.Contains(a.Id)).ToDictionary(a => a.Id, a => a.Change);

        var total = await db.Transactions.Where(t => t.AccountId == account.Id).SumAsync(t => t.AmountCents, ct);
        var before = account.OpeningBalanceCents + total;
        var after = (restore ? import.PreviousOpeningBalanceCents!.Value : account.OpeningBalanceCents) + total - going.Sum(r => r.AmountCents) + changed.Values.Sum();
        var message = new ImportRemoval
        {
            Removed = going.Count,
            Kept = rows.Count - going.Count,
            Categorised = going.Count(r => r.Sorted),
            Split = going.Count(r => r.IsSplit),
            Noted = going.Count(r => r.Noted),
            Answered = going.Count(r => r.IsAnswered),
            Linked = going.Where(r => r.TransferId != null).Select(r => r.TransferId).Distinct().Count(),
            OpeningRestored = restore,
            OpeningStays = moved && !restore,
            OpeningPassedTo = heir?.FileName ?? "",
            OpeningNow = new OpeningBalance { Date = account.OpeningDate.ToProto(), BalanceCents = account.OpeningBalanceCents },
            BalanceBeforeCents = before,
            BalanceAfterCents = after,
            AccountClosed = account.ClosedOn is not null,
            NeedsReopen = account.ClosedOn is not null && after != 0 && after != before,
            Reconciled = lostTicks.Count(k => k.IsFinished),
            TicksMoved = moves.Count,
            AmountsChanged = changed.Count,
            AmountsHeld = otherAmounts.Count - changed.Count,
            Unrecorded = await db.Imports.AnyAsync(i => i.AccountId == account.Id && i.Id != id && i.State == ImportState.Confirmed && !i.RecordsShared, ct),
        };
        message.DisagreeingStatements.AddRange(disagreeing.Select(d => d.ToProto()));
        message.SharedWith.AddRange(shared.GroupBy(s => (s.Id, s.FileName)).Select(g => new SharedImport
        {
            ImportId = g.Key.Id.ToString(), FileName = g.Key.FileName, Count = g.Count(), SimilarCount = g.Count(s => s.AsDate != null),
        }));

        // The choice, everything that would be said and done, and what it was worked out from.
        var seen = string.Create(CultureInfo.InvariantCulture,
            $"{removeShared && owners.Count > 0}|{message.ToByteString().ToBase64()}|{string.Join(';', moves.Select(m => $"{m.From}:{m.To}:{m.Statement}"))}|{string.Join(';', rows.Select(r => $"{r.Id}:{r.Version}"))}|{string.Join(';', shared.Select(s => $"{s.TransactionId}:{s.Id}"))}|{account.OpeningDate:O}:{account.OpeningBalanceCents}:{account.ClosedOn:O}:{total}:{restore}:{heir?.Id}|{string.Join(';', statements.Select(s => $"{s.Id}:{s.Version}:{s.DifferenceCents}"))}|{string.Join(';', ticks.Select(k => $"{k.TransactionId}:{k.ReconciliationId}"))}");
        return new(
            message, goingIds,
            [.. kept.GroupBy(k => k.Value.Id).Select(g => (g.Key, g.Select(k => k.Key).ToList()))],
            kept.Where(k => k.Value.AsDate is not null).ToDictionary(k => k.Key, k => new Wrote(k.Value.AsDate!.Value, k.Value.AsDescription!, k.Value.AsBankId, changed.ContainsKey(k.Key) ? k.Value.AsAmountCents : null)),
            heir?.Id,
            moves,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seen))));
    }

    /// <summary>
    /// Who an opening this import moved, and can't put back yet, passes to: the import that moved it again from there, otherwise
    /// one that moved nothing and holds something dated before the old date. Null when nothing of theirs keeps it.
    /// </summary>
    private async Task<ImportEntity?> HeirAsync(ImportEntity import, AccountEntity account, Dictionary<Guid, Guid> owners, List<Guid> goingIds, CancellationToken ct)
    {
        var others = await db.Imports.AsNoTracking()
            .Where(i => i.Id != import.Id && i.AccountId == account.Id && i.State == ImportState.Confirmed)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .Select(i => new ImportEntity
            {
                Id = i.Id, FileName = i.FileName, Format = i.Format, PreviousOpeningDate = i.PreviousOpeningDate,
                PreviousOpeningBalanceCents = i.PreviousOpeningBalanceCents, NewOpeningDate = i.NewOpeningDate,
            })
            .ToListAsync(ct);
        var built = others.LastOrDefault(i => i.PreviousOpeningDate == import.NewOpeningDate && i.PreviousOpeningBalanceCents == import.NewOpeningBalanceCents);
        if (built is not null) return built;
        if (account.OpeningDate != import.NewOpeningDate || account.OpeningBalanceCents != import.NewOpeningBalanceCents) return null;
        var earlier = await db.Transactions.Where(t => t.AccountId == account.Id && t.Date < import.PreviousOpeningDate && !goingIds.Contains(t.Id))
            .Select(t => new { t.Id, t.ImportId }).ToListAsync(ct);
        var holding = earlier.Select(t => owners.TryGetValue(t.Id, out var owner) ? owner : t.ImportId).ToHashSet();
        return others.LastOrDefault(i => i.NewOpeningDate is null && holding.Contains(i.Id));
    }

    /// <summary>A transaction kept for an import that wrote it another way takes that way: the file it came from is gone.</summary>
    private async Task RewriteAsync(Guid id, Wrote wrote, AccountEntity account, CancellationToken ct)
    {
        var row = await db.Transactions.SingleAsync(t => t.Id == id, ct);
        // Nor past the statement it is on, which would take it off.
        var statement = (await (from k in db.ReconciliationTicks
                              join r in db.Reconciliations on k.ReconciliationId equals r.Id
                              where k.TransactionId == row.Id
                              select (DateOnly?)r.StatementDate).SingleOrDefaultAsync(ct)) is { } on && row.Date <= on ? on : (DateOnly?)null;
        if (wrote.Date >= account.OpeningDate && (account.ClosedOn is null || wrote.Date <= account.ClosedOn) && (statement is null || wrote.Date <= statement)) row.Date = wrote.Date;
        row.AmountCents = wrote.AmountCents ?? row.AmountCents;
        row.Description = wrote.Description;
        row.MatchText = MatchText.From(wrote.Description);
        row.BankId = wrote.BankId is not null && !await db.Transactions.AnyAsync(t => t.AccountId == row.AccountId && t.BankId == wrote.BankId && t.Id != id, ct)
            ? wrote.BankId : null;
        row.Occurrence = 1;
        if (row.BankId is null)
        {
            var taken = await db.Transactions
                .Where(t => t.BankId == null && t.Id != id && t.AccountId == row.AccountId && t.Date == row.Date && t.AmountCents == row.AmountCents && t.MatchText == row.MatchText)
                .Select(t => t.Occurrence).ToListAsync(ct);
            if (taken.Count > 0) row.Occurrence = taken.Max() + 1;
        }

        // One at a time, so the next one sees it.
        await db.SaveChangesAsync(ct);
    }

    /// <summary>What the imports of some accounts hold now.</summary>
    private sealed record Holdings(
        Dictionary<Guid, (int Count, int Sorted, int Split, int Noted, int Linked, DateOnly First, DateOnly Last)> Sums,
        Dictionary<Guid, Dictionary<Guid, Guid>> Repeats,
        Dictionary<Guid, Guid> MayRepeat);

    private async Task<Holdings> HoldingsAsync(IReadOnlyList<Guid> accountIds, CancellationToken ct)
    {
        var rows = await db.Transactions.Where(t => accountIds.Contains(t.AccountId))
            .Select(t => new Held(t.Id, t.AccountId, t.ImportId, t.Date, t.AmountCents, t.CategoryId != null || t.IsSplit, t.IsSplit, t.Note != "",
                t.TransferId != null || t.TransferAccountId != null, db.FeedIds.Any(i => i.TransactionId == t.Id)))
            .ToListAsync(ct);
        var sums = rows.Where(r => r.ImportId is not null).GroupBy(r => r.ImportId!.Value).ToDictionary(
            g => g.Key, g => (g.Count(), g.Count(r => r.Sorted), g.Count(r => r.Split), g.Count(r => r.Noted), g.Count(r => r.Linked), g.Min(r => r.Date), g.Max(r => r.Date)));
        var (repeats, may) = (new Dictionary<Guid, Dictionary<Guid, Guid>>(), new Dictionary<Guid, Guid>());
        var order = await db.Imports.Where(i => i.AccountId != null && accountIds.Contains(i.AccountId.Value) && i.State == ImportState.Confirmed)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).Select(i => i.Id).ToListAsync(ct);
        foreach (var account in rows.GroupBy(r => r.AccountId))
        {
            var similarDays = await SimilarDaysAsync(account.Key, ct);
            var byAmount = account.GroupBy(r => r.AmountCents).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Date).ThenBy(r => r.Id).ToList());
            foreach (var import in account.Where(r => r.ImportId is not null).GroupBy(r => r.ImportId!.Value))
            {
                var pairs = Lookalikes(import, byAmount, import.Key, similarDays);
                if (pairs.Count == 0) continue;
                repeats[import.Key] = pairs.ToDictionary(p => p.Row, p => p.Other.Id);
                // Only the later of two is marked, and only when most of it is there twice: a coffee a day is not.
                var mine = order.IndexOf(import.Key);
                var earlier = pairs.Where(p => p.Other.ImportId is { } other && order.IndexOf(other) is var at && at >= 0 && at < mine)
                    .GroupBy(p => p.Other.ImportId!.Value).OrderByDescending(g => g.Count()).FirstOrDefault();
                if (earlier is not null && earlier.Count() >= 3 && earlier.Count() * 2 > import.Count()) may[import.Key] = earlier.Key;
            }
        }

        return new(sums, repeats, may);
    }

    private sealed record Held(Guid Id, Guid AccountId, Guid? ImportId, DateOnly Date, long AmountCents, bool Sorted, bool Split, bool Noted, bool Linked, bool HasFeedId);

    /// <summary>Pairs an import's rows with others of the same amount as near as a file's possible duplicates are, the nearest first, each used once.</summary>
    private static List<(Guid Row, Held Other)> Lookalikes(IEnumerable<Held> rows, Dictionary<long, List<Held>> byAmount, Guid importId, int similarDays)
    {
        var used = new HashSet<Guid>();
        var paired = new Dictionary<Guid, Held>();
        var left = rows.OrderBy(r => r.Date).ThenBy(r => r.Id).ToList();
        for (var days = 0; days <= similarDays; days++)
        {
            foreach (var row in left)
            {
                if (paired.ContainsKey(row.Id)) continue;
                var others = byAmount[row.AmountCents];
                // Sorted by date, so only those within reach are looked at.
                var (low, high) = (0, others.Count);
                while (low < high)
                {
                    var middle = (low + high) / 2;
                    if (others[middle].Date.DayNumber < row.Date.DayNumber - days) low = middle + 1;
                    else high = middle;
                }

                for (var i = low; i < others.Count && others[i].Date.DayNumber <= row.Date.DayNumber + days; i++)
                {
                    var other = others[i];
                    // Two that a feed has an id for each are two: the bank says so.
                    if (other.ImportId == importId || used.Contains(other.Id) || (row.HasFeedId && other.HasFeedId)) continue;
                    used.Add(other.Id);
                    paired.Add(row.Id, other);
                    break;
                }
            }
        }

        return [.. paired.Select(p => (p.Key, p.Value))];
    }

    private static void Fill(Import message, Holdings holdings)
    {
        var id = Guid.Parse(message.Id);
        if (holdings.Sums.TryGetValue(id, out var sums))
        {
            (message.TransactionCount, message.CategorisedCount, message.SplitCount, message.NotedCount, message.TransferCount) =
                (sums.Count, sums.Sorted, sums.Split, sums.Noted, sums.Linked);
            (message.FirstDate, message.LastDate) = (sums.First.ToProto(), sums.Last.ToProto());
        }

        message.RepeatCount = holdings.Repeats.GetValueOrDefault(id)?.Count ?? 0;
        message.MayRepeatImportId = holdings.MayRepeat.TryGetValue(id, out var repeats) ? repeats.ToString() : "";
    }

    public override async Task<ListImportsResponse> ListImports(ListImportsRequest request, ServerCallContext context)
    {
        var read = new Fields();
        var accountId = read.OptionalId("account_id", request.AccountId);
        read.ThrowIfInvalid();
        return new() { Imports = { await ListAsync(db.Imports.Where(i => accountId == null || i.AccountId == accountId), context.CancellationToken) } };
    }

    /// <summary>Those that aren't discarded, newest first, with what each holds now.</summary>
    private async Task<List<Import>> ListAsync(IQueryable<ImportEntity> which, CancellationToken ct)
    {
        var expiry = ImportDraftCleaner.Expiry(time, settings);
        // Chosen column by column: a draft's content can be megabytes.
        var imports = await which.AsNoTracking()
            .Where(i => i.State != ImportState.Discarded && (i.State != ImportState.Draft || i.Format == ImportFormat.Feed || i.CreatedAt > expiry))
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id)
            .Select(i => new ImportEntity
            {
                Id = i.Id, AccountId = i.AccountId, FileName = i.FileName, Format = i.Format, State = i.State, CreatedBy = i.CreatedBy, CreatedAt = i.CreatedAt,
                Match = i.Match, GroupId = i.GroupId, FileLastFour = i.FileLastFour, FileKind = i.FileKind, FileBank = i.FileBank,
                FileAccountName = i.FileAccountName, FileEndingFromName = i.FileEndingFromName,
                NewOpeningDate = i.NewOpeningDate, SavedCount = i.SavedCount, AlreadyImportedCount = i.AlreadyImportedCount,
                DuplicatesLeftOutCount = i.DuplicatesLeftOutCount, LeftOutCount = i.LeftOutCount, ProblemCount = i.ProblemCount, Version = i.Version, BatchId = i.BatchId, MadeAccount = i.MadeAccount,
                RemovedAt = i.RemovedAt, RemovedBy = i.RemovedBy, RemovedCount = i.RemovedCount, KeptCount = i.KeptCount, FeedAccountId = i.FeedAccountId,
            })
            .ToListAsync(ct);
        var holdings = await HoldingsAsync([.. imports.Where(i => i.AccountId is not null).Select(i => i.AccountId!.Value).Distinct()], ct);
        var listed = imports.Select(i => i.Id).ToList();
        var reconciled = await db.Transactions
            .Where(t => t.ImportId != null && listed.Contains(t.ImportId.Value)
                && db.ReconciliationTicks.Any(k => k.TransactionId == t.Id && db.Reconciliations.Any(r => r.Id == k.ReconciliationId && r.IsFinished)))
            .GroupBy(t => t.ImportId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return imports.ConvertAll(i => { var message = ToMessage(i, 0, reconciled.GetValueOrDefault(i.Id)); Fill(message, holdings); return message; });
    }

    /// <summary>Locks and loads an import until the transaction ends. Not a key lock: transactions may still be given to it. NOT_FOUND when it doesn't exist.</summary>
    private async Task<ImportEntity> LockAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE id = {id} FOR NO KEY UPDATE", ct);
        return await db.Imports.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw RpcErrors.NotFound("Import");
    }

    /// <summary>FAILED_PRECONDITION when the account's balance comes from values, which it may do since a draft was uploaded.</summary>
    private static AccountEntity RequireTransactions(AccountEntity account) => account.Source == BalanceSource.Transactions
        ? account
        : throw RpcErrors.Precondition("This account's balance doesn't come from transactions, so it has none.");

    /// <summary>FAILED_PRECONDITION unless this is a draft whose file may still be used, whether or not the cleaner has been by.</summary>
    private ImportEntity RequireDraft(ImportEntity import) => import.State switch
    {
        ImportState.Draft when import.Format == ImportFormat.Feed || import.CreatedAt > ImportDraftCleaner.Expiry(time, settings) => import,
        ImportState.Draft or ImportState.Discarded when import.Format == ImportFormat.Feed => throw RpcErrors.Precondition("This fetch doesn’t wait any more. What the bank has is fetched again."),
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

    private void SetOpening(AccountEntity account, DateOnly date, long cents)
    {
        changes.Record(RecordTypes.Account, account.Id, "changed", FieldChange.Between(
            [RecordedField.Date("opening_date", account.OpeningDate), RecordedField.Cents("opening_balance_cents", account.OpeningBalanceCents)],
            [RecordedField.Date("opening_date", date), RecordedField.Cents("opening_balance_cents", cents)]));
        (account.OpeningDate, account.OpeningBalanceCents) = (date, cents);
    }

    private static TransactionEntity ToTransaction(PlannedRow planned, ImportEntity import, IReadOnlyList<Rule> rules, IReadOnlyDictionary<string, Guid> words)
    {
        var matchText = MatchText.From(planned.Row.Description);
        var rule = RuleMatcher.First(matchText, import.AccountId!.Value, rules);
        // The bank's word sorts only what no rule does.
        var bank = rule is null && planned.Row.BankCategory is { } word && words.TryGetValue(BankWords.Key(word), out var meant) ? meant : (Guid?)null;
        var categoryId = rule?.CategoryId ?? bank;
        return new TransactionEntity
        {
            Id = Guid.CreateVersion7(),
            AccountId = import.AccountId!.Value,
            Date = planned.Row.Date,
            AmountCents = planned.Row.AmountCents,
            Description = planned.Row.Description,
            MatchText = matchText,
            CategoryId = categoryId,
            CategorisedBy = categoryId is null ? CategorySource.None : bank is null ? CategorySource.Rule : CategorySource.Bank,
            ForBudgetId = rule?.ForBudgetId,
            ForChosenBy = rule?.ForBudgetId is null ? ForSource.None : ForSource.Rule,
            ImportId = import.Id,
            BankId = planned.Row.BankId,
            Occurrence = planned.Occurrence,
        };
    }

    private async Task RememberMappingAsync(Guid accountId, ImportEntity import, CancellationToken ct)
    {
        var remembered = await db.AccountCsvMappings.SingleOrDefaultAsync(m => m.AccountId == accountId, ct);
        var columns = ToColumns(ToMapping(import.Mapping))!;
        if (remembered is null) db.AccountCsvMappings.Add(new AccountCsvMappingEntity { AccountId = accountId, Mapping = columns });
        else remembered.Mapping = columns;
    }

    private async Task<CsvMapping?> RememberedAsync(Guid? accountId, CancellationToken ct) => accountId is null
        ? null
        : ToMapping((await db.AccountCsvMappings.AsNoTracking().SingleOrDefaultAsync(m => m.AccountId == accountId, ct))?.Mapping);

    /// <summary>A recognised transaction that has no bank id takes the file's, so next time it is found for certain.</summary>
    private async Task GiveIdsAsync(ImportEntity import, ImportReading reading, CancellationToken ct)
    {
        var given = reading.Plan.Where(p => p.GivesId).ToDictionary(p => p.Recognised!.Value, p => p.Row.BankId!);
        if (given.Count == 0) return;
        var ids = given.Keys.ToList();
        foreach (var row in await db.Transactions.Where(t => ids.Contains(t.Id) && t.BankId == null).ToListAsync(ct))
        {
            row.BankId = given[row.Id];
            db.ImportGivenIds.Add(new ImportGivenIdEntity { TransactionId = row.Id, ImportId = import.Id, BankId = given[row.Id] });
        }
    }

    /// <summary>
    /// The transactions this file has too: those found as they are, and those a row was left out as a repeat of, with how the
    /// file wrote it.
    /// </summary>
    private void RememberRecognised(ImportEntity import, ImportReading reading, HashSet<int> included)
    {
        var found = reading.Plan.Where(p => p is { Recognised: not null, RepeatsInFile: false, Answered: false }).Select(p => p.Recognised!.Value).ToHashSet();
        db.ImportRecognised.AddRange(found.Select(t => new ImportRecognisedEntity { ImportId = import.Id, TransactionId = t }));
        db.ImportRecognised.AddRange(reading.Plan
            .Where(p => p.Answered || (p.State == RowState.PossibleDuplicate && !included.Contains(p.Row.Line)))
            .Select(p => (Id: p.Answered ? p.Recognised!.Value : p.SimilarTo!.Value, p.Row))
            .Where(p => !found.Contains(p.Id))
            .DistinctBy(p => p.Id)
            .Select(p => new ImportRecognisedEntity { ImportId = import.Id, TransactionId = p.Id, AsDate = p.Row.Date, AsDescription = p.Row.Description, AsBankId = p.Row.BankId, AsAmountCents = p.Row.AmountCents }));
    }

    private void RememberAnswers(ImportEntity import, ImportReading reading, HashSet<int> included) =>
        db.ImportAnswers.AddRange(reading.Plan.Where(p => p.State == RowState.PossibleDuplicate && !included.Contains(p.Row.Line)).Select(p => new ImportAnswerEntity
        {
            Id = Guid.CreateVersion7(),
            ImportId = import.Id,
            TransactionId = p.SimilarTo!.Value,
            Date = p.Row.Date,
            AmountCents = p.Row.AmountCents,
            MatchText = MatchText.From(p.Row.Description),
            BankId = p.Row.BankId,
        }));

    /// <summary>The file's number is this account's from now on, and the account gets its last four digits if it had none.</summary>
    private async Task RememberNumberAsync(ImportEntity import, AccountEntity account, CancellationToken ct)
    {
        if (import.FileNumberPrint is { } number)
        {
            var known = await db.AccountNumbers.Where(n => n.NumberPrint == number).ToListAsync(ct);
            var keyId = await secrets.KeyIdAsync(ct);
            // The last confirmation wins: it was moved, or put right.
            db.AccountNumbers.RemoveRange(known.Where(n => n.AccountId != account.Id && (n.BsbPrint == null || import.FileBsbPrint == null || n.BsbPrint == import.FileBsbPrint)));
            if (!known.Exists(n => n.AccountId == account.Id))
            {
                db.AccountNumbers.Add(new AccountNumberEntity { KeyId = keyId, AccountId = account.Id, NumberPrint = number, BsbPrint = import.FileBsbPrint });
            }
        }

        if (string.IsNullOrEmpty(account.LastFour) && import.FileLastFour is { } ending && !import.FileEndingFromName)
        {
            SetLastFour(account, ending);
            import.FilledLastFour = true;
        }
    }

    private void SetLastFour(AccountEntity account, string? ending)
    {
        changes.Record(RecordTypes.Account, account.Id, "changed",
            FieldChange.Between([new("last_four", account.LastFour ?? "")], [new("last_four", ending ?? "")]));
        account.LastFour = ending;
    }

    /// <summary>
    /// Takes back what an undone import taught: its answers, the ids it gave, and the number and last four digits it brought,
    /// unless another import of the account brought them too. What it only recognised is otherwise left as it was.
    /// </summary>
    private async Task ForgetAsync(ImportEntity import, AccountEntity account, CancellationToken ct)
    {
        await db.ImportAnswers.Where(a => a.ImportId == import.Id).ExecuteDeleteAsync(ct);
        await db.FeedIds.Where(i => i.ImportId == import.Id).ExecuteDeleteAsync(ct);
        foreach (var given in await db.ImportGivenIds.Where(g => g.ImportId == import.Id).ToListAsync(ct))
        {
            var row = await db.Transactions.SingleAsync(t => t.Id == given.TransactionId, ct);
            db.ImportGivenIds.Remove(given);
            if (row.BankId != given.BankId) continue;
            // Without an id it needs a number no identical one has.
            var taken = await db.Transactions
                .Where(t => t.BankId == null && t.Id != row.Id && t.AccountId == row.AccountId && t.Date == row.Date && t.AmountCents == row.AmountCents && t.MatchText == row.MatchText)
                .Select(t => t.Occurrence).ToListAsync(ct);
            if (taken.Contains(row.Occurrence)) row.Occurrence = taken.Max() + 1;
            row.BankId = null;
            // One at a time, so the next one sees it.
            await db.SaveChangesAsync(ct);
        }

        var others = db.Imports.Where(i => i.Id != import.Id && i.AccountId == account.Id && i.State == ImportState.Confirmed);
        if (import.FileNumberPrint is { } number && !await others.AnyAsync(i => i.FileNumberPrint == number, ct))
        {
            await db.AccountNumbers.Where(n => n.AccountId == account.Id && n.NumberPrint == number).ExecuteDeleteAsync(ct);
        }

        if (import.FilledLastFour && account.LastFour == import.FileLastFour && !await others.AnyAsync(i => i.FileLastFour == import.FileLastFour, ct))
        {
            SetLastFour(account, null);
        }

        await db.SaveChangesAsync(ct);
    }

    private static MatchFile About(ImportEntity i) => new(i.FileNumberPrint, i.FileBsbPrint, i.FileLastFour, i.FileKind, i.FileEndingFromName);

    private async Task<List<MatchAccount>> MatchAccountsAsync(CancellationToken ct) => await db.Accounts.AsNoTracking()
        .OrderBy(a => a.Name).ThenBy(a => a.Id)
        .Select(a => new MatchAccount(a.Id, a.Name, a.LastFour, a.Kind, a.ClosedOn == null && a.Source == BalanceSource.Transactions))
        .ToListAsync(ct);

    /// <summary>How the file disagrees with the account, unless someone has said it is right all the same.</summary>
    private async Task<string> MismatchAsync(ImportEntity import, AccountEntity account, CancellationToken ct) => import.MismatchAccepted
        ? ""
        : AccountMatcher.Mismatch(About(import), new(account.Id, account.Name, account.LastFour, account.Kind, true),
            await db.AccountNumbers.AsNoTracking().Where(n => n.AccountId == account.Id || n.NumberPrint == import.FileNumberPrint).ToListAsync(ct));

    private async Task<byte[]> ContentAsync(ImportEntity import, CancellationToken ct)
    {
        var stored = import.Content ?? await db.ImportFiles.Where(f => f.Id == import.GroupId).Select(f => f.Content).SingleOrDefaultAsync(ct);
        return (stored is null ? null : secrets.Open(stored)) ?? throw RpcErrors.Precondition("This file is no longer held. Upload it again.");
    }

    /// <summary>Drops a group's copy of its file once no draft reads it. One two confirmations at once both leave is cleared later.</summary>
    private Task ReleaseFileAsync(ImportEntity import, CancellationToken ct) => import.GroupId is not { } group ? Task.CompletedTask
        : db.ImportFiles.Where(f => f.Id == group && !db.Imports.Any(i => i.GroupId == group && i.State == ImportState.Draft)).ExecuteDeleteAsync(ct);

    /// <summary>Changes when what any row would do changes.</summary>
    private static string PlanToken(ImportReading reading)
    {
        var text = new StringBuilder();
        foreach (var p in reading.Plan) text.Append(CultureInfo.InvariantCulture, $"{p.Row.Line}:{(int)p.State}:{p.SimilarTo};");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Plans a draft's file against its account and what that comes to on the file's last date, the same way to show it and to save it.</summary>
    private async Task<ImportReading> PlanAsync(AccountEntity account, ParsedFile file, int similarDays, CancellationToken ct)
    {
        var balance = file.Rows.Count == 0 ? null : (await balances.DetailAsync(db.Accounts.Where(a => a.Id == account.Id), file.Rows.Max(r => r.Date), ct)).GetValueOrDefault(account.Id)?.Cents;
        return await ImportReader.PlanAsync(db, account.Id, file, similarDays, ct, stands: ((account.OpeningDate, account.OpeningBalanceCents), balance));
    }

    private async Task<ImportPreview> PreviewAsync(ImportEntity import, CancellationToken ct)
    {
        var mapping = ToMapping(import.Mapping);
        var content = await ContentAsync(import, ct);
        var fetch = import.Format == ImportFormat.Feed ? await ReadFetchAsync(import, ct) : null;
        var file = fetch?.Reading.File ?? ImportReader.Read(import.Format, content, mapping, await theirs.LatestAsync(ct), import.Section);
        var preview = new ImportPreview { Import = ToMessage(import, 0), Summary = Summarise(file) };
        if (import.Format == ImportFormat.Csv)
        {
            preview.Mapping = ToMessage(mapping);
            preview.Columns.AddRange(ImportReader.Columns(content, mapping));
        }

        var accounts = await MatchAccountsAsync(ct);
        var numbers = await secrets.NumbersAsync(ct);
        if (import.AccountId is not { } accountId)
        {
            preview.Suggestions.AddRange(await SuggestAsync(import, file, mapping, accounts, numbers, ct));
            preview.AccountNote = AccountMatcher.Match(About(import), accounts, numbers).Note;
            return preview;
        }

        preview.Suggestions.AddRange(accounts.Where(a => a.CanImport)
            .Select(a => new ImportAccountSuggestion { AccountId = a.Id.ToString(), Mismatch = AccountMatcher.Mismatch(About(import), a, numbers) }));
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == accountId, ct);
        preview.Mismatch = await MismatchAsync(import, account, ct);
        var reading = fetch?.Reading ?? await PlanAsync(account, file, await SimilarDaysAsync(account.Id, ct), ct);
        if (fetch is not null) preview.Fetch = await ToMessageAsync(fetch, ct);
        var similarIds = reading.Plan.Where(p => p.SimilarTo is not null || p.Answered).Select(p => (p.SimilarTo ?? p.Recognised)!.Value).ToList();
        var similar = await db.Transactions.Where(t => similarIds.Contains(t.Id)).Select(t => new { t.Id, t.Date, t.Description, t.AmountCents }).ToDictionaryAsync(t => t.Id, ct);

        var newRows = reading.Plan.Where(p => p.State == RowState.New).Select(p => p.Row).ToList();
        var before = newRows.Count(r => r.Date < account.OpeningDate);
        preview.Counts = new ImportCounts
        {
            NewRows = newRows.Count,
            AlreadyImported = reading.Plan.Count(p => p.State == RowState.AlreadyImported),
            PossibleDuplicates = reading.Plan.Count(p => p.State == RowState.PossibleDuplicate),
            Problems = file.Problems.Count,
        };
        preview.FirstImport = reading.FirstImport;
        preview.OpeningRequired = before > 0;
        preview.RowsBeforeOpening = before;
        preview.EarliestDate = reading.Earliest.ToProto();
        preview.PlanToken = PlanToken(reading);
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
                CanInclude = p.Answered || p.WasLeftOut,
                IsDisputed = fetch?.Content.Lines.Any(l => l.Line == p.Row.Line && l.IsDisputed) == true,
            };
            if (p.WasLeftOut) row.SkippedReason = "Looks like one that was left out or deleted before. Tick it if it is a different one.";
            if (p.Answered && similar.TryGetValue(p.Recognised!.Value, out var taken))
            {
                row.SkippedReason = $"Left out before as a repeat of “{taken.Description}” on {taken.Date.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. Tick it if it is a different one.";
            }
            if (p.SimilarTo is { } id && similar.TryGetValue(id, out var s)) row.Similar = new SimilarTransaction { Id = s.Id.ToString(), Date = s.Date.ToProto(), Description = s.Description, AmountCents = s.AmountCents, SameBankId = p.SameBankId };
            return row;
        }).Concat(file.Problems.Select(p => new ImportRow { Line = p.Line, State = ImportRowState.Problem, Problem = p.Reason })).OrderBy(r => r.Line));

        if (file.Rows.Count > 0)
        {
            var last = file.Rows.Max(r => r.Date);
            if (before == 0) preview.BalanceCheck = await CheckBalanceAsync(account, last, newRows.Sum(r => r.AmountCents), file.ClosingBalanceCents, ct);
            var first = file.Rows.Min(r => r.Date);
            if ((reading.FirstImport || before > 0) && file.Settles && file.ImpliedOpeningCents is { } opening and >= -Fields.MaxCents and <= Fields.MaxCents
                && (first, opening) != (account.OpeningDate, account.OpeningBalanceCents))
            {
                preview.SuggestedOpening = new OpeningBalance { Date = first.ToProto(), BalanceCents = opening };
                preview.SuggestedOpeningFits = reading.FirstImport && account.OpeningBalanceCents == 0;
                if (!reading.FirstImport) preview.SuggestedOpeningShiftCents = AccountFiles.Shift((account.OpeningDate, account.OpeningBalanceCents), opening, newRows);
                preview.SuggestedOpeningCheck = Checked(last, await BalanceAsync(account, (first, opening), true, [], last, ct), newRows.Sum(r => r.AmountCents), file.ClosingBalanceCents);
            }

            preview.Repeats = fetch?.Plan.Repeats ?? AccountFiles.Settle(preview.BalanceCheck is { HasDifferenceCents: true } check ? check.DifferenceCents : null, reading.Plan);
            preview.BankCategories.AddRange(await WordsAsync(CountWords(newRows, []), ct));
            if (await FindElsewhereAsync(accountId, file, ct) is { } elsewhere && elsewhere.Count > preview.Counts.AlreadyImported)
            {
                (preview.MostlyInAccountId, preview.MostlyInCount) = (elsewhere.AccountId.ToString(), elsewhere.Count);
            }
        }

        return preview;
    }

    private static ImportRow Shown(ParsedRow r) => new() { Line = r.Line, Date = r.Date.ToProto(), AmountCents = r.AmountCents, Description = r.Description };

    private static ImportFileSummary Summarise(ParsedFile file)
    {
        var summary = new ImportFileSummary { RowCount = file.Rows.Count + file.Problems.Count, ProblemCount = file.Problems.Count };
        if (file.Rows.Count == 0) return summary;
        summary.From = file.Rows.Min(r => r.Date).ToProto();
        summary.To = file.Rows.Max(r => r.Date).ToProto();
        summary.TotalCents = ImportPlanner.Total(file.Rows);
        var (last, sameDay) = ImportPlanner.Last(file.Rows);
        (summary.LastRow, summary.LastDayCount) = (Shown(last), sameDay);
        if (file.Settles && file.ClosingBalanceCents is { } closing and >= -Fields.MaxCents and <= Fields.MaxCents) summary.ClosingBalanceCents = closing;
        if (file.Settles && file.ImpliedOpeningCents is { } opening and >= -Fields.MaxCents and <= Fields.MaxCents) summary.OpeningBalanceCents = opening;
        summary.FirstRows.AddRange(file.Rows.Take(FirstRows).Select(Shown));
        return summary;
    }

    /// <summary>The accounts the file could be from, with what points to each, the likeliest first.</summary>
    private async Task<IEnumerable<ImportAccountSuggestion>> SuggestAsync(
        ImportEntity import, ParsedFile file, CsvMapping? mapping, IReadOnlyList<MatchAccount> accounts, IReadOnlyList<AccountNumberEntity> numbers, CancellationToken ct)
    {
        var about = About(import);
        var layouts = mapping is null
            ? []
            : (await db.AccountCsvMappings.AsNoTracking().ToListAsync(ct)).Where(m => ToMapping(m.Mapping) == mapping).Select(m => m.AccountId).ToHashSet();
        var scored = new List<(int Score, ImportAccountSuggestion Suggestion)>();
        foreach (var account in accounts.Where(a => a.CanImport))
        {
            var suggestion = new ImportAccountSuggestion { AccountId = account.Id.ToString(), Mismatch = AccountMatcher.Mismatch(about, account, numbers) };
            var score = 0;
            if (about.LastFour is not null && account.LastFour == about.LastFour)
            {
                score += 100;
                suggestion.Reasons.Add($"Ends {about.LastFour}, as the file does.");
            }

            var reading = await ImportReader.PlanAsync(db, account.Id, file, await SimilarDaysAsync(account.Id, ct), ct);
            var there = reading.Plan.Count(p => p.State == RowState.AlreadyImported && !p.RepeatsInFile);
            if (there > 0)
            {
                score += 60 + (there * 40 / file.Rows.Count);
                suggestion.Reasons.Add(there == 1 ? "1 of its rows is already there." : string.Create(CultureInfo.InvariantCulture, $"{there} of its rows are already there."));
            }

            if (file is { ClosingBalanceCents: { } closing, Rows.Count: > 0 } && !reading.FirstImport)
            {
                var added = reading.Plan.Where(p => p.State == RowState.New).Sum(p => p.Row.AmountCents);
                var entity = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id, ct);
                if ((await CheckBalanceAsync(entity, file.Rows.Max(r => r.Date), added, closing, ct)) is { DifferenceCents: 0, HasDifferenceCents: true })
                {
                    score += 30;
                    suggestion.Reasons.Add("Its balance fits the file's.");
                }
            }

            if (layouts.Contains(account.Id))
            {
                score += 10;
                suggestion.Reasons.Add("Same columns as its last file.");
            }

            scored.Add((score, suggestion));
        }

        // A stable sort: equals stay in name order.
        return scored.OrderByDescending(s => s.Score).Select(s => s.Suggestion);
    }

    /// <summary>Most of the rows being in another account is how a wrong account shows. Null when none has most of them.</summary>
    private async Task<(Guid AccountId, int Count)?> FindElsewhereAsync(Guid? accountId, ParsedFile file, CancellationToken ct)
    {
        var rows = file.Rows.GroupBy(r => (r.Date, r.AmountCents, MatchText: MatchText.From(r.Description))).ToDictionary(g => g.Key, g => g.Count());
        var (from, to) = (file.Rows.Min(r => r.Date), file.Rows.Max(r => r.Date));
        var amounts = file.Rows.Select(r => r.AmountCents).Distinct().ToList();
        var others = await db.Transactions
            .Where(t => (accountId == null || t.AccountId != accountId) && t.Date >= from && t.Date <= to && amounts.Contains(t.AmountCents))
            .GroupBy(t => new { t.AccountId, t.Date, t.AmountCents, t.MatchText })
            .Select(g => new { g.Key.AccountId, g.Key.Date, g.Key.AmountCents, g.Key.MatchText, Count = g.Count() })
            .ToListAsync(ct);
        var best = others.GroupBy(o => o.AccountId)
            .Select(g => (AccountId: g.Key, Count: g.Sum(o => Math.Min(o.Count, rows.GetValueOrDefault((o.Date, o.AmountCents, o.MatchText))))))
            .OrderByDescending(a => a.Count).ThenBy(a => a.AccountId).FirstOrDefault();
        return best.Count < 2 || best.Count * 2 <= file.Rows.Count ? null : best;
    }

    /// <summary>The balances on the file's last date; null when the account wasn't open then.</summary>
    private async Task<ImportBalanceCheck?> CheckBalanceAsync(AccountEntity account, DateOnly date, long newCents, long? fileCents, CancellationToken ct)
    {
        if ((await balances.DetailAsync(db.Accounts.Where(a => a.Id == account.Id), date, ct)).GetValueOrDefault(account.Id) is not { } now) return null;
        return Checked(date, now.Cents, newCents, fileCents);
    }

    private static ImportBalanceCheck Checked(DateOnly date, long nowCents, long newCents, long? fileCents)
    {
        var check = new ImportBalanceCheck { AsOf = date.ToProto(), BalanceNowCents = nowCents, NewRowsCents = newCents, BalanceAfterCents = nowCents + newCents };
        if (fileCents is { } cents and >= -Fields.MaxCents and <= Fields.MaxCents)
        {
            check.FileBalanceCents = cents;
            check.DifferenceCents = cents - check.BalanceAfterCents;
        }

        return check;
    }

    private (DateOnly Date, long Cents)? ReadOpening(Fields read, OpeningBalance? opening, DateOnly latest)
    {
        if (opening is null) return null;
        var date = read.PastDay("new_opening", opening.Date, latest, "Enter the opening date.");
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
        new("saved_count", import.SavedCount.ToString(CultureInfo.InvariantCulture)),
    ];

    /// <summary>What Prospera linked of an import's, and what waits for another account's file.</summary>
    private async Task CountTransfersAsync(Import message, Guid id, CancellationToken ct)
    {
        var rows = db.Transactions.Where(t => t.ImportId == id);
        message.LinkedCount = await rows.WithoutStraightThrough(db).CountAsync(t => t.TransferId != null && t.LinkedBy == LinkSource.Prospera, ct);
        message.StraightThroughCount = await rows.ThatWentStraightThrough(db).CountAsync(t => t.LinkedBy == LinkSource.Prospera && t.AmountCents > 0, ct);
        var earlier = (await db.Changes.AsNoTracking().Include(c => c.Fields).Where(c => c.RecordId == id && c.RecordType == RecordTypes.Import && c.Action == PaymentLinker.EarlierChanged).ToListAsync(ct))
            .Select(c => c.Fields.ToDictionary(f => f.Field, f => f.New ?? "")).ToList();
        if (earlier.Count > 0)
        {
            message.EarlierChangedCount = earlier.Sum(f => int.Parse(f["count"], CultureInfo.InvariantCulture));
            message.EarlierChangedFrom = earlier.Min(f => DateOnly.ParseExact(f["date"], "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToProto();
        }

        message.WaitingCount = await rows.CountAsync(t => t.TransferAccountId != null && db.Accounts.Any(a => a.Id == t.TransferAccountId && a.Source == BalanceSource.Transactions), ct);
    }

    private async Task<Import> ToMessageAsync(ImportEntity import, CancellationToken ct)
    {
        var message = ToMessage(import, 0, await ReconciledCountAsync(import, ct));
        Fill(message, await HoldingsAsync(import.AccountId is { } account ? [account] : [], ct));
        await CountTransfersAsync(message, import.Id, ct);
        return message;
    }

    /// <summary>Those from before an opening it moved back leave the statements agreeing when they go with it.</summary>
    private async Task<int> ReconciledCountAsync(ImportEntity import, CancellationToken ct)
    {
        var movedBackFrom = import.NewOpeningDate < import.PreviousOpeningDate ? import.PreviousOpeningDate : null;
        var ids = await db.Transactions.Where(t => t.ImportId == import.Id && (movedBackFrom == null || t.Date >= movedBackFrom))
            .Select(t => t.Id).ToListAsync(ct);
        return (await db.ReconciledOnAsync(ids, ct)).Count;
    }

    private static Import ToMessage(ImportEntity import, int categorised, int reconciled = 0) => new()
    {
        Id = import.Id.ToString(),
        AccountId = import.AccountId?.ToString() ?? "",
        AccountMatch = import.Match,
        GroupId = import.GroupId?.ToString() ?? "",
        FileAccount = new ImportFileAccount
        {
            LastFour = import.FileLastFour ?? "", Kind = import.FileKind ?? AccountKind.Unspecified, Bank = import.FileBank ?? "",
            Name = FileAccount.IsShortened(import.FileAccountName) ? "" : import.FileAccountName ?? "", FromFileName = import.FileEndingFromName,
        },
        FileName = import.FileName,
        Format = import.Format switch
        {
            ImportFormat.Csv => ImportFileFormat.Csv,
            ImportFormat.Ofx => ImportFileFormat.Ofx,
            ImportFormat.Feed => ImportFileFormat.Feed,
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
        RemovedAt = import.RemovedAt?.ToTimestamp(),
        RemovedBy = import.RemovedBy?.ToString() ?? "",
        RemovedCount = import.RemovedCount,
        KeptCount = import.KeptCount,
        BatchId = import.BatchId?.ToString() ?? "",
        MadeAccount = import.MadeAccount,
        FeedAccountId = import.FeedAccountId?.ToString() ?? "",
        Version = import.Version,
    };
}
