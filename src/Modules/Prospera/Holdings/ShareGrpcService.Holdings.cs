using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Holdings;

public sealed partial class ShareGrpcService
{
    /// <summary>A day's change is told only when the price before the last is no more than this many days older.</summary>
    private const int DayChangeWithin = 7;

    public override async Task<ListHoldingsResponse> ListHoldings(ListHoldingsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (today, start) = Period(request.Period);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var all = await HeldAsync(start, today, ct);
        var people = await db.People.AsNoTracking().OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => p.Id).ToListAsync(ct);
        var response = new ListHoldingsResponse { Date = today.ToProto(), From = start.ToProto(), Total = Figures(all) };
        response.Holdings.AddRange(all.Select(h => ToMessage(h, today)));
        response.OldestPrice = all.Where(h => h.UnitsE8 > 0 && h.Security.NoLongerTradesFrom is null).Select(h => (DateOnly?)h.Book.PriceOn(today)!.Date).Min().ToProto();
        response.People.AddRange(people.Select(id =>
        {
            var parts = response.Holdings.SelectMany(h => h.Parts).Where(p => p.PersonId == id.ToString()).ToList();
            var whole = new HoldingPart { PersonId = id.ToString(), WorthCents = parts.Sum(p => p.WorthCents), DividendsYearCents = parts.Sum(p => p.DividendsYearCents) };
            if (parts.Count == 0 || parts.Any(p => p.HasGainCents)) whole.GainCents = parts.Sum(p => p.HasGainCents ? p.GainCents : 0);
            return whole;
        }));
        return response;
    }

    public override async Task<GetHoldingResponse> GetHolding(GetHoldingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var (accountId, securityId) = (read.Id("account_id", request.AccountId), read.Id("security_id", request.SecurityId));
        read.ThrowIfInvalid();
        var (today, start) = Period(request.Period);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var held = (await HeldAsync(start, today, ct)).SingleOrDefault(h => h.Account.Id == accountId && h.Security.Id == securityId) ?? throw RpcErrors.NotFound("Holding");
        var dividends = await db.HoldingEntries.AsNoTracking()
            .Where(e => e.AccountId == accountId && e.SecurityId == securityId && (e.Kind == HoldingEntryKind.Dividend || e.Kind == HoldingEntryKind.Reinvested)).ToListAsync(ct);
        var level = held.Line.On(today);
        var response = new GetHoldingResponse
        {
            Holding = ToMessage(held, today), From = start.ToProto(), DividendsCents = dividends.Sum(e => e.AmountCents),
            Years =
            {
                dividends.GroupBy(e => HoldingHistory.FinancialYear(e.Date)).OrderByDescending(y => y.Key).Select(y => new DividendYear
                {
                    Ending = y.Key, CashCents = y.Where(e => e.Kind == HoldingEntryKind.Dividend).Sum(e => e.AmountCents), ReinvestedCents = y.Where(e => e.Kind == HoldingEntryKind.Reinvested).Sum(e => e.AmountCents),
                    FrankingCreditCents = y.Sum(e => e.FrankingCreditCents ?? 0), WithheldCents = y.Sum(e => e.WithheldCents ?? 0),
                }),
            },
            Splits = { held.Book.Splits.Reverse().Select(ToMessage) },
        };
        if (level is null or { CostCents: not null }) response.HeldGainCents = held.Return.EndCents - (level?.CostCents ?? 0);
        if (level is null or { SoldGainCents: not null }) response.SoldGainCents = level?.SoldGainCents ?? 0;
        return response;
    }

    public override async Task<GetHoldingHistoryResponse> GetHoldingHistory(GetHoldingHistoryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var (accountId, securityId) = (read.OptionalId("account_id", request.AccountId), read.OptionalId("security_id", request.SecurityId));
        read.ThrowIfInvalid();
        var (today, start) = Period(request.Period);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var accounts = await db.Accounts.Where(a => a.Source == BalanceSource.Holdings && (accountId == null || a.Id == accountId)).Select(a => a.Id).ToListAsync(ct);
        var books = await db.HoldingBooksAsync(accounts, onlyOn: null, ct);
        var all = accounts.SelectMany(books.In).Where(h => securityId is null || h.SecurityId == securityId).ToList();
        var (points, leavesOut) = HoldingHistory.Of([.. all.Select(h => (h.Book, h.Line))], start, today);
        var book = securityId is null ? null : all.FirstOrDefault().Book;
        return new()
        {
            LeavesOut = leavesOut,
            Points =
            {
                points.Select(p => new HoldingPoint
                {
                    Date = p.Date.ToProto(), WorthCents = p.Worth, PutInCents = p.PutIn, PriceMicros = book?.PriceOn(p.Date) is { } price ? book.PriceFor(price, today) : 0,
                }),
            },
        };
    }

    private (DateOnly Today, DateOnly? Start) Period(HoldingPeriod period)
    {
        if (!Enum.IsDefined(period)) throw RpcErrors.Invalid("period", "Choose a period.");
        var today = clock.Today();
        return (today, HoldingHistory.StartOf(period, today));
    }

    /// <summary>How far the last price moved the units held now.</summary>
    private sealed record DayMove(DateOnly Date, DateOnly Since, long Cents, long BeforeCents);

    /// <summary>One holding with what it did over a period.</summary>
    /// <param name="DividendsCents">Of the last twelve months.</param>
    /// <param name="Parts">Each owner's part of its worth, dividends and, when that is known, its gain.</param>
    private sealed record HeldNow(AccountEntity Account, SecurityEntity Security, IEnumerable<string> PastCodes, SecurityBook Book, HoldingLine Line, long UnitsE8, HoldingReturn Return,
        long DividendsCents, DayMove? Day, IReadOnlyList<HoldingPart> Parts);

    /// <summary>Every holding there is or was, by account and then the most worth first, each with its return since a day; null for since it began.</summary>
    private async Task<IReadOnlyList<HeldNow>> HeldAsync(DateOnly? start, DateOnly today, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Shares).ThenInclude(s => s.Person).Where(a => a.Source == BalanceSource.Holdings).OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);
        var books = await db.HoldingBooksAsync([.. accounts.Select(a => a.Id)], onlyOn: null, ct);
        var securities = await db.Securities.AsNoTracking().Where(s => books.Books.Keys.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var past = await PastCodesAsync(ct);
        var yearAgo = today.AddYears(-1);
        var all = new List<HeldNow>();
        foreach (var account in accounts)
        {
            var (shares, worth, gain, dividends) = (Share.Of(account), 0L, 0L, 0L);
            foreach (var (security, book, line, did) in books.In(account.Id).Select(h => (securities[h.SecurityId], h.Book, h.Line, HoldingReturn.Of(h.Book, h.Line, start, today)))
                .OrderByDescending(h => h.Item4.EndCents).ThenBy(h => h.Item1.Code, StringComparer.Ordinal).ThenBy(h => h.Item1.Id))
            {
                var paid = line.Flows.Where(f => f.Kind is FlowKind.PaidOut or FlowKind.Reinvested && f.Date > yearAgo && f.Date <= today).Aggregate(0L, (sum, f) => checked(sum + f.Cents!.Value));
                // Each part is what the running total's part grew by. So the parts add up across to the holding and down to the owner's part of the
                // whole account, which is what net worth and the accounts page say.
                var (worthParts, paidParts, gainParts) = (Next(ref worth, did.EndCents), Next(ref dividends, paid), did.GainCents is { } made ? Next(ref gain, made) : null);
                var parts = worthParts.Select(p =>
                {
                    var part = new HoldingPart { PersonId = p.Key.ToString(), WorthCents = p.Value, DividendsYearCents = paidParts[p.Key] };
                    if (gainParts is not null) part.GainCents = gainParts[p.Key];
                    return part;
                });
                var units = line.UnitsOn(today);
                all.Add(new(account, security, past[security.Id], book, line, units, did, paid, Moved(book, units, today), [.. parts]));
            }

            IReadOnlyDictionary<Guid, long> Next(ref long total, long cents)
            {
                var (before, after) = (OwnershipShares.Split(total, shares), OwnershipShares.Split(total = checked(total + cents), shares));
                return after.ToDictionary(p => p.Key, p => p.Value - before[p.Key]);
            }
        }

        return all;
    }

    private static DayMove? Moved(SecurityBook book, long units, DateOnly today)
    {
        if (units == 0 || book.PriceOn(today) is not { } last || book.PriceBefore(today) is not { } before || last.Date > before.Date.AddDays(DayChangeWithin)) return null;
        var then = book.Worth(units, before, today);
        return new(last.Date, before.Date, book.Worth(units, last, today) - then, then);
    }

    private static HoldingFigures Figures(IReadOnlyList<HeldNow> all)
    {
        var figures = new HoldingFigures
        {
            WorthCents = all.Aggregate(0L, (sum, h) => checked(sum + h.Return.EndCents)), GainLeavesOut = all.Count(h => h.Return.GainCents is null), DividendsYearCents = all.Aggregate(0L, (sum, h) => checked(sum + h.DividendsCents)),
        };
        if (all.Count == 0 || figures.GainLeavesOut < all.Count) figures.GainCents = all.Aggregate(0L, (sum, h) => checked(sum + (h.Return.GainCents ?? 0)));
        var rate = ReturnRate.Of(all.Select(h => h.Return));
        if (figures.HasGainCents && rate.Bp is { } bp) figures.ReturnBp = bp;
        if (figures.HasGainCents && rate.YearlyBp is { } yearly) figures.YearlyBp = yearly;

        // Only what was priced on the latest day: the others' last move was on another.
        var moves = all.Select(h => h.Day).OfType<DayMove>().ToList();
        if (moves.Count == 0) return figures;
        moves = [.. moves.Where(m => m.Date == moves.Max(x => x.Date))];
        var (change, before) = (moves.Sum(m => m.Cents), moves.Sum(m => m.BeforeCents));
        if (before > 0) figures.DayChange = new() { Date = moves[0].Date.ToProto(), Since = moves.Min(m => m.Since).ToProto(), ChangeCents = change, ChangeBp = (int)Math.Clamp(Whole.Divide((Int128)change * 10_000, before), int.MinValue, int.MaxValue) };
        return figures;
    }

    private Holding ToMessage(HeldNow held, DateOnly today)
    {
        var (book, level) = (held.Book, held.Line.On(today));
        var price = book.PriceOn(today);
        var message = new Holding
        {
            AccountId = held.Account.Id.ToString(), Security = ToMessage(held.Security, held.PastCodes, book, today), UnitsE8 = held.UnitsE8, Price = Price(book, price, today),
            PriceIsOld = held.UnitsE8 > 0 && held.Security.NoLongerTradesFrom is null && price?.Date < today.AddDays(-settings.Get(ProsperaSettings.PriceFresh)),
            Figures = Figures([held]), CostBasis = level?.Basis ?? CostBasis.Exact, FirstEntry = held.Line.First.ToProto(), Parts = { held.Parts },
        };
        if (level?.CostCents is { } cost) message.CostCents = cost;
        return message;
    }

    private static SecuritySplit ToMessage(SecuritySplitEntity split) => new() { Date = split.Date.ToProto(), NewUnits = split.NewUnits, OldUnits = split.OldUnits };
}
