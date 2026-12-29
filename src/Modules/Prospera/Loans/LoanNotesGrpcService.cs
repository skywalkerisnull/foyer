using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting.Checks;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Loans;

/// <summary>
/// Offers a loan the rates and offsets its bank's notes give. Nothing of it is stored but in the change record, which is read back for
/// two things only: what undoing puts back, and what somebody has already answered. Whoever trims that record one day has to mind both;
/// without its entries undoing isn't offered, and a dismissed offer comes back.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class LoanNotesGrpcService(ProsperaDbContext db, CurrentPerson current, HouseholdClock clock, ChangeRecorder changes, ForecastGrpcService forecast)
    : LoanNotesService.LoanNotesServiceBase
{
    internal const string Used = "noted_terms_used", Undone = "noted_terms_undone", Dismissed = "noted_terms_dismissed";

    /// <summary>What undoing puts back.</summary>
    /// <param name="Kinds">What the accounts were that became offset accounts.</param>
    /// <param name="Taken">The times that closed loans had.</param>
    private sealed record Before(IReadOnlyList<EnteredRate> Rates, IReadOnlyList<OffsetNights> Offsets, IReadOnlyDictionary<Guid, AccountKind> Kinds, IReadOnlyList<HeldOffset> Taken);

    /// <summary>One loan's notes beside its terms.</summary>
    /// <param name="Undo">Null when there is nothing to undo.</param>
    private sealed record Look(AccountEntity Account, AccountTermsEntity? Terms, IReadOnlyList<NotedStep> Noted, RateComparison Rates, OffsetComparison Offsets, NotedTermsState State, Before? Undo)
    {
        /// <summary>Those that can be chosen. A line's number is its place here and then among <see cref="OffsetLines"/>, from 1.</summary>
        public IReadOnlyList<ComparedRate> RateLines { get; } = [.. Rates.Lines.Where(l => IsChoice(l.Effect))];

        public IReadOnlyList<ComparedOffset> OffsetLines { get; } = [.. Offsets.Lines.Where(l => IsChoice(l.Effect))];

        public int Count => RateLines.Count + OffsetLines.Count;

        /// <summary>
        /// What is missing, the first night of an offset that was entered without one too. A line that differs is never among them: what somebody
        /// stated stays unless they choose otherwise. Nor is one of two that
        /// nothing decides between.
        /// </summary>
        public IReadOnlyList<int> AtFirst => [.. RateLines.Select(l => l is { Effect: NotedEffect.Added, IsUndecided: false }).Concat(OffsetLines.Select(l => l.Effect == NotedEffect.Added || l.IsFirstDate)).Index().Where(l => l.Item).Select(l => l.Index + 1)];

        /// <summary>Changes when a line would do something else, or has another number.</summary>
        public string Offer => Count == 0 ? "" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(';', [
            .. Rates.Lines.Where(l => l.Effect != NotedEffect.Same).Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.From:yyyyMMdd}:{l.NotedBp}:{(int)l.Effect}")),
            .. OffsetLines.Select(l => $"{RecordedOffsets.Write([l.Taken])}:{(int)l.Effect}:{string.Join(',', l.GivenUpBy)}")]))))[..32];

        /// <summary>The loan's rates and offsets with these lines accepted.</summary>
        public (IReadOnlyList<EnteredRate> Rates, IReadOnlyList<OffsetNights> Offsets) Taking(IReadOnlyCollection<int> lines) =>
            (Rates.Taking(RateLines.Where((_, i) => lines.Contains(i + 1))), Offsets.Taking(OffsetLines.Where((_, i) => lines.Contains(RateLines.Count + i + 1))));

        private static bool IsChoice(NotedEffect effect) => effect is NotedEffect.Added or NotedEffect.Differs;
    }

    public override async Task<GetNotedTermsResponse> GetNotedTerms(GetNotedTermsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var look = await LookAsync(id, ct);
        if (request.Offer.Length > 0 && request.Offer != look.Offer) throw RpcErrors.Stale();
        return new() { Terms = await CheckedAsync(look, request.Offer.Length > 0 ? Chosen(look, request.Lines) : look.AtFirst, ct) };
    }

    public override async Task<ListNotedTermsResponse> ListNotedTerms(ListNotedTermsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var loans = await db.Accounts.AsNoTracking().Where(a => a.ClosedOn == null && (a.Kind == AccountKind.Mortgage || a.Kind == AccountKind.CarLoan || a.Kind == AccountKind.OtherLoan))
            .OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);
        return new() { Loans = { (await LookAsync(loans, ct)).Where(l => l.State == NotedTermsState.Offered).Select(l => ToMessage(l, l.AtFirst)) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UseNotedTermsResponse> UseNotedTerms(UseNotedTermsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var look = await LockedAsync(id, ct);
            if (look.Terms is null) throw RpcErrors.Precondition("Add the loan's rate and term first.");
            if (look.Terms.Version != request.Version || look.Count == 0 || look.Offer != request.Offer) throw RpcErrors.Stale();
            var lines = Chosen(look, request.Lines);
            if (lines.Count == 0) throw RpcErrors.Invalid("lines", "Tick what to use.");
            var (rates, offsets) = look.Taking(lines);
            // Locked and read with the loan.
            var becoming = ToEntities(id, offsets).BecomingOffset(db.Accounts.Local, clock.Today()).ToDictionary(a => a.Id, a => a.Kind);
            // Saving takes them from the closed loans.
            var taken = (await forecast.ClosedHolders([.. offsets.Select(o => o.Account)], id).AsNoTracking().ToListAsync(ct)).ConvertAll(HeldOf).FindAll(h => offsets.Any(o => o.Account == h.Time.Account && o.Days.Overlaps(h.Time.Days)));
            await SaveAsync(look, rates, offsets, Used, becoming, taken, ct);
            await transaction.CommitAsync(ct);
        }

        return new() { Terms = await AfterAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UndoNotedTermsResponse> UndoNotedTerms(UndoNotedTermsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var look = await LockedAsync(id, ct);
            if ((look.Terms?.Version ?? 0) != request.Version) throw RpcErrors.Stale();
            if (look.Undo is not { } before) throw RpcErrors.Precondition("The loan's rates or offset accounts have changed since, so there is nothing to undo.");
            await SaveAsync(look, before.Rates, before.Offsets, Undone, new Dictionary<Guid, AccountKind>(), [], ct);
            await GiveBackAsync(look.Account, before.Taken, ct);
            await PutBackKindsAsync(before.Kinds, ct);
            await transaction.CommitAsync(ct);
        }

        return new() { Terms = await AfterAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DismissNotedTermsResponse> DismissNotedTerms(DismissNotedTermsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Of two at once, the second finds it done.
            (await db.LockAccountAsync(id, ct)).RequireOpen();
            var look = await LookAsync(id, ct);
            if (look.Count == 0 || look.Offer != request.Offer) throw RpcErrors.Stale();
            if (look.State == NotedTermsState.Offered)
            {
                changes.Record(RecordTypes.Account, id, Dismissed, Answered(look));
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        return new() { Terms = await AfterAsync(id, ct) };
    }

    private static List<int> Chosen(Look look, IEnumerable<int> lines)
    {
        var chosen = lines.Distinct().Order().ToList();
        if (chosen.Exists(l => l < 1 || l > look.Count)) throw RpcErrors.Invalid("lines", "One of these isn't in the offer.");
        if (look.RateLines.Where((_, i) => chosen.Contains(i + 1)).GroupBy(l => l.From).Any(g => g.Count() > 1)) throw RpcErrors.Invalid("lines", "Tick only one rate for each day.");
        return chosen;
    }

    /// <summary>Locks the loan with every account that accepting or undoing touches, all at once and in the one order, and looks again.</summary>
    private async Task<Look> LockedAsync(Guid id, CancellationToken ct)
    {
        var seen = await LookAsync(id, ct);
        IEnumerable<OffsetNights> offsets = [.. seen.Offsets.Typed, .. seen.OffsetLines.Select(l => l.Taken), .. seen.Undo?.Offsets ?? []];
        var locked = offsets.Select(o => o.Account).Append(id).ToHashSet();
        if (seen.Terms?.PaidFromAccountId is { } pays) locked.Add(pays);
        // With the closed loans that offsets come from or go back to.
        locked.UnionWith(await forecast.ClosedHolders([.. locked], id).Select(o => o.LoanId).ToListAsync(ct));
        locked.UnionWith((seen.Undo?.Taken ?? []).Select(t => t.Loan));
        (await db.LockAccountsAsync(locked, ct)).GetValueOrDefault(id)?.RequireOpen();
        var look = await LookAsync(id, ct);
        // Something new is named since the first look, so it isn't locked.
        if (look.Offsets.Typed.Concat(look.OffsetLines.Select(l => l.Taken)).Any(o => !locked.Contains(o.Account))) throw RpcErrors.Stale();
        return look;
    }

    /// <summary>Saves other rates and offsets as the terms' own form would, with the rest of the terms as they are.</summary>
    private async Task SaveAsync(Look look, IReadOnlyList<EnteredRate> rates, IReadOnlyList<OffsetNights> offsets, string action, IReadOnlyDictionary<Guid, AccountKind> becoming, IReadOnlyList<HeldOffset> taken, CancellationToken ct)
    {
        var terms = ForecastGrpcService.ToMessage(look.Account, look.Terms, clock.Today());
        terms.Loan.Rates.Clear();
        terms.Loan.Rates.Add(ToMessages(rates));
        terms.Loan.OffsetPeriods = new() { Periods = { ToMessages(offsets) } };
        List<FieldChange> more = [new(RecordedOffsets.Field, RecordedOffsets.Write(look.Offsets.Typed), RecordedOffsets.Write(offsets)), .. Answered(look)];
        if (becoming.Count > 0) more.Add(new(RecordedOffsets.KindsField, RecordedOffsets.WriteKinds(becoming), null));
        if (taken.Count > 0) more.Add(new(RecordedOffsets.TakenField, RecordedOffsets.WriteTaken(taken), null));
        await forecast.SaveTermsAsync(look.Account.Id, new() { AccountId = terms.AccountId, Version = terms.Version, Loan = terms.Loan }, ct, (action, more));
    }

    /// <summary>Gives closed loans the times again that accepting took from them, up to where another loan has the account by now. A loan that has gone gets nothing.</summary>
    private async Task GiveBackAsync(AccountEntity loan, IReadOnlyList<HeldOffset> taken, CancellationToken ct)
    {
        if (taken.Count == 0) return;
        var (loans, accounts) = (taken.Select(t => t.Loan).ToHashSet(), taken.Select(t => t.Time.Account).ToHashSet());
        var names = await db.Accounts.Where(a => accounts.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var terms = await db.AccountTerms.Where(t => loans.Contains(t.AccountId) && t.Kind == TermsKind.Loan).ToListAsync(ct);
        var there = await db.AccountOffsets.Where(o => accounts.Contains(o.OffsetId)).ToListAsync(ct);
        foreach (var old in terms)
        {
            var back = new List<string>();
            foreach (var time in taken.Where(t => t.Loan == old.AccountId).Select(t => t.Time))
            {
                // What it kept is the same time with an earlier end.
                var kept = there.Find(o => o.LoanId == old.AccountId && o.OffsetId == time.Account && o.From == time.From);
                var others = there.FindAll(o => o != kept && o.OffsetId == time.Account);
                var next = others.Where(o => o.From > (time.From ?? DateOnly.MinValue)).Min(o => o.From);
                var to = next is { } day && !(time.To < day) ? day.AddDays(-1) : time.To;
                if (others.Exists(o => o.Days.Overlaps(new(time.From, to))) || (kept is not null && (kept.To is null || kept.To >= to))) continue;
                if (kept is not null) kept.To = to;
                else db.AccountOffsets.Add(new() { Id = Guid.CreateVersion7(), LoanId = old.AccountId, OffsetId = time.Account, From = time.From, To = to });
                back.Add(names[time.Account]);
            }

            if (back.Count == 0) continue;
            db.Entry(old).Property(t => t.Kind).IsModified = true;
            changes.Record(RecordTypes.Account, old.AccountId, "offset_returned", [new("offset_accounts", null, string.Join(", ", back.Order(StringComparer.Ordinal))), new("moved_from", loan.Name, null)]);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Makes accounts again what they were, where they are still the offset accounts that accepting made of them and no loan has them now.</summary>
    private async Task PutBackKindsAsync(IReadOnlyDictionary<Guid, AccountKind> kinds, CancellationToken ct)
    {
        var today = clock.Today();
        foreach (var account in db.Accounts.Local.Where(a => kinds.ContainsKey(a.Id) && a.Kind == AccountKind.Offset && a.ClosedOn is null).ToList())
        {
            if (await db.AccountOffsets.AnyAsync(o => o.OffsetId == account.Id && (o.To == null || o.To >= today), ct)) continue;
            changes.Record(RecordTypes.Account, account.Id, "changed", [new("kind", account.Kind.ToString(), kinds[account.Id].ToString())]);
            account.Kind = kinds[account.Id];
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>All that the notes give now, whether it was taken or not: none of it is offered again.</summary>
    private static IReadOnlyList<FieldChange> Answered(Look look) =>
    [
        new(RecordedRates.BankField, null, RecordedRates.Write(look.Noted.SelectMany(RatesOf))),
        new(RecordedOffsets.BankField, null, RecordedOffsets.Write(look.Offsets.Lines.Where(l => l.Noted.Account is not null).Select(l => AsNoted(l.Noted)).Distinct())),
    ];

    private static IEnumerable<EnteredRate> RatesOf(NotedStep step) => step.Rates.Order().Select(r => new EnteredRate(step.From, r));

    private static HeldOffset HeldOf(AccountOffsetEntity offset) => new(offset.LoanId, new(offset.OffsetId, offset.From, offset.To));

    private static OffsetNights AsNoted(NotedOffsetTime noted) => new(noted.Account!.Value, noted.From, noted.To);

    /// <summary>The loan as it is once a change is saved.</summary>
    private async Task<NotedTerms> AfterAsync(Guid id, CancellationToken ct)
    {
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var look = await LookAsync(id, ct);
        return await CheckedAsync(look, [], ct);
    }

    private async Task<Look> LookAsync(Guid id, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (account?.Kind.IsLoan() != true) throw RpcErrors.NotFound("Loan");
        return (await LookAsync([account], ct))[0];
    }

    private async Task<IReadOnlyList<Look>> LookAsync(IReadOnlyList<AccountEntity> loans, CancellationToken ct)
    {
        if (loans.Count == 0) return [];
        var ids = loans.Select(l => l.Id).ToArray();
        var accounts = await db.Accounts.AsNoTracking().Select(a => new { a.Id, a.Kind, a.LastFour, a.ClosedOn }).ToListAsync(ct);
        var kinds = accounts.ToDictionary(a => a.Id, a => a.Kind);
        // An offset's own notes are on its own account. Nothing says in which order the rows of one day came, so nothing may depend on it.
        var rows = (await db.Transactions.AsNoTracking().Where(t => t.AmountCents == 0).OrderBy(t => t.Date).ThenBy(t => t.Id)
            .Select(t => new { t.AccountId, t.Date, t.Description }).ToListAsync(ct)).ToLookup(t => t.AccountId, t => new NoteRow(t.Date, 0, t.Description));
        // An account added since the accounts were read isn't there yet.
        var offsetNotes = rows.Where(r => kinds.ContainsKey(r.Key)).ToDictionary(r => r.Key, r => (IReadOnlyList<OffsetNote>)[.. r.Select(row => BankNotes.Offset(kinds[r.Key], row)).OfType<OffsetNote>()]);
        var nameable = accounts.ConvertAll(a => new OffsetAccount(a.Id, string.IsNullOrEmpty(a.LastFour) ? null : a.LastFour, a.ClosedOn is not null, a.Kind.HoldsCash(), offsetNotes.GetValueOrDefault(a.Id, [])));
        var latest = await db.Transactions.Where(t => ids.Contains(t.AccountId)).GroupBy(t => t.AccountId).Select(g => new { g.Key, Date = g.Max(t => t.Date) }).ToDictionaryAsync(g => g.Key, g => g.Date, ct);
        var terms = await db.AccountTerms.AsNoTracking().Include(t => t.RateSteps).Include(t => t.Offsets).AsSplitQuery().Where(t => ids.Contains(t.AccountId) && t.Kind == TermsKind.Loan).ToDictionaryAsync(t => t.AccountId, ct);
        // A closed loan gives up what it still has, as when an offset is linked by hand. What it had to its last night is told apart too: after that the account was free.
        var closed = accounts.ToDictionary(a => a.Id, a => a.ClosedOn);
        var held = (await db.AccountOffsets.AsNoTracking().ToListAsync(ct)).ConvertAll(HeldOf);
        var closing = held.Where(h => closed.GetValueOrDefault(h.Loan) is { } on && !(h.Time.To < on.AddDays(-1))).Select(h => new ClosingOffset(h.Loan, h.Time, closed[h.Loan]!.Value)).ToList();
        held.RemoveAll(h => closing.Exists(c => c.Loan == h.Loan && c.Time == h.Time));
        var told = (await db.Changes.AsNoTracking().Include(c => c.Fields)
            .Where(c => c.RecordType == RecordTypes.Account && ids.Contains(c.RecordId)
                && c.Fields.Any(f => f.Field == RecordedRates.Field || f.Field == "offset_accounts" || f.Field == RecordedRates.BankField || f.Field == RecordedOffsets.BankField))
            .OrderBy(c => c.Id).ToListAsync(ct)).ToLookup(c => c.RecordId);

        return [.. loans.Select(loan =>
        {
            var noted = RateHistory.Of(rows[loan.Id].Select(r => BankNotes.Rate(loan.Kind, r)).OfType<RateNote>());
            var stored = terms.GetValueOrDefault(loan.Id);
            var rates = RateComparison.Of((stored?.RateSteps ?? []).Select(s => new EnteredRate(s.From, s.RateBp)), noted, latest.GetValueOrDefault(loan.Id));
            var named = OffsetHistory.Of(offsetNotes.GetValueOrDefault(loan.Id, []), nameable.FindAll(a => a.Id != loan.Id));
            var offsets = OffsetComparison.Of((stored?.Offsets ?? []).Select(o => new OffsetNights(o.OffsetId, o.From, o.To)), named, held.FindAll(h => h.Loan != loan.Id).ConvertAll(h => h.Time), loan.OpeningDate, closing.FindAll(c => c.Loan != loan.Id));
            return new Look(loan, stored, noted, rates, offsets, StateOf(loan, noted, rates, offsets, told[loan.Id]), UndoOf(rates.Typed, offsets.Typed, told[loan.Id], nameable));
        })];
    }

    private static NotedTermsState StateOf(AccountEntity loan, IReadOnlyList<NotedStep> noted, RateComparison rates, OffsetComparison offsets, IEnumerable<ChangeEntity> told)
    {
        // A rate somebody entered between two notes is held against the note before it.
        var steps = rates.Lines.Where(l => l.Effect is NotedEffect.Added or NotedEffect.Differs).Select(l => noted.Last(n => n.From <= l.From)).ToList();
        var times = offsets.Lines.Where(l => l.Effect is NotedEffect.Added or NotedEffect.Differs).Select(l => AsNoted(l.Noted)).ToList();
        if (loan.ClosedOn is not null || steps.Count + times.Count == 0) return NotedTermsState.Unspecified;
        var fields = told.SelectMany(c => c.Fields).ToList();
        // All that a day may have had, so a later note that says which of two it was is news.
        var knownRates = fields.Where(f => f.Field == RecordedRates.BankField).SelectMany(f => (RecordedRates.Read(f.New) ?? []).GroupBy(r => r.From)).Select(RecordedRates.Write).ToHashSet();
        var knownTimes = fields.Where(f => f.Field == RecordedOffsets.BankField).SelectMany(f => RecordedOffsets.Read(f.New) ?? []).ToHashSet();
        return steps.Any(n => !knownRates.Contains(RecordedRates.Write(RatesOf(n)))) || times.Any(t => !knownTimes.Contains(t)) ? NotedTermsState.Offered : NotedTermsState.Dismissed;
    }

    /// <summary>What there was before the last change to the rates or offsets, if that accepted the bank's and both are still just as it left them.</summary>
    private static Before? UndoOf(IReadOnlyList<EnteredRate> rates, IReadOnlyList<OffsetNights> offsets, IEnumerable<ChangeEntity> told, List<OffsetAccount> accounts)
    {
        if (told.LastOrDefault(c => c.Fields.Exists(f => f.Field is RecordedRates.Field or "offset_accounts")) is not { Action: Used } last) return null;
        ChangedFieldEntity? Field(string name) => last.Fields.Find(f => f.Field == name);

        // A field that didn't change isn't in the record, and the rates are always one that people read too. The offsets always are.
        var ratesBefore = rates;
        if (Field(RecordedRates.Field) is { } rate)
        {
            if (RecordedRates.Read(rate.New) is not { } after || !after.SequenceEqual(rates) || RecordedRates.Read(rate.Old) is not { } before) return null;
            ratesBefore = before;
        }

        if (Field(RecordedOffsets.Field) is not { } times || RecordedOffsets.Read(times.New) is not { } timesAfter || !timesAfter.SequenceEqual(offsets) || RecordedOffsets.Read(times.Old) is not { } timesBefore) return null;
        // One that was taken away and has since been closed or become something else can't be put back.
        if (timesBefore.Except(offsets).Any(t => !accounts.Exists(a => a.Id == t.Account && a is { IsClosed: false, HoldsCash: true }))) return null;
        IReadOnlyDictionary<Guid, AccountKind>? kinds = Field(RecordedOffsets.KindsField) is { } was ? RecordedOffsets.ReadKinds(was.Old) : new Dictionary<Guid, AccountKind>();
        var taken = Field(RecordedOffsets.TakenField) is { } had ? RecordedOffsets.ReadTaken(had.Old) : [];
        return kinds is null || taken is null ? null : new(ratesBefore, timesBefore, kinds, taken);
    }

    /// <summary>With how the past charges compare, which takes longer.</summary>
    private async Task<NotedTerms> CheckedAsync(Look look, IReadOnlyList<int> lines, CancellationToken ct)
    {
        var message = ToMessage(look, lines);
        var (rates, offsets) = look.Taking(lines);
        if (look.Terms is not { } terms || rates.Count == 0 || look.Account.Source != BalanceSource.Transactions) return message;
        var found = await new InterestRun(db, clock.Today()).CheckAsync(look.Account, new(rates, ToEntities(look.Account.Id, offsets), terms.ChargeDay ?? 1, terms.FixedUntil), ct);
        if (found.Check is { Charges: { Count: > 0 } charges })
        {
            message.Result.Interest = new()
            {
                Charges = charges.Count, Agreeing = charges.Count(c => c.State is ChargeState.Right or ChargeState.Timing), Unknown = charges.Count(c => c.State == ChargeState.Unknown),
            };
        }

        return message;
    }

    private NotedTerms ToMessage(Look look, IReadOnlyList<int> lines)
    {
        var (rates, offsets) = look.Taking(lines);
        return new()
        {
            AccountId = look.Account.Id.ToString(),
            State = look.State,
            Rates =
            {
                look.Rates.Lines.Select(l =>
                {
                    var line = new NotedRate { Line = Number(look.RateLines, l), From = l.From.ToProto(), NotedBp = l.NotedBp, Effect = l.Effect, ByThen = l.ByThen, Undecided = l.IsUndecided, OtherNotedBp = { l.Others } };
                    if (l.CurrentBp is { } now) line.CurrentBp = now;
                    return line;
                }),
            },
            Offsets =
            {
                look.Offsets.Lines.Select(l => new NotedOffset
                {
                    Line = Number(look.OffsetLines, l) is > 0 and var at ? look.RateLines.Count + at : 0, AccountId = $"{l.Noted.Account}", LastFour = l.Noted.LastFour, NamedOn = l.Noted.NamedOn.ToProto(),
                    From = (l.Effect == NotedEffect.Same ? l.Noted.From : l.Taken.From ?? l.Noted.From).ToProto(), To = l.Noted.To.ToProto(), Effect = l.Effect, Reason = l.Reason, Current = { ToMessages(l.Current) },
                    FirstDate = l.IsFirstDate, GivenUpBy = { l.GivenUpBy.Select(old => old.ToString()) },
                }),
            },
            NotedNowBp = look.Noted.LastOrDefault(n => n.From <= clock.Today()) is { IsUndecided: false } last ? last.RateBp : 0,
            Offer = look.State == NotedTermsState.Unspecified ? "" : look.Offer,
            HasTerms = look.Terms is not null,
            Version = look.Terms?.Version ?? 0,
            Lines = { lines },
            Result = new() { Rates = { ToMessages(rates) }, Offsets = { ToMessages(offsets) } },
            Undo = look.Undo is { } undo && look.Account.ClosedOn is null ? new() { Rates = { ToMessages(undo.Rates) }, Offsets = { ToMessages(undo.Offsets) } } : null,
        };

        static int Number<T>(IReadOnlyList<T> choices, T line) => choices.Index().Where(c => ReferenceEquals(c.Item, line)).Select(c => c.Index + 1).FirstOrDefault();
    }

    private static List<AccountOffsetEntity> ToEntities(Guid loan, IEnumerable<OffsetNights> offsets) =>
        [.. offsets.Select(o => new AccountOffsetEntity { Id = Guid.CreateVersion7(), LoanId = loan, OffsetId = o.Account, From = o.From, To = o.To })];

    private static IEnumerable<RateStep> ToMessages(IEnumerable<EnteredRate> rates) => rates.Select(r => new RateStep { From = r.From.ToProto(), RateBp = r.RateBp });

    private static IEnumerable<OffsetPeriod> ToMessages(IEnumerable<OffsetNights> offsets) => offsets.Select(o => new OffsetPeriod { AccountId = o.Account.ToString(), From = o.From.ToProto(), To = o.To.ToProto() });
}
