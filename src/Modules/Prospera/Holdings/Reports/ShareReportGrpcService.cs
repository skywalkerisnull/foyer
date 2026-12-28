using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Holdings.Reports;

/// <summary>
/// A broker's report, from upload to taking it out again. A write locks the report's row, then its account's and then the securities', so confirming twice at
/// once brings it in once, and what was planned is what is saved.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class ShareReportGrpcService(
    ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, ImportSecrets secrets, HouseholdClock clock, PersonClock theirs, TimeProvider time, ISettings settings, ILogger<ShareReportGrpcService> logger)
    : ShareReportService.ShareReportServiceBase
{
    /// <summary>Room for the largest file as base64, and for one a little larger, which then gets a proper answer.</summary>
    public const int MaxRequestBytes = 12 * 1024 * 1024;

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<StartShareReportResponse> StartShareReport(StartShareReportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        Guid? asked = request.AccountId.Length == 0 ? null : RpcErrors.ParseId("account_id", request.AccountId);
        var me = await current.RequireAsync(ct);
        if (asked is { } wanted) RequireHoldings(await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == wanted, ct) ?? throw RpcErrors.NotFound("Account"));

        var content = request.Content.ToByteArray();
        ReportFile file;
        try
        {
            file = ReportFile.Read(content);
        }
        catch (ImportFileException ex)
        {
            throw RpcErrors.Invalid("content", ex.Message);
        }

        if (file.Holdings.Count + file.Trades.Count + file.Unreadable.Count == 0) throw RpcErrors.Invalid("content", "The report has no shares on the ASX. Nothing in it can be brought in.");
        var prints = new List<string>();
        foreach (var number in file.AccountNumbers) prints.Add(await secrets.BrokerPrintAsync(number, ct));
        var keyId = prints.Count == 0 ? 0 : await secrets.KeyIdAsync(ct);
        var open = await db.Accounts.Where(a => a.Source == BalanceSource.Holdings && a.ClosedOn == null).Select(a => a.Id).ToListAsync(ct);
        var report = new ShareReportEntity
        {
            Id = Guid.CreateVersion7(), AccountId = asked ?? BrokerAccounts.Choose(prints, await KnownNumbersAsync(keyId, ct), open), FileName = ImportReader.FileName(request.FileName), State = ImportState.Draft, CreatedBy = me.Id, CreatedAt = time.GetUtcNow(), Content = secrets.Protect(content),
        };
        db.ShareReports.Add(report);
        db.ShareReportNumbers.AddRange(prints.Select(p => new ShareReportNumberEntity { ShareReportId = report.Id, NumberPrint = p, KeyId = keyId }));
        await db.SaveChangesAsync(ct);
        LogRead(file.Holdings.Count, file.Trades.Count, file.Elsewhere + file.IncomeRows, file.Unreadable.Count);
        return new() { Report = ToMessage(report) };
    }

    public override async Task<GetShareReportResponse> GetShareReport(GetShareReportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var report = await db.ShareReports.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw RpcErrors.NotFound("Report");
        if (report.State is ImportState.Draft or ImportState.Discarded) return new() { Report = ToMessage(RequireDraft(report)), Plan = (await PlanAsync(report, ct)).Message };

        var response = new GetShareReportResponse { Report = ToMessage(report) };
        var entries = await db.HoldingEntries.Where(e => e.ShareReportId == id).GroupBy(e => e.SecurityId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var prices = await db.SecurityPrices.Where(p => p.ShareReportId == id).GroupBy(p => p.SecurityId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var ids = entries.Keys.Union(prices.Keys).ToArray();
        var securities = await db.Securities.AsNoTracking().Where(s => ids.Contains(s.Id)).OrderBy(s => s.Code).ThenBy(s => s.Id).ToListAsync(ct);
        response.Holdings.AddRange(securities.Select(s => new ShareReportHolding
        {
            SecurityId = s.Id.ToString(), Code = s.Code, Name = s.Name, EntryCount = entries.GetValueOrDefault(s.Id), PriceCount = prices.GetValueOrDefault(s.Id),
        }));
        if (report.State != ImportState.Confirmed) return response;

        var (removals, shared) = await RemovalsAsync(id, ids, ct);
        response.Removal = new()
        {
            EntryCount = removals.Values.Sum(r => r.Entries.Count), PriceCount = removals.Values.Sum(r => r.Prices.Count), HandedCount = shared.Entries.Count, ChangedCount = Math.Max(0, report.EntryCount - entries.Values.Sum()),
            Blocks = { securities.Where(s => removals[s.Id].Problem is not null).Select(s => new ShareReportBlock { Code = s.Code, Problem = ToMessage(removals[s.Id].Problem) }) },
        };
        return response;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetShareReportAccountResponse> SetShareReportAccount(SetShareReportAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var (id, accountId) = (read.Id("id", request.Id), read.Id("account_id", request.AccountId));
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var report = await LockDraftAsync(id!.Value, request.Version, ct);
        RequireHoldings(await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct) ?? throw RpcErrors.NotFound("Account"));
        report.AccountId = accountId;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Report = ToMessage(report) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetMovementWordsResponse> SetMovementWords(SetMovementWordsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var report = await LockDraftAsync(id, request.Version, ct);
        var asked = (await ReadAsync(report, ct)).Trades.Select(t => t.Movement).Where(w => !Movement.IsPlain(w)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var read = new Fields();
        if (request.Answers.Count == 0) read.Wrong("answers", "Say what at least one word means.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (i, answer) in request.Answers.Index())
        {
            if (!asked.Contains(answer.Word) || !seen.Add(answer.Word)) read.Wrong($"answers[{i}].word", "The report doesn't ask about this word, or it is here twice.");
            if (answer.LeaveOut ? answer.Kind != HoldingEntryKind.Unspecified : !Movement.Choices.Contains(answer.Kind)) read.Wrong($"answers[{i}].kind", "Choose what it means.");
        }

        read.ThrowIfInvalid();
        // In one order, so two people who answer at once don't wait for each other.
        foreach (var (word, meaning) in request.Answers.Select(a => (a.Word.ToUpperInvariant(), a.Kind.ToString())).OrderBy(a => a.Item1, StringComparer.Ordinal))
        {
            await db.Database.ExecuteSqlAsync($"INSERT INTO movement_words (word, meaning) VALUES ({word}, {meaning}) ON CONFLICT (word) DO UPDATE SET meaning = EXCLUDED.meaning", ct);
        }

        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ConfirmShareReportResponse> ConfirmShareReport(ConfirmShareReportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var report = await LockAsync(id, ct);
        // The second of a double click: the first one did it.
        if (report.State == ImportState.Confirmed) return new() { Report = ToMessage(report) };
        if (RequireDraft(report).Version != request.Version) throw RpcErrors.Stale();
        if (report.AccountId is not { } accountId) throw RpcErrors.Precondition("Choose which account the report is for first.");
        var account = RequireHoldings(await db.LockAccountAsync(accountId, ct));

        // Planned again once nobody else can change the account or these securities.
        var file = await ReadAsync(report, ct);
        var locked = await MatchedAsync(file, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM securities WHERE id = ANY({locked}) ORDER BY id FOR UPDATE", ct);
        var (shares, message) = await PlanAsync(report, ct);
        if (request.PlanToken != message.PlanToken || shares.Any(s => s.Id is { } known && !locked.Contains(known))) throw RpcErrors.Stale();
        if (ReportAnswer.Refusal(shares, request, message.IsOtherBrokerAccount) is var (field, why)) throw RpcErrors.Invalid(field, why);
        var chosen = shares.Where(s => request.Codes.Contains(s.Plan.Code)).ToList();
        var priced = shares.Where(s => request.PriceCodes.Contains(s.Plan.Code)).ToList();

        foreach (var share in priced)
        {
            var far = share.FarPrice!;
            // Only a security that is here has a price to be far from.
            db.SecurityPrices.Add(new() { SecurityId = share.Id!.Value, Date = far.Date, PriceMicros = far.Micros, Source = far.Source, ShareReportId = id });
        }

        foreach (var share in chosen)
        {
            var securityId = share.Id ?? await AddAsync(share.Plan, id, ct);
            foreach (var entry in share.Plan.Entries) (entry.Id, entry.AccountId, entry.SecurityId, entry.ShareReportId) = (Guid.CreateVersion7(), account.Id, securityId, id);
            db.HoldingEntries.AddRange(share.Plan.Entries);
            db.SecurityPrices.AddRange(share.Prices.Select(p => new SecurityPriceEntity { SecurityId = securityId, Date = p.Date, PriceMicros = p.Micros, Source = p.Source, ShareReportId = id }));
        }

        // What it has that an earlier report brought is its own once that one is taken out. Of a security that a person left out it wants nothing.
        foreach (var share in shares.Where(s => s.Id is not null && (!s.CanComeIn || chosen.Contains(s))))
        {
            db.ShareReportRecognised.AddRange(share.RestsOn.Select(e => Recognised(share.Id!.Value, entry: e)));
            db.ShareReportRecognised.AddRange(share.SamePrices.Select(p => Recognised(share.Id!.Value, price: p)));
            if (chosen.Contains(share) || share.RestsOn.Count + share.SamePrices.Count > 0) db.ShareReportRecognised.Add(Recognised(share.Id!.Value));
        }

        report.AsAt = file.LastDay;
        (report.State, report.Content) = (ImportState.Confirmed, null);
        (report.EntryCount, report.PriceCount, report.SecurityCount) = (chosen.Sum(s => s.Plan.Entries.Count), chosen.Sum(s => s.Prices.Count) + priced.Count, chosen.Count(s => s.Id is null));
        changes.Record(RecordTypes.ShareReport, id, "confirmed", FieldChange.Between([], [.. Describe(report, account, report.EntryCount, report.PriceCount), Count("agreed_count", chosen.Count(s => s.NeedsYes)), Count("agreed_price_count", priced.Count),
            new("agreed_account", message.IsOtherBrokerAccount ? account.Name : null)]));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Report = ToMessage(report) };

        ShareReportRecognisedEntity Recognised(Guid security, Guid? entry = null, DateOnly? price = null) =>
            new() { Id = Guid.CreateVersion7(), ShareReportId = id, SecurityId = security, EntryId = entry, PriceDate = price };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DiscardShareReportResponse> DiscardShareReport(DiscardShareReportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var report = await LockAsync(id, ct);
        if (report.State == ImportState.Discarded) return new();
        if (report.State != ImportState.Draft) throw RpcErrors.Precondition("This report was already brought in.");
        (report.State, report.Content) = (ImportState.Discarded, null);
        await db.ShareReportNumbers.Where(n => n.ShareReportId == id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UndoShareReportResponse> UndoShareReport(UndoShareReportRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var me = await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Those that may be handed something are locked with it, in one order, before the account.
        var locked = await db.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM share_reports
            WHERE id = {id} OR (state = 'Confirmed' AND id IN (
                SELECT r.share_report_id FROM share_report_recognised r
                LEFT JOIN holding_entries e ON e.id = r.entry_id
                LEFT JOIN security_prices p ON p.security_id = r.security_id AND p.date = r.price_date
                LEFT JOIN securities s ON s.id = r.security_id
                WHERE e.share_report_id = {id} OR p.share_report_id = {id} OR s.share_report_id = {id}))
            ORDER BY id FOR NO KEY UPDATE
            """).ToListAsync(ct);
        var report = await LockAsync(id, ct);
        if (report.State == ImportState.Undone) return new() { Report = ToMessage(report) };
        if (report.State != ImportState.Confirmed) throw RpcErrors.Precondition("Only a report that was brought in can be taken out.");
        var account = (await db.LockAccountAsync(report.AccountId!.Value, ct)).RequireOpen();
        var ids = await db.HoldingEntries.Where(e => e.ShareReportId == id).Select(e => e.SecurityId)
            .Union(db.SecurityPrices.Where(p => p.ShareReportId == id).Select(p => p.SecurityId)).Union(db.Securities.Where(s => s.ShareReportId == id).Select(s => s.Id)).ToArrayAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM securities WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", ct);

        var (removals, shared) = await RemovalsAsync(id, ids, ct);
        // One confirmed between the two locks isn't held. None can be from here on.
        if (shared.Heirs.Any(h => !locked.Contains(h))) throw RpcErrors.Stale();
        // Which ones they are is on the page: a refusal is logged, so it names none.
        if (removals.Values.Select(r => r.Problem).FirstOrDefault(p => p is not null) is { } problem)
        {
            throw RpcErrors.Precondition(problem switch
            {
                BookProblem.TooFewUnits => "Then a later sale or transfer would take more units than there are. Delete that one first.",
                BookProblem.NothingToCorrect => "Then a later correction would have nothing to correct. Delete the correction first.",
                BookProblem.NoPrice => "Then there would be no price for a day that units are held. Enter one for that day first.",
                _ => "What is left would come to more than can be kept. Check its units and prices first.",
            });
        }

        var (entries, prices) = (removals.Values.Sum(r => r.Entries.Count), removals.Values.Sum(r => r.Prices.Count));
        var heirs = await db.ShareReports.Where(r => shared.Heirs.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        var going = removals.Values.SelectMany(r => r.Entries).Select(e => e.Id).ToList();
        await db.HoldingEntries.Where(e => going.Contains(e.Id)).ExecuteDeleteAsync(ct);
        foreach (var (heir, kept) in shared.Entries.GroupBy(e => e.Value, e => e.Key).Select(g => (g.Key, g.ToList())))
        {
            heirs[heir].EntryCount += await db.HoldingEntries.Where(e => kept.Contains(e.Id)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ShareReportId, heir), ct);
        }

        foreach (var (securityId, removal) in removals)
        {
            var days = removal.Prices.Select(p => p.Date).ToList();
            var its = db.SecurityPrices.Where(p => p.SecurityId == securityId && p.ShareReportId == id);
            await its.Where(p => days.Contains(p.Date)).ExecuteDeleteAsync(ct);
            foreach (var ((_, day), heir) in shared.Prices.Where(p => p.Key.Security == securityId))
            {
                heirs[heir].PriceCount += await its.Where(p => p.Date == day).ExecuteUpdateAsync(s => s.SetProperty(p => p.ShareReportId, heir), ct);
            }

            // Those that something else rests on are the household's from now on.
            await its.ExecuteUpdateAsync(s => s.SetProperty(p => p.ShareReportId, (Guid?)null), ct);
        }

        var added = db.Securities.Where(s => s.ShareReportId == id);
        await added.Where(s => !db.HoldingEntries.Any(e => e.SecurityId == s.Id) && !db.SecurityPrices.Any(p => p.SecurityId == s.Id)
            && !db.SecuritySplits.Any(p => p.SecurityId == s.Id) && !db.SecurityPastCodes.Any(c => c.SecurityId == s.Id)).ExecuteDeleteAsync(ct);
        foreach (var (securityId, heir) in shared.Securities)
        {
            heirs[heir].SecurityCount += await added.Where(s => s.Id == securityId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ShareReportId, heir), ct);
        }

        await added.ExecuteUpdateAsync(s => s.SetProperty(x => x.ShareReportId, (Guid?)null), ct);
        await db.ShareReportRecognised.Where(r => r.ShareReportId == id).ExecuteDeleteAsync(ct);
        await db.ShareReportNumbers.Where(n => n.ShareReportId == id).ExecuteDeleteAsync(ct);

        report.State = ImportState.Undone;
        var now = time.GetUtcNow();
        (report.RemovedAt, report.RemovedBy, report.KeptCount) = (now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)), me.Id, Math.Max(0, report.EntryCount - entries));
        changes.Record(RecordTypes.ShareReport, id, "undone", FieldChange.Between(Describe(report, account, entries, prices), []));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Report = ToMessage(report) };
    }

    public override async Task<ListShareReportsResponse> ListShareReports(ListShareReportsRequest request, ServerCallContext context)
    {
        var expiry = ImportDraftCleaner.Expiry(time, settings);
        // Chosen column by column: a draft's content can be megabytes.
        var reports = await db.ShareReports.AsNoTracking().Where(r => r.State != ImportState.Discarded && (r.State != ImportState.Draft || r.CreatedAt > expiry))
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
            .Select(r => new ShareReportEntity
            {
                Id = r.Id, AccountId = r.AccountId, FileName = r.FileName, State = r.State, CreatedBy = r.CreatedBy, CreatedAt = r.CreatedAt, EntryCount = r.EntryCount, PriceCount = r.PriceCount,
                SecurityCount = r.SecurityCount, RemovedAt = r.RemovedAt, RemovedBy = r.RemovedBy, KeptCount = r.KeptCount, Version = r.Version,
            }).ToListAsync(context.CancellationToken);
        return new() { Reports = { reports.Select(ToMessage) } };
    }

    /// <summary>Locks and loads a report until the transaction ends. NOT_FOUND when it doesn't exist.</summary>
    private async Task<ShareReportEntity> LockAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM share_reports WHERE id = {id} FOR NO KEY UPDATE", ct);
        return await db.ShareReports.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw RpcErrors.NotFound("Report");
    }

    private async Task<ShareReportEntity> LockDraftAsync(Guid id, uint version, CancellationToken ct)
    {
        var report = RequireDraft(await LockAsync(id, ct));
        return report.Version == version ? report : throw RpcErrors.Stale();
    }

    /// <summary>FAILED_PRECONDITION unless this is a draft whose file may still be used, whether or not the cleaner has been by.</summary>
    private ShareReportEntity RequireDraft(ShareReportEntity report) => report.State switch
    {
        ImportState.Draft when report.CreatedAt > ImportDraftCleaner.Expiry(time, settings) => report,
        ImportState.Draft or ImportState.Discarded => throw RpcErrors.Precondition("This file is no longer held. Upload it again."),
        _ => throw RpcErrors.Precondition("This report was already brought in."),
    };

    private static AccountEntity RequireHoldings(AccountEntity account) => account.RequireOpen().Source == BalanceSource.Holdings
        ? account : throw RpcErrors.Precondition("This account's balance doesn't come from what it holds. Turn on tracking what it holds first.");

    private async Task<ReportFile> ReadAsync(ShareReportEntity report, CancellationToken ct)
    {
        var content = secrets.Open(report.Content!) ?? throw RpcErrors.Precondition("This file is no longer held. Upload it again.");
        try
        {
            return ReportFile.Read(content).UpTo(await theirs.LatestAsync(ct));
        }
        catch (ImportFileException)
        {
            // It could be read when it came, by an earlier version.
            throw RpcErrors.Precondition("This file can't be read any more. Upload it again.");
        }
    }

    /// <summary>The broker's accounts that were brought into each account, by the prints that one key made.</summary>
    private async Task<ILookup<Guid, string>> KnownNumbersAsync(int keyId, CancellationToken ct) => (await (
        from n in db.ShareReportNumbers
        join r in db.ShareReports on n.ShareReportId equals r.Id
        where r.State == ImportState.Confirmed && n.KeyId == keyId
        select new { Account = r.AccountId!.Value, n.NumberPrint }).ToListAsync(ct)).ToLookup(n => n.Account, n => n.NumberPrint);

    private async Task<List<KnownSecurity>> CodesAsync(CancellationToken ct)
    {
        var past = (await db.SecurityPastCodes.AsNoTracking().ToListAsync(ct)).ToLookup(c => c.SecurityId, c => c.Code);
        return [.. (await db.Securities.AsNoTracking().Where(s => s.Exchange == SecurityExchange.Asx).OrderBy(s => s.Id).ToListAsync(ct)).Select(s => new KnownSecurity(s.Id, s.Code, [.. past[s.Id]], [], [], []))];
    }

    private static Guid[] Matched(ReportFile file, IReadOnlyCollection<KnownSecurity> here) =>
        [.. file.Holdings.Select(h => h.Code).Concat(file.Trades.Select(t => t.Code)).Distinct().Select(c => ReportPlan.Find(c, here, s => s.Code, s => s.PastCodes)?.Id).OfType<Guid>().Distinct()];

    private async Task<Guid[]> MatchedAsync(ReportFile file, CancellationToken ct) => Matched(file, await CodesAsync(ct));

    /// <summary>What confirming would do as things stand now.</summary>
    private async Task<(IReadOnlyList<PlannedSecurity> Shares, ShareReportPlan Message)> PlanAsync(ShareReportEntity report, CancellationToken ct)
    {
        var file = await ReadAsync(report, ct);
        var answers = await db.MovementWords.AsNoTracking().ToDictionaryAsync(w => w.Word, w => w.Meaning, StringComparer.OrdinalIgnoreCase, ct);
        IReadOnlyList<PlannedSecurity> shares = [];
        IReadOnlyList<HeldNotInReport> missing = [];
        var isOther = false;
        if (report.AccountId is { } accountId)
        {
            var here = await CodesAsync(ct);
            var held = await db.HoldingEntries.Where(e => e.AccountId == accountId || e.OtherAccountId == accountId).Select(e => e.SecurityId).Distinct().ToListAsync(ct);
            var ids = Matched(file, here).Union(held).ToArray();
            var entries = (await db.HoldingEntries.AsNoTracking().Where(e => ids.Contains(e.SecurityId)).OrderBy(e => e.Date).ThenBy(e => e.Id).ToListAsync(ct)).ToLookup(e => e.SecurityId);
            var splits = (await db.SecuritySplits.AsNoTracking().Where(s => ids.Contains(s.SecurityId)).ToListAsync(ct)).ToLookup(s => s.SecurityId);
            var prices = (await db.SecurityPrices.AsNoTracking().Where(p => ids.Contains(p.SecurityId)).ToListAsync(ct)).ToLookup(p => p.SecurityId);
            here = [.. here.Select(s => s with { Entries = [.. entries[s.Id]], Splits = [.. splits[s.Id]], Prices = [.. prices[s.Id]] })];
            var newest = await db.ShareReports.Where(r => r.AccountId == accountId && r.State == ImportState.Confirmed).MaxAsync(r => r.AsAt, ct);
            var day = DateOnly.FromDateTime(clock.Local(report.CreatedAt));
            shares = ReportPlan.Of(file, accountId, here, answers, day, newest);
            var absent = ReportPlan.Missing(file, accountId, here, day);
            var ofAbsent = absent.Select(m => m.Security.Id).ToArray();
            var names = await db.Securities.Where(s => ofAbsent.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
            missing = [.. absent.Select(m => new HeldNotInReport { SecurityId = m.Security.Id.ToString(), Code = m.Security.Code, Name = names[m.Security.Id], UnitsE8 = m.UnitsE8 })];
            var numbers = await db.ShareReportNumbers.AsNoTracking().Where(n => n.ShareReportId == report.Id).ToListAsync(ct);
            isOther = numbers.Count > 0 && BrokerAccounts.IsOther([.. numbers.Select(n => n.NumberPrint)], await KnownNumbersAsync(numbers[0].KeyId, ct), accountId);
        }

        var message = new ShareReportPlan
        {
            ElsewhereCount = file.Elsewhere, IncomeCount = file.IncomeRows, Unreadable = { file.Unreadable }, BrokerAccountCount = file.Accounts,
            Words =
            {
                file.Trades.Where(t => !Movement.IsPlain(t.Movement)).GroupBy(t => t.Movement, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => new MovementWord
                {
                    Word = g.Key, IsAnswered = answers.ContainsKey(g.Key), Kind = answers.GetValueOrDefault(g.Key), RowCount = g.Count(),
                }),
            },
            Shares = { shares.Select(ToMessage) }, IsOtherBrokerAccount = isOther, HeldNotInReport = { missing },
        };
        message.PlanToken = Convert.ToHexStringLower(SHA256.HashData([.. report.Id.ToByteArray(), .. BitConverter.GetBytes(report.Version), .. message.ToByteArray()]));
        return (shares, message);
    }

    /// <summary>What of a report's another one has too, each with the report that gets it: the earliest that is still in.</summary>
    private sealed record Shared(Dictionary<Guid, Guid> Entries, Dictionary<(Guid Security, DateOnly Day), Guid> Prices, Dictionary<Guid, Guid> Securities)
    {
        public IReadOnlyCollection<Guid> Heirs { get; } = [.. Entries.Values.Concat(Prices.Values).Concat(Securities.Values).Distinct()];
    }

    private async Task<(Dictionary<Guid, ReportRemoval> Removals, Shared Shared)> RemovalsAsync(Guid reportId, Guid[] ids, CancellationToken ct)
    {
        var entries = await db.HoldingEntries.AsNoTracking().Where(e => ids.Contains(e.SecurityId)).OrderBy(e => e.Date).ThenBy(e => e.Id).ToListAsync(ct);
        var splits = (await db.SecuritySplits.AsNoTracking().Where(s => ids.Contains(s.SecurityId)).ToListAsync(ct)).ToLookup(s => s.SecurityId);
        var prices = await db.SecurityPrices.AsNoTracking().Where(p => ids.Contains(p.SecurityId)).ToListAsync(ct);
        var added = await db.Securities.Where(s => s.ShareReportId == reportId).Select(s => s.Id).ToListAsync(ct);
        var others = await (
            from r in db.ShareReportRecognised.AsNoTracking()
            join other in db.ShareReports on r.ShareReportId equals other.Id
            where ids.Contains(r.SecurityId) && other.Id != reportId && other.State == ImportState.Confirmed
            orderby other.CreatedAt, other.Id
            select new { r.ShareReportId, r.SecurityId, r.EntryId, r.PriceDate }).ToListAsync(ct);
        var (its, itsPrices) = (entries.Where(e => e.ShareReportId == reportId).Select(e => e.Id).ToHashSet(), prices.Where(p => p.ShareReportId == reportId).Select(p => (p.SecurityId, p.Date)).ToHashSet());
        var shared = new Shared(
            others.Where(o => o.EntryId is { } entry && its.Contains(entry)).DistinctBy(o => o.EntryId).ToDictionary(o => o.EntryId!.Value, o => o.ShareReportId),
            others.Where(o => o.PriceDate is { } day && itsPrices.Contains((o.SecurityId, day))).DistinctBy(o => (o.SecurityId, o.PriceDate)).ToDictionary(o => (o.SecurityId, o.PriceDate!.Value), o => o.ShareReportId),
            others.Where(o => o.EntryId is null && o.PriceDate is null && added.Contains(o.SecurityId)).DistinctBy(o => o.SecurityId).ToDictionary(o => o.SecurityId, o => o.ShareReportId));
        var (byId, pricesById, kept) = (entries.ToLookup(e => e.SecurityId), prices.ToLookup(p => p.SecurityId), shared.Entries.Keys.ToHashSet());
        return (ids.ToDictionary(id => id, id => ReportRemoval.Of(reportId, [.. byId[id]], [.. splits[id]], [.. pricesById[id]], kept,
            shared.Prices.Keys.Where(p => p.Security == id).Select(p => p.Day).ToHashSet())), shared);
    }

    /// <summary>A security that wasn't here. The caller goes through them by code, so two reports at once don't wait for each other.</summary>
    private async Task<Guid> AddAsync(SecurityPlan plan, Guid reportId, CancellationToken ct)
    {
        var name = plan.Name.Length == 0 ? plan.Code : plan.Name.Length <= SecurityEntity.NameMax ? plan.Name : plan.Name[..SecurityEntity.NameMax].TrimEnd();
        var security = new SecurityEntity
        {
            Id = Guid.CreateVersion7(), Exchange = SecurityExchange.Asx, Code = plan.Code, Name = name, ShareReportId = reportId,
            Kind = name.Split(' ').Contains("ETF", StringComparer.OrdinalIgnoreCase) ? SecurityKind.Etf : SecurityKind.Share,
        };
        db.Securities.Add(security);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (RpcErrors.IsDuplicate(ex))
        {
            // Somebody added it since it was planned.
            throw RpcErrors.Stale();
        }

        return security.Id;
    }

    private static RecordedField[] Describe(ShareReportEntity report, AccountEntity account, int entries, int prices) =>
    [
        new("file_name", report.FileName), new("account", account.Name), Count("entry_count", entries), Count("price_count", prices), Count("security_count", report.SecurityCount),
    ];

    private static RecordedField Count(string field, int count) => new(field, count == 0 ? null : count.ToString(CultureInfo.InvariantCulture));

    private static ShareReport ToMessage(ShareReportEntity report) => new()
    {
        Id = report.Id.ToString(), AccountId = report.AccountId?.ToString() ?? "", FileName = report.FileName, State = report.State, CreatedBy = report.CreatedBy.ToString(), CreatedAt = report.CreatedAt.ToTimestamp(),
        EntryCount = report.EntryCount, PriceCount = report.PriceCount, SecurityCount = report.SecurityCount, RemovedAt = report.RemovedAt?.ToTimestamp(), RemovedBy = report.RemovedBy?.ToString() ?? "",
        KeptCount = report.KeptCount, Version = report.Version,
    };

    private static PlannedShare ToMessage(PlannedSecurity share)
    {
        var plan = share.Plan;
        var message = new PlannedShare
        {
            Code = plan.Code, Name = plan.Name, SecurityId = share.Id?.ToString() ?? "", AlreadyHereCount = plan.Here.Count, LeftOutCount = plan.LeftOut, UnknownWords = { plan.Unknown }, RowsWithoutAmount = { plan.NoAmount },
            UnitsE8 = plan.UnitsE8, OutByE8 = plan.OutByE8, Prices = { share.Prices.Select(ToMessage) }, FarPrice = share.FarPrice is { } far ? ToMessage(far) : null, Problem = ToMessage(plan.Problem),
            CanComeIn = share.CanComeIn, NeedsYes = share.NeedsYes,
            OwnedLater = plan.OwnedLater?.ToProto(), ChangesNewer = plan.ChangesNewer,
            PossibleRepeats = { plan.Repeats.Select(r => new PossibleShareRepeat { Kind = r.New.Kind, Date = r.New.Date.ToProto(), UnitsE8 = r.New.UnitsE8, AmountCents = r.New.AmountCents, HereAmountCents = r.Here.AmountCents }) },
            Differing =
            {
                plan.Differing.Select(d => new DifferingShareEntry
                {
                    Kind = d.New.Kind, Date = d.New.Date.ToProto(), UnitsE8 = d.New.UnitsE8, AmountCents = d.New.AmountCents, HereUnitsE8 = d.Here.UnitsE8, HereAmountCents = d.Here.AmountCents,
                }),
            },
            ReversedRows = { plan.Reversed }, IsSignUnclear = plan.IsSignUnclear, BeforeDoubts = { plan.Doubts }, MayHaveBeen = { share.MayHaveBeen }, CanTakeFarPrice = share.CanTakeFarPrice,
            NotInReport = { plan.NotInReport.Select(e => new ShareEntryNotInReport { Kind = e.Kind, Date = e.Date.ToProto(), UnitsE8 = e.UnitsE8 }) },
            Entries =
            {
                plan.Entries.Select(e => new PlannedShareEntry
                {
                    Kind = e.Kind, Date = e.Date.ToProto(), UnitsE8 = e.UnitsE8, AmountCents = e.AmountCents, CostBasis = e.CostBasis, IsFromBefore = ReferenceEquals(e, plan.Before),
                }),
            },
        };
        if (plan.ReportUnitsE8 is { } units) message.ReportUnitsE8 = units;
        return message;
    }

    private static SecurityPrice ToMessage(PricePoint price) => new() { Date = price.Date.ToProto(), PriceMicros = price.Micros, Source = price.Source };

    private static ShareReportProblem ToMessage(BookProblem? problem) => problem switch
    {
        null => ShareReportProblem.Unspecified,
        BookProblem.TooFewUnits => ShareReportProblem.TooFewUnits,
        BookProblem.NothingToCorrect => ShareReportProblem.NothingToCorrect,
        BookProblem.NoPrice => ShareReportProblem.NoPrice,
        _ => ShareReportProblem.TooLarge,
    };

    [LoggerMessage(LogLevel.Information, "A shares report was read: {Holdings} holdings and {Trades} trades, {Left} rows not brought in and {Unreadable} that can't be read.")]
    private partial void LogRead(int holdings, int trades, int left, int unreadable);
}
