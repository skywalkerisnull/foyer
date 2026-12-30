using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Imports;

// Several drafts at once, and what the bank's own words for categories mean.
public sealed partial class ImportGrpcService
{
    private const int MaxWords = 200;

    /// <summary>Planning holds every row of an account's files, so one plan is worked out at a time, whoever asks.</summary>
    private static readonly SemaphoreSlim OnePlan = new(1);

    /// <summary>A plan, and the drafts it is of, without their files.</summary>
    private sealed record Planned(GetImportPlanResponse Answer, IReadOnlyDictionary<Guid, ImportEntity> Drafts);

    /// <summary>What a group of drafts leaves behind once it is planned, to compare with the others.</summary>
    /// <param name="Rows">How often each row it would save is in it, by a number that stands for the row.</param>
    private sealed record Left(IReadOnlyDictionary<int, int> Rows, int Count);

    public override async Task<GetImportPlanResponse> GetImportPlan(GetImportPlanRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var asked = request.ImportIds.Select(i => RpcErrors.ParseId("import_ids", i)).ToHashSet();
        var me = (await current.GetAsync(ct))?.Id ?? Guid.Empty;
        await OnePlan.WaitAsync(ct);
        try
        {
            return (await PlanDraftsAsync(asked, me, ct)).Answer;
        }
        finally
        {
            OnePlan.Release();
        }
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<PrepareImportsResponse> PrepareImports(PrepareImportsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var ids = request.ImportIds.Select(i => RpcErrors.ParseId("import_ids", i)).ToHashSet();
        if (ids.Count == 0) throw RpcErrors.Invalid("import_ids", "Choose at least one file.");
        var me = await current.RequireAsync(ct);
        await OnePlan.WaitAsync(ct);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var wanted = ids.ToArray();
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE id = ANY({wanted}) ORDER BY id FOR NO KEY UPDATE", ct);
            var (shown, drafts) = await PlanDraftsAsync(ids, me.Id, ct);
            if (shown.PlanToken != request.PlanToken) throw RpcErrors.Stale();
            var answer = await PrepareAsync(shown, drafts, request, ct);
            await transaction.CommitAsync(ct);
            return answer;
        }
        finally
        {
            OnePlan.Release();
        }
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UndoImportsResponse> UndoImports(UndoImportsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var batch = RpcErrors.ParseId("batch_id", request.BatchId);
        var me = await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Every import of the accounts, as removing one can pass its opening to another and an account takes its own with it; then the accounts,
        // with those on the other side of a transfer. One order throughout, as a confirm has it.
        var mine = db.Imports.Where(i => i.BatchId == batch && i.State != ImportState.Discarded);
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM imports WHERE batch_id = {batch} OR account_id IN (SELECT account_id FROM imports WHERE batch_id = {batch}) ORDER BY id FOR UPDATE", ct);
        var its = await mine.Where(i => i.AccountId != null).Select(i => new { i.AccountId, i.MadeAccount }).ToListAsync(ct);
        if (its.Count == 0) throw RpcErrors.NotFound("Import");
        var transfers = db.Transactions.Where(t => t.TransferId != null && mine.Any(i => i.Id == t.ImportId)).Select(t => t.TransferId);
        var otherSides = await db.Transactions.Where(t => transfers.Contains(t.TransferId)).Select(t => t.AccountId).Distinct().ToListAsync(ct);
        await db.LockAccountsAsync([.. its.Select(i => i.AccountId!.Value), .. otherSides], ct);
        if (ImportBatch.Token(await ListAsync(mine, ct)) != request.BatchToken) throw RpcErrors.Stale();

        // Those that moved an opening go last, the furthest back first: each then finds the opening it left.
        var going = await mine.Where(i => i.State == ImportState.Confirmed)
            .OrderBy(i => i.NewOpeningDate != null).ThenBy(i => i.NewOpeningDate).ThenByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id).Select(i => i.Id).ToListAsync(ct);
        foreach (var id in going)
        {
            db.ChangeTracker.Clear();
            await UndoAsync(id, null, me.Id, ct);
        }

        var response = new UndoImportsResponse();
        foreach (var account in its.Where(i => i.MadeAccount).Select(i => i.AccountId!.Value).Distinct().Order())
        {
            db.ChangeTracker.Clear();
            if (!await accountService.DeleteUnusedAsync(account, batch, ct)) response.KeptAccountIds.Add(account.ToString());
        }

        await transaction.CommitAsync(ct);
        return response;
    }

    /// <summary>Works out what importing the drafts would do. One account's files are read at a time, and let go of before the next.</summary>
    private async Task<Planned> PlanDraftsAsync(IReadOnlySet<Guid> asked, Guid me, CancellationToken ct)
    {
        var waiting = await WaitingAsync(ct);
        var chosen = DraftChoice.Of([.. waiting.Select(w => w.Size)], asked, me)
            ?? throw RpcErrors.Precondition("These files are too much to look at together. Leave some out, and import them after the rest.");
        var drafts = waiting.Where(w => chosen.Contains(w.Draft.Id)).Select(w => w.Draft).ToList();
        var (accounts, numbers) = (await MatchAccountsAsync(ct), await secrets.NumbersAsync(ct));
        var today = await theirs.LatestAsync(ct);

        var says = new List<DraftSays>();
        foreach (var draft in drafts)
        {
            // It may be known by now, though it wasn't when it was uploaded.
            var id = draft.AccountId ?? AccountMatcher.Match(About(draft), accounts, numbers).AccountId;
            var file = id is null && draft.FileNumberPrint is null ? (await TryReadAsync(draft, null, null, today, ct)).File : null;
            says.Add(new(draft.Id, id, draft.FileNumberPrint, draft.FileBsbPrint, file is { Rows.Count: > 0 } ? PrintOf(file) : null));
        }

        var byId = drafts.ToDictionary(d => d.Id);
        var groups = DraftGroups.Of(says);
        var response = new GetImportPlanResponse();
        var left = new List<Left>();
        var words = new Dictionary<string, (string Name, int Count)>();
        foreach (var group in groups)
        {
            var (planned, rows) = await PlanAccountAsync([.. group.Drafts.Select(d => byId[d])], group.AccountId, numbers, today, ct);
            planned.MayBe.Add(group.MayBe);
            response.Accounts.Add(planned);
            CountWords(rows, words);
            left.Add(new(rows.GroupBy(r => HashCode.Combine(r.Date, r.AmountCents, MatchText.From(r.Description))).ToDictionary(g => g.Key, g => g.Count()), rows.Count));
        }

        // Two that don't both say which account they are from may be from one all the same.
        for (var i = 0; i < left.Count; i++)
        {
            for (var j = i + 1; j < left.Count; j++)
            {
                var (one, other) = (response.Accounts[i], response.Accounts[j]);
                if (one.MayBe.Contains(j) || (Knows(one) && Knows(other))) continue;
                var shared = left[i].Rows.Sum(r => Math.Min(r.Value, left[j].Rows.GetValueOrDefault(r.Key)));
                if (shared < 2 || shared * 2 <= Math.Min(left[i].Count, left[j].Count)) continue;
                one.MayBe.Add(j);
                other.MayBe.Add(i);
            }
        }

        response.BankCategories.AddRange(await WordsAsync(words, ct));
        // Another draft that comes or goes changes nothing here, so those aren't in it.
        response.PlanToken = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(response.ToString())));
        response.Others.Add(waiting.Where(w => !chosen.Contains(w.Draft.Id)).Select(w => ToMessage(w.Draft, 0)));
        return new(response, byId);

        static bool Knows(ImportPlanAccount account) => account.HasNumber || account.AccountId.Length > 0;
    }

    /// <summary>The drafts that wait, the earliest first, without their files.</summary>
    private async Task<List<(ImportEntity Draft, WaitingDraft Size)>> WaitingAsync(CancellationToken ct)
    {
        var expiry = ImportDraftCleaner.Expiry(time, settings);
        var found = await db.Imports.AsNoTracking().Where(i => i.State == ImportState.Draft && i.Format != ImportFormat.Feed && i.CreatedAt > expiry).OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .Select(i => new
            {
                Draft = new ImportEntity
                {
                    Id = i.Id, AccountId = i.AccountId, FileName = i.FileName, Format = i.Format, State = i.State, CreatedBy = i.CreatedBy, CreatedAt = i.CreatedAt, Mapping = i.Mapping,
                    MappingChosen = i.MappingChosen, Match = i.Match, Section = i.Section, GroupId = i.GroupId, FileNumberPrint = i.FileNumberPrint, FileBsbPrint = i.FileBsbPrint,
                    FileLastFour = i.FileLastFour, FileKind = i.FileKind, FileBank = i.FileBank, FileAccountName = i.FileAccountName, FileEndingFromName = i.FileEndingFromName,
                    MismatchAccepted = i.MismatchAccepted, BatchId = i.BatchId, MadeAccount = i.MadeAccount, Version = i.Version,
                },
                Own = i.Content == null ? 0 : i.Content.Length,
                Shared = db.ImportFiles.Where(f => f.Id == i.GroupId).Select(f => f.Content.Length).FirstOrDefault(),
            })
            .ToListAsync(ct);
        // The accounts of one file share it.
        var sharing = found.Where(f => f.Draft.GroupId is not null).CountBy(f => f.Draft.GroupId!.Value).ToDictionary();
        return found.ConvertAll(f => (f.Draft, new WaitingDraft(f.Draft.Id, f.Draft.CreatedBy, f.Own + (f.Draft.GroupId is { } group ? f.Shared / sharing[group] : 0))));
    }

    /// <summary>Plans one account's drafts, in the order to confirm them. Also gives the rows that would be saved.</summary>
    private async Task<(ImportPlanAccount Plan, IReadOnlyList<ParsedRow> Rows)> PlanAccountAsync(
        IReadOnlyList<ImportEntity> drafts, Guid? accountId, IReadOnlyList<AccountNumberEntity> numbers, DateOnly today, CancellationToken ct)
    {
        var account = accountId is null ? null : await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == accountId, ct);
        var now = account is null ? null : new AccountNow(account.OpeningDate, account.OpeningBalanceCents, !await db.Transactions.AnyAsync(t => t.AccountId == account.Id, ct));
        var remembered = await RememberedAsync(accountId, ct);
        var byId = drafts.ToDictionary(d => d.Id);
        var order = drafts.Select(d => d.Id).ToList();
        if (drafts.Count > 1)
        {
            // Read once for the dates alone: only one file's rows are held at a time.
            var dates = new List<(Guid, DateOnly?, DateOnly?)>();
            foreach (var draft in drafts)
            {
                var rows = (await TryReadAsync(draft, account, remembered, today, ct)).File?.Rows;
                dates.Add((draft.Id, rows?.Min(r => (DateOnly?)r.Date), rows?.Max(r => (DateOnly?)r.Date)));
            }

            order = [.. AccountFiles.Order(now, dates)];
        }

        // Everything on it, whatever its date.
        long? latest = account is null ? null : account.OpeningBalanceCents + await db.Transactions.Where(t => t.AccountId == account.Id).SumAsync(t => t.AmountCents, ct);
        var similarDays = account is null ? settings.Get(ProsperaSettings.DuplicateDays) : await SimilarDaysAsync(account.Id, ct);
        var files = new AccountFiles(now, similarDays, ct);
        var elsewhere = new Dictionary<Guid, int>();
        foreach (var draft in order.Select(id => byId[id]))
        {
            var (file, canOpen) = await TryReadAsync(draft, account, remembered, today, ct);
            var holds = file is { Rows.Count: > 0 };
            var there = holds ? await FindElsewhereAsync(accountId, file!, ct) : null;
            if (there is { } other) elsewhere[other.AccountId] = elsewhere.GetValueOrDefault(other.AccountId) + other.Count;
            files.Add(new(draft.Id, file, holds && account is not null ? (await ImportReader.ExistingAsync(db, account.Id, file!, similarDays, ct)).Rows : [],
                holds && account is not null ? (await balances.DetailAsync(db.Accounts.Where(a => a.Id == account.Id), file!.Rows.Max(r => r.Date), ct)).GetValueOrDefault(account.Id)?.Cents : null,
                account is not null && !draft.MismatchAccepted && AccountMatcher.Mismatch(About(draft), new(account.Id, account.Name, account.LastFour, account.Kind, true), numbers).Length > 0,
                account is null ? 0 : there?.Count ?? 0, canOpen, latest));
        }

        files.Finish();
        var about = drafts.FirstOrDefault(d => d.FileNumberPrint is not null) ?? drafts[0];
        var plan = new ImportPlanAccount
        {
            AccountId = account?.Id.ToString() ?? "", FileAccount = ToMessage(about, 0).FileAccount, HasNumber = about.FileNumberPrint is not null, OpeningKnown = files.OpeningKnown, BalanceUnsaid = files.BalanceUnsaid, GoesByDates = files.GoesByDates,
            Files = { files.Files.Select(f => ToMessage(f, byId[f.Id])) },
            Gaps = { files.Gaps().Select(g => new ImportGap { From = g.From.ToProto(), To = g.To.ToProto() }) },
        };
        // For an account that is here it only matters where a file waits for it.
        if (elsewhere.Count > 0 && (account is null || files.Files.Any(f => f.Hold == ImportHold.Elsewhere)))
        {
            var most = elsewhere.OrderByDescending(e => e.Value).ThenBy(e => e.Key).First();
            (plan.MostlyInAccountId, plan.MostlyInCount) = (most.Key.ToString(), most.Value);
        }

        if (files.Ending() is not { } ending) return (plan, files.Rows);
        (plan.TransactionCount, plan.From, plan.To) = (files.Rows.Count, files.Rows.Min(r => r.Date).ToProto(), files.Rows.Max(r => r.Date).ToProto());
        (plan.MoneyInCents, plan.MoneyOutCents) = (files.Files.Sum(f => f.InCents), files.Files.Sum(f => f.OutCents));
        if (files.Opening is { } opening) plan.Opening = new OpeningBalance { Date = opening.Date.ToProto(), BalanceCents = opening.Cents };
        plan.EndingOn = ending.On.ToProto();
        if (files.LastRow is { } last) (plan.LastRow, plan.LastDayCount) = (Shown(last), files.Rows.Count(r => r.Date == last.Date));
        if (ending.Cents is { } cents) plan.EndingCents = cents;
        if (ending.OutBy is { } outBy) plan.DifferenceCents = outBy;
        return (plan, files.Rows);
    }

    private static ImportPlanFile ToMessage(FilePlan plan, ImportEntity draft)
    {
        var message = new ImportPlanFile
        {
            Import = ToMessage(draft, 0), Hold = plan.Hold, NewRows = plan.NewRows, AlreadyHere = plan.AlreadyHere, Problems = plan.Problems, PossibleDuplicates = plan.Possible,
            CountedRepeats = { plan.Counted.Take(5).Select(Shown) },
            Repeats = plan.Repeats, From = plan.From.ToProto(), To = plan.To.ToProto(), MoneyInCents = plan.InCents, MoneyOutCents = plan.OutCents,
        };
        if (plan.NewOpening is { } opening) message.NewOpening = new OpeningBalance { Date = opening.Date.ToProto(), BalanceCents = opening.Cents };
        if (plan.OutByCents is { } outBy) message.OutByCents = outBy;
        return message;
    }

    /// <summary>Checks every answer, then adds the accounts and gives each draft its own, in the caller's transaction.</summary>
    private async Task<PrepareImportsResponse> PrepareAsync(GetImportPlanResponse shown, IReadOnlyDictionary<Guid, ImportEntity> drafts, PrepareImportsRequest request, CancellationToken ct)
    {
        var asked = shown.Accounts.Where(ImportAnswers.IsAsked).ToList();
        var (accounts, numbers) = (await MatchAccountsAsync(ct), await secrets.NumbersAsync(ct));
        var errors = ImportAnswers.Check(asked, request.Answers, accounts, (id, account) => AccountMatcher.Mismatch(About(drafts[id]), account, numbers), Differ);
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        await RememberWordsAsync(request.BankCategories, ct);

        var made = new Dictionary<string, Guid>();
        foreach (var (at, answer) in request.Answers.Index().Where(a => a.Item.AnswerCase == ImportAccountAnswer.AnswerOneofCase.NewAccount))
        {
            var account = asked.Single(a => ImportAnswers.Key(a) == answer.ImportId);
            // Worked back from the latest balance: the files' own, or the one typed because they give none.
            var opening = account.OpeningKnown ? account.Opening.BalanceCents : answer.NewAccount.LatestBalanceCents - account.MoneyInCents + account.MoneyOutCents;
            try
            {
                made[answer.ImportId] = (await accountService.AddAsync(new()
                {
                    Name = answer.NewAccount.Name, Kind = answer.NewAccount.Kind, Owners = { answer.NewAccount.Owners }, Source = BalanceSource.Transactions,
                    Institution = account.FileAccount.Bank, LastFour = account.FileAccount.LastFour, OpeningDate = account.From, OpeningBalanceCents = opening,
                }, ct)).Id;
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.InvalidArgument && ex.GetRpcStatus()?.GetDetail<Google.Rpc.BadRequest>() is { } wrong)
            {
                throw RpcErrors.Invalid(wrong.FieldViolations.GroupBy(v => v.Field).ToDictionary(v => $"answers[{at}].{v.Key}", v => v.First().Description));
            }
        }

        // Those that share nothing yet are one batch from here on. One that was prepared before stays with the files it was prepared with.
        var batch = Guid.CreateVersion7();
        var answers = request.Answers.ToDictionary(a => a.ImportId);
        var response = new PrepareImportsResponse();
        foreach (var account in shown.Accounts)
        {
            var key = ImportAnswers.Key(account);
            Guid target;
            if (account.AccountId.Length > 0) target = Guid.Parse(account.AccountId);
            else if (!answers.TryGetValue(key, out var answer)) continue;
            else target = Resolve(answer);
            var isMade = made.ContainsValue(target);
            foreach (var file in account.Files.Where(f => f.Hold is not (ImportHold.Mismatch or ImportHold.Unreadable)))
            {
                await AttachAsync(Guid.Parse(file.Import.Id), target, isMade, batch, numbers, ct);
            }

            if (account.AccountId.Length == 0 && !made.ContainsKey(key)) continue;
            var ready = account.Clone();
            ready.AccountId = target.ToString();
            response.Ready.Add(ready);
        }

        return response;

        Guid Resolve(ImportAccountAnswer answer) => answer.AnswerCase switch
        {
            ImportAccountAnswer.AnswerOneofCase.NewAccount => made[answer.ImportId],
            ImportAccountAnswer.AnswerOneofCase.SameAs => Resolve(answers[answer.SameAs]),
            _ => Guid.Parse(answer.AccountId),
        };

        // Two full numbers that can't be one account's.
        bool Differ(Guid one, Guid other) => drafts[one] is { FileNumberPrint: { } a } first && drafts[other] is { FileNumberPrint: { } b } second
            && (a != b || (first.FileBsbPrint is { } x && second.FileBsbPrint is { } y && x != y));
    }

    /// <summary>Gives a draft its account, as SetImportAccount does, and its batch.</summary>
    private async Task AttachAsync(Guid id, Guid accountId, bool isMade, Guid batch, IReadOnlyList<AccountNumberEntity> numbers, CancellationToken ct)
    {
        var import = await db.Imports.SingleAsync(i => i.Id == id, ct);
        import.BatchId ??= batch;
        if (import.AccountId != accountId)
        {
            (import.AccountId, import.Match, import.MadeAccount) = (accountId, ImportAccountMatch.Chosen, isMade);
            if (isMade)
            {
                // The plan was made with its own columns. The account has only what these files say.
                var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == accountId, ct);
                import.MismatchAccepted = AccountMatcher.Mismatch(About(import), new(account.Id, account.Name, account.LastFour, account.Kind, true), numbers).Length > 0;
            }
            else if (import.Format == ImportFormat.Csv)
            {
                import.Mapping = ToColumns(ImportReader.MappingFor(ToMapping(import.Mapping), import.MappingChosen, await RememberedAsync(accountId, ct), await ContentAsync(import, ct), await theirs.LatestAsync(ct)));
            }
        }

        await db.SaveChangesAsync(ct);
        // Its file can be megabytes, and there are more to come.
        db.Entry(import).State = EntityState.Detached;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetBankCategoriesResponse> SetBankCategories(SetBankCategoriesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RememberWordsAsync(request.Choices, ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    /// <summary>Remembers what the bank's words mean, in the caller's transaction.</summary>
    private async Task RememberWordsAsync(IReadOnlyCollection<BankCategoryChoice> choices, CancellationToken ct)
    {
        if (choices.Count > MaxWords) throw RpcErrors.Invalid("choices", "That is too many words at once.");
        var wanted = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        foreach (var choice in choices)
        {
            var key = BankWords.Key(BankWords.Read(choice.Name) ?? throw RpcErrors.Invalid("choices", "One of the words is empty or too long."));
            if (key.Length > BankCategoryEntity.NameMax) throw RpcErrors.Invalid("choices", "One of the words is empty or too long.");
            if (BankWords.IsTransfer(key)) throw RpcErrors.Invalid("choices", "Transfers have no category. Prospera finds both sides of them.");
            wanted[key] = choice.CategoryId.Length == 0 ? null : RpcErrors.ParseId("category_id", choice.CategoryId);
        }

        var ids = wanted.Values.OfType<Guid>().Distinct().ToList();
        if (await db.Categories.CountAsync(c => ids.Contains(c.Id) && !c.Archived, ct) != ids.Count) throw RpcErrors.Invalid("category_id", "Choose a category that is in use.");
        // In one order, so that two people answering at once wait for each other and neither fails.
        foreach (var (key, category) in wanted.OrderBy(w => w.Key, StringComparer.Ordinal))
        {
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO bank_categories (name, category_id) VALUES ({key}, {category}) ON CONFLICT (name) DO UPDATE SET category_id = excluded.category_id", ct);
        }
    }

    /// <summary>
    /// What a draft's file holds, read as confirming it into this account would: by the account's columns when the draft isn't its yet. Null when its columns aren't
    /// known or it can't be read by them, or when it can't be opened any more.
    /// </summary>
    private async Task<(ParsedFile? File, bool CanOpen)> TryReadAsync(ImportEntity draft, AccountEntity? account, CsvMapping? remembered, DateOnly today, CancellationToken ct)
    {
        var stored = await db.Imports.Where(i => i.Id == draft.Id).Select(i => i.Content).SingleOrDefaultAsync(ct)
            ?? await db.ImportFiles.Where(f => f.Id == draft.GroupId).Select(f => f.Content).SingleOrDefaultAsync(ct);
        if ((stored is null ? null : secrets.Open(stored)) is not { } content) return (null, false);
        try
        {
            var mapping = ToMapping(draft.Mapping);
            if (draft.Format == ImportFormat.Csv && account is not null && draft.AccountId != account.Id) mapping = ImportReader.MappingFor(mapping, draft.MappingChosen, remembered, content, today);
            if (draft.Format == ImportFormat.Csv && mapping is null) return (null, true);
            var file = ImportReader.Read(draft.Format, content, mapping, today, draft.Section);
            // A balance no account can have says nothing, nor one worked out without a row that couldn't be read. AccountFiles knows when one row's counts.
            var counts = file.Problems.Count == 0;
            return (file with { ClosingBalanceCents = counts ? Possible(file.ClosingBalanceCents) : null, ImpliedOpeningCents = counts ? Possible(file.ImpliedOpeningCents) : null }, true);
        }
        catch (ImportFileException)
        {
            return (null, true);
        }

        static long? Possible(long? cents) => cents is >= -Fields.MaxCents and <= Fields.MaxCents ? cents : null;
    }

    /// <summary>An account's balance on a day with the opening and the rows it would have by then.</summary>
    private async Task<long> BalanceAsync(AccountEntity? account, (DateOnly Date, long Cents) opening, bool moved, IReadOnlyList<ParsedRow> rows, DateOnly day, CancellationToken ct)
    {
        var added = rows.Where(r => r.Date <= day).Sum(r => r.AmountCents);
        if (account is null) return opening.Cents + added;
        var now = (await balances.DetailAsync(db.Accounts.Where(a => a.Id == account.Id), day, ct)).GetValueOrDefault(account.Id)?.Cents;
        return added + (now is null ? opening.Cents : moved ? opening.Cents + now.Value - account.OpeningBalanceCents : now.Value);
    }

    /// <summary>The same for two files with the same rows, whatever they are called.</summary>
    private static string PrintOf(ParsedFile file)
    {
        var text = new StringBuilder();
        foreach (var r in file.Rows.Select(r => (r.Date, r.AmountCents, Text: MatchText.From(r.Description))).OrderBy(r => r.Date).ThenBy(r => r.AmountCents).ThenBy(r => r.Text, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"{r.Date.DayNumber}:{r.AmountCents}:{r.Text}\n");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Adds the bank's words the rows have, by their key.</summary>
    private static Dictionary<string, (string Name, int Count)> CountWords(IEnumerable<ParsedRow> rows, Dictionary<string, (string Name, int Count)> into)
    {
        foreach (var word in rows.Select(r => r.BankCategory).OfType<string>().Where(w => !BankWords.IsTransfer(w)))
        {
            var key = BankWords.Key(word);
            into[key] = into.TryGetValue(key, out var known) ? (known.Name, known.Count + 1) : (word, 1);
        }

        return into;
    }

    /// <summary>The words, the commonest first, with what each means: as someone said, or as it plainly does.</summary>
    private async Task<IReadOnlyList<BankCategory>> WordsAsync(Dictionary<string, (string Name, int Count)> words, CancellationToken ct)
    {
        var found = words.Select(w => (w.Key, w.Value.Name, w.Value.Count)).OrderByDescending(w => w.Count).ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase).Take(MaxWords).ToList();
        if (found.Count == 0) return [];
        var categories = (await db.Categories.AsNoTracking().Where(c => !c.Archived).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).ConvertAll(c => (c.Id, c.Name));
        var inUse = categories.Select(c => c.Id).ToHashSet();
        var keys = found.ConvertAll(w => w.Key);
        var chosen = await db.BankCategories.AsNoTracking().Where(c => keys.Contains(c.Name)).ToDictionaryAsync(c => c.Name, c => c.CategoryId, ct);
        return found.ConvertAll(w =>
        {
            var message = new BankCategory { Name = w.Name, TransactionCount = w.Count };
            // One that was archived since has to be chosen again.
            if (chosen.TryGetValue(w.Key, out var said) && (said is null || inUse.Contains(said.Value))) (message.CategoryId, message.Answer) = (said?.ToString() ?? "", BankCategoryAnswer.Chosen);
            else if (BankWords.Meaning(w.Name, categories) is { } meant) (message.CategoryId, message.Answer) = (meant.ToString(), BankCategoryAnswer.Offered);
            return message;
        });
    }

    /// <summary>The categories that someone has said the rows' words mean. What is only offered sorts nothing.</summary>
    private async Task<IReadOnlyDictionary<string, Guid>> AnswersAsync(IEnumerable<ParsedRow> rows, CancellationToken ct)
    {
        var keys = rows.Select(r => r.BankCategory).OfType<string>().Where(w => !BankWords.IsTransfer(w)).Select(BankWords.Key).Distinct().ToList();
        if (keys.Count == 0) return new Dictionary<string, Guid>();
        return await db.BankCategories.AsNoTracking().Where(c => keys.Contains(c.Name) && c.CategoryId != null && db.Categories.Any(k => k.Id == c.CategoryId && !k.Archived))
            .ToDictionaryAsync(c => c.Name, c => c.CategoryId!.Value, ct);
    }
}
