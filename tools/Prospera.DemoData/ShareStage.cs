using System.Net;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>
/// Stage 6: what "Index funds" holds. It changes over from recorded values to holdings that come to the same on the day its values begin. The
/// buys and the cash dividends are the ones on the first person's bank statement. Every security is invented and not listed.
/// </summary>
internal sealed class ShareStage(Ready ready, ulong seed, TextWriter output)
{
    private const long Unit = 100_000_000, Dollar = 1_000_000, Brokerage = 5_00;
    private const string Purchase = "TALLOW STREET INVEST PURCHASE", Distribution = "TALLOW STREET DISTRIBUTION";

    /// <summary>One invented security.</summary>
    /// <param name="Units">Held at the start.</param>
    /// <param name="Cents">What those had cost, about.</param>
    /// <param name="Micros">The price at the start.</param>
    /// <param name="Low">The least the price moves in a day, in ten-thousandths, and <paramref name="High"/> the most.</param>
    private sealed record Invented(string Code, string Name, SecurityKind Kind, long Units, long Cents, long Micros, int Low, int High);

    // 200 at $100, 300 at $50 and 2,000 at $3.50 are $42,000, which is what the account's values start from.
    private static readonly Invented[] All =
    [
        new("TSAU1", "Tallow Street Australian Index", SecurityKind.Fund, 200, 17_400_00, 100_000_000, -88, 95),
        new("TSWD1", "Tallow Street World Index", SecurityKind.Fund, 300, 12_100_00, 50_000_000, -96, 106),
        new("KSTR1", "Kestrel Infrastructure", SecurityKind.Fund, 2_000, 7_900_00, 3_500_000, -70, 70),
    ];

    private readonly ProsperaApi api = ready.Api;
    private readonly List<string> done = [];

    public string Current { get; private set; } = "starting";

    /// <summary>What was added.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>Whether this server has holdings yet.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        try
        {
            await api.GetAsync<ListSecuritiesResponse>("/prospera/v1/securities", ct);
            return true;
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    /// <returns>What isn't as meant.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, HouseholdAccounts.ForForecast, ct);
        var account = await api.GetAsync<Account>($"/prospera/v1/accounts/{accounts[Funds].Id}", ct);
        var entered = (await api.GetAsync<ListEntriesResponse>($"/prospera/v1/holdings/entries?account_id={account.Id}", ct)).Entries;
        if (entered.Count > 0) return [];
        var values = (await api.GetAsync<ListValuesResponse>($"/prospera/v1/accounts/{account.Id}/values", ct)).Values.OrderBy(v => HistoryStage.FromDate(v.Date)).ToList();
        var known = (await api.GetAsync<ListSecuritiesResponse>("/prospera/v1/securities", ct)).Securities;
        if (values.Count == 0 || known.Any(s => All.All(a => a.Code != s.Code)))
        {
            output.WriteLine("  Left out: the household has shares or values of its own");
            return [];
        }

        var start = HistoryStage.FromDate(values[0].Date);
        var bank = (await BudgetStage.TransactionsAsync(api, [accounts[First].Id], start.AddDays(1), ct)).OrderBy(t => HistoryStage.FromDate(t.Date)).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        // One splits 2 for 1, the first weekday of the ninth month.
        var split = Weekday(new DateOnly(start.Year, start.Month, 1).AddMonths(8));
        var walks = All.Select((s, i) => Walk(s, seed + (ulong)i + 1, start, split)).ToList();

        if (account.Source != BalanceSource.Holdings)
        {
            Current = "changing the account over";
            var change = new UpdateAccountRequest { Id = account.Id, Version = account.Version, Name = account.Name, Institution = account.Institution, Kind = account.Kind, LastFour = account.LastFour, Source = BalanceSource.Holdings, Owners = { account.Owners } };
            await api.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", change, ct);
        }

        var ids = new string[All.Length];
        foreach (var (i, security) in All.Index())
        {
            Current = $"adding {security.Code}";
            var entry = await api.PostAsync<HoldingEntry>("/prospera/v1/holdings/entries", new CreateEntryRequest
            {
                AccountId = account.Id, NewSecurity = new() { Code = security.Code, Name = security.Name, Exchange = SecurityExchange.NotListed, Kind = security.Kind }, Kind = HoldingEntryKind.AlreadyOwn,
                Date = HistoryStage.ToDate(start), UnitsE8 = security.Units * Unit, AmountCents = security.Cents, CostBasis = CostBasis.Estimate, PriceMicros = security.Micros,
            }, ct);
            ids[i] = entry.SecurityId;
        }

        done.Add("what was already owned");
        if (split <= ready.Today)
        {
            Current = "splitting TSWD1";
            try
            {
                await api.PostAsync<SecuritySplit>($"/prospera/v1/securities/{ids[1]}/splits", new RecordSplitRequest { Date = HistoryStage.ToDate(split), NewUnits = 2, OldUnits = 1 }, ct);
            }
            catch (ApiException ex) when (ex.Status == HttpStatusCode.BadRequest && known.Count > 0)
            {
                // There already, from a time this stopped half-way and its entries were deleted since.
            }
        }

        Current = "adding prices";
        // Kestrel's stop on the day the last value was recorded, so it shows as old.
        var stops = HistoryStage.FromDate(values[^1].Date);
        foreach (var (i, walk) in walks.Index())
        {
            var prices = walk.Where(p => p.Key > start && p.Key <= (i == 2 ? stops : ready.Today) && p.Key.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                .Select(p => new RecordPriceRequest { SecurityId = ids[i], Date = HistoryStage.ToDate(p.Key), PriceMicros = p.Value });
            foreach (var some in prices.Chunk(1000)) await api.PostAsync<RecordPricesResponse>("/prospera/v1/securities/prices:record", new RecordPricesRequest { Prices = { some } }, ct);
        }

        done.Add("prices");
        var buys = 0;
        foreach (var row in bank.Where(t => t.AmountCents < -Brokerage && t.Description.Contains(Purchase, StringComparison.OrdinalIgnoreCase)))
        {
            Current = "adding buys";
            var (which, on, cents) = (buys++ % 2, HistoryStage.FromDate(row.Date), -row.AmountCents);
            // To four places, as a fund gives them.
            var units = (long)((Int128)(cents - Brokerage) * Dollar * Unit / 100 / walks[which][on] / 10_000 * 10_000);
            await api.PostAsync<HoldingEntry>("/prospera/v1/holdings/entries", new CreateEntryRequest
            {
                AccountId = account.Id, SecurityId = ids[which], Kind = HoldingEntryKind.Buy, Date = row.Date, UnitsE8 = units, AmountCents = cents, BrokerageCents = Brokerage,
            }, ct);
        }

        done.Add($"{buys} buys");
        foreach (var row in bank.Where(t => t.AmountCents > 0 && t.Description.Contains(Distribution, StringComparison.OrdinalIgnoreCase)))
        {
            Current = "adding dividends";
            // Seven tenths of it franked, at a company tax rate of 30%.
            var franked = row.AmountCents * 7 / 10;
            await api.PostAsync<HoldingEntry>("/prospera/v1/holdings/entries", new CreateEntryRequest
            {
                AccountId = account.Id, SecurityId = ids[0], Kind = HoldingEntryKind.Dividend, Date = row.Date, AmountCents = row.AmountCents, FrankedCents = franked, UnfrankedCents = row.AmountCents - franked,
                FrankingCreditCents = franked * 3 / 7,
            }, ct);
            // Kestrel pays on the same days, 7 cents a unit, and it all buys more.
            const long paid = 2_000 * 7;
            await api.PostAsync<HoldingEntry>("/prospera/v1/holdings/entries", new CreateEntryRequest
            {
                AccountId = account.Id, SecurityId = ids[2], Kind = HoldingEntryKind.Reinvested, Date = row.Date, AmountCents = paid, UnitsE8 = (long)((Int128)paid * Dollar / 100 / walks[2][HistoryStage.FromDate(row.Date)]) * Unit,
            }, ct);
        }

        done.Add("dividends");
        var now = await api.GetAsync<Account>($"/prospera/v1/accounts/{account.Id}", ct);
        var holdings = await api.GetAsync<ListHoldingsResponse>("/prospera/v1/holdings", ct);
        output.WriteLine($"  {account.Name} holds {holdings.Holdings.Count} securities, with {buys} buys from the bank statement");
        return now.BalanceCents == holdings.Holdings.Where(h => h.AccountId == account.Id).Sum(h => h.Figures.WorthCents) ? [] : [$"{account.Name} isn't worth what it holds"];
    }

    private static DateOnly Weekday(DateOnly day) => day.DayOfWeek switch { DayOfWeek.Saturday => day.AddDays(2), DayOfWeek.Sunday => day.AddDays(1), _ => day };

    /// <summary>A price for every day up to today, in whole millionths. It moves on weekdays only.</summary>
    private Dictionary<DateOnly, long> Walk(Invented security, ulong from, DateOnly start, DateOnly split)
    {
        var random = new SplitMix64(from);
        var (price, walk) = (security.Micros, new Dictionary<DateOnly, long>());
        for (var day = start; day <= ready.Today; day = day.AddDays(1))
        {
            if (day == split && security.Code == "TSWD1") price /= 2;
            if (day > start && day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) price += price * random.Between(security.Low, security.High) / 10_000;
            // A fund's price has four places.
            walk[day] = price / 100 * 100;
        }

        return walk;
    }
}
