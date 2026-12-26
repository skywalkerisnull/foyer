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
    public override async Task<ListHoldingsResponse> ListHoldings(ListHoldingsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var today = clock.Today();
        var all = await HeldAsync(null, today, ct);
        var people = await db.People.AsNoTracking().OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => p.Id).ToListAsync(ct);
        var response = new ListHoldingsResponse { Date = today.ToProto(), Total = Total([.. all.Select(h => h.Return)]) };
        response.Holdings.AddRange(all.Select(h => ToMessage(h, today)));
        response.OldestPrice = all.Where(h => h.UnitsE8 > 0 && h.Security.NoLongerTradesFrom is null).Select(h => (DateOnly?)h.Book.PriceOn(today)!.Date).Min().ToProto();
        response.People.AddRange(people.Select(id =>
        {
            var parts = response.Holdings.SelectMany(h => h.Parts).Where(p => p.PersonId == id.ToString()).ToList();
            return new HoldingPart { PersonId = id.ToString(), WorthCents = parts.Sum(p => p.WorthCents), GainCents = parts.Sum(p => p.HasGainCents ? p.GainCents : 0) };
        }));
        return response;
    }

    /// <summary>One holding with what it did over a period.</summary>
    /// <param name="Parts">Each owner's part of its worth and, when that is known, its gain.</param>
    private sealed record HeldNow(AccountEntity Account, SecurityEntity Security, IEnumerable<string> PastCodes, SecurityBook Book, HoldingLine Line, long UnitsE8, HoldingReturn Return,
        IReadOnlyList<(Guid PersonId, long Worth, long? Gain)> Parts);

    /// <summary>Every holding there is or was, by account and then the most worth first, each with its return since a day; null for since it began.</summary>
    private async Task<IReadOnlyList<HeldNow>> HeldAsync(DateOnly? start, DateOnly today, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Shares).ThenInclude(s => s.Person).Where(a => a.Source == BalanceSource.Holdings).OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);
        var books = await db.HoldingBooksAsync([.. accounts.Select(a => a.Id)], onlyOn: null, ct);
        var securities = await db.Securities.AsNoTracking().Where(s => books.Books.Keys.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var past = await PastCodesAsync(ct);
        var all = new List<HeldNow>();
        foreach (var account in accounts)
        {
            var (shares, worth, gain) = (Share.Of(account), 0L, 0L);
            foreach (var (security, book, line, did) in books.In(account.Id).Select(h => (securities[h.SecurityId], h.Book, h.Line, HoldingReturn.Of(h.Book, h.Line, start, today)))
                .OrderByDescending(h => h.Item4.EndCents).ThenBy(h => h.Item1.Code, StringComparer.Ordinal).ThenBy(h => h.Item1.Id))
            {
                // Each part is what the running total's part grew by. So the parts add up across to the holding and down to the owner's part of the
                // whole account, which is what net worth and the accounts page say.
                var (worthParts, gainParts) = (Next(ref worth, did.EndCents), did.GainCents is { } made ? Next(ref gain, made) : null);
                all.Add(new(account, security, past[security.Id], book, line, line.UnitsOn(today), did, [.. worthParts!.Select(p => (p.Key, p.Value, gainParts?[p.Key]))]));
            }

            IReadOnlyDictionary<Guid, long>? Next(ref long total, long cents)
            {
                var (before, after) = (OwnershipShares.Split(total, shares), OwnershipShares.Split(total = checked(total + cents), shares));
                return after.ToDictionary(p => p.Key, p => p.Value - before[p.Key]);
            }
        }

        return all;
    }

    private static HoldingFigures Total(IReadOnlyList<HoldingReturn> all)
    {
        var figures = new HoldingFigures { WorthCents = all.Aggregate(0L, (sum, r) => checked(sum + r.EndCents)), GainLeavesOut = all.Count(r => r.GainCents is null) };
        if (all.Count == 0 || figures.GainLeavesOut < all.Count) figures.GainCents = all.Aggregate(0L, (sum, r) => checked(sum + (r.GainCents ?? 0)));
        return figures;
    }

    private static Holding ToMessage(HeldNow held, DateOnly today)
    {
        var (book, level) = (held.Book, held.Line.On(today));
        var price = book.PriceOn(today);
        var message = new Holding
        {
            AccountId = held.Account.Id.ToString(), Security = ToMessage(held.Security, held.PastCodes, book, today), UnitsE8 = held.UnitsE8, Price = Price(book, price, today),
            PriceIsOld = held.UnitsE8 > 0 && held.Security.NoLongerTradesFrom is null && price?.Date < today.AddDays(-FreshDays),
            Figures = Total([held.Return]), CostBasis = level?.Basis ?? CostBasis.Exact, FirstEntry = held.Line.First.ToProto(),
        };
        if (level?.CostCents is { } cost) message.CostCents = cost;
        foreach (var (person, worth, gain) in held.Parts)
        {
            var part = new HoldingPart { PersonId = person.ToString(), WorthCents = worth };
            if (gain is { } made) part.GainCents = made;
            message.Parts.Add(part);
        }

        return message;
    }
}
