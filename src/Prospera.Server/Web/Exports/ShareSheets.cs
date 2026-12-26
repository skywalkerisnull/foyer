using Prospera.Contracts.V1;
using Prospera.Server.Excel;
using Prospera.Server.Holdings;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What is held and everything that happened to it, for a file.</summary>
/// <param name="All">Over the period of the page.</param>
/// <param name="Prices">The prices entered for what is held, by security.</param>
internal sealed record ShareRecords(ListHoldingsResponse All, IReadOnlyList<HoldingEntry> Entries, IReadOnlyList<Security> Securities, IReadOnlyDictionary<string, IReadOnlyList<SecurityPrice>> Prices)
{
    public static async Task<ShareRecords> LoadAsync(ProsperaApiClient api, HoldingPeriod period, CancellationToken ct)
    {
        var (all, entries, securities) = (api.ListHoldingsAsync(period, ct), api.ListEntriesAsync(ct: ct), api.ListSecuritiesAsync(ct));
        await Task.WhenAll(all, entries, securities);
        var prices = new Dictionary<string, IReadOnlyList<SecurityPrice>>();
        foreach (var security in (await securities).Where(s => s.Held)) prices[security.Id] = await api.ListPricesAsync(security.Id, ct);
        return new(await all, await entries, await securities, prices);
    }
}

/// <summary>The sheets about shares. Codes and names are text, never part of a formula.</summary>
internal static class ShareSheets
{
    public static void AddShares(this Workbook book, ShareRecords records, HouseholdNames names)
    {
        var securities = records.Securities.ToDictionary(s => s.Id);
        AddHoldings(book, records.All, names);
        AddEntries(book, records, names, securities);
        AddDividends(book, records, names, securities);
        AddPrices(book, records, securities);
    }

    private static void AddHoldings(Workbook book, ListHoldingsResponse all, HouseholdNames names)
    {
        var sheet = book.AddSheet("Holdings", "What is held", [
            $"Worth on {DayText.Short(all.Date)}, at the last prices entered. The gain is {ShareText.Since(all.From)}: worth now, plus sales and dividends, less what was put in.",
            "Cost is by average, so the gain is not the gain for tax. Empty means the cost isn't known. Nothing here is advice.",
        ],
        [
            new("Account"), new("Code"), new("Name"), new("Units"), new("Price"), new("Price from"), new("Worth", Total: true), new("Cost", Total: true), new("Gain", Total: true), new("Return"),
            new("Dividends, last 12 months", Total: true), .. names.People.Select(p => new Column($"{p.DisplayName}'s part of worth", Total: true)),
        ]);
        foreach (var holding in all.Holdings)
        {
            var figures = holding.Figures;
            sheet.AddRow([
                Cell.Text(names.AccountName(holding.AccountId)), Cell.Text(holding.Security.Code), Cell.Text(holding.Security.Name), Cell.Units(holding.UnitsE8), Cell.Price(holding.Price?.PriceMicros), Cell.Date(holding.Price?.Date.ToDay()),
                Cell.Money(figures.WorthCents), Cell.Money(holding.HasCostCents ? holding.CostCents : null), Cell.Money(figures.HasGainCents ? figures.GainCents : null),
                figures.HasReturnBp ? Cell.Rate(figures.ReturnBp) : Cell.Blank, Cell.Money(figures.DividendsYearCents),
                .. names.People.Select(p => Cell.Money(holding.Parts.FirstOrDefault(o => o.PersonId == p.Id)?.WorthCents)),
            ]);
        }

        sheet.AddTotals();
    }

    private static void AddEntries(Workbook book, ShareRecords records, HouseholdNames names, Dictionary<string, Security> securities)
    {
        var sheet = book.AddSheet("Share entries", "Everything entered about shares", ["Money is what changed hands in all. A correction's units are what the statement said there were."],
            new("Date"), new("Account"), new("Code"), new("What"), new("Units"), new("Amount"), new("Brokerage"), new("Cost is"), new("Other account"), new("Franking credit"), new("Franked"), new("Unfranked"), new("Tax withheld"),
            new("Carried forward"), new("Settled"), new("Reference"));
        foreach (var entry in records.Entries)
        {
            var hasAmount = entry.Kind is not (HoldingEntryKind.TransferOut or HoldingEntryKind.Correction) && entry.CostBasis != CostBasis.NotKnown;
            sheet.AddRow([
                Cell.Date(entry.Date.ToDay()), Cell.Text(names.AccountName(entry.AccountId)), Cell.Text(securities[entry.SecurityId].Code), Cell.Text(ShareText.Name(entry.Kind)),
                entry.Kind == HoldingEntryKind.Dividend ? Cell.Blank : Cell.Units(entry.UnitsE8), Cell.Money(hasAmount ? entry.AmountCents : null),
                Cell.Money(entry.Kind is HoldingEntryKind.Buy or HoldingEntryKind.Sell ? entry.BrokerageCents : null),
                Cell.Text(entry.Kind is not (HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn) ? "" : entry.CostBasis switch { CostBasis.Exact => "Exact", CostBasis.Estimate => "An estimate", _ => "Not known" }),
                Cell.Text(entry.OtherAccountId.Length > 0 ? names.AccountName(entry.OtherAccountId) : ""),
                Cell.Money(entry.HasFrankingCreditCents ? entry.FrankingCreditCents : null), Cell.Money(entry.HasFrankedCents ? entry.FrankedCents : null), Cell.Money(entry.HasUnfrankedCents ? entry.UnfrankedCents : null),
                Cell.Money(entry.HasWithheldCents ? entry.WithheldCents : null), Cell.Money(entry.HasCarriedForwardCents ? entry.CarriedForwardCents : null), Cell.Date(entry.SettlesOn?.ToDay()), Cell.Text(entry.Reference),
            ]);
        }
    }

    private static void AddDividends(Workbook book, ShareRecords records, HouseholdNames names, Dictionary<string, Security> securities)
    {
        var sheet = book.AddSheet("Dividends", "Dividends by financial year", ["A year runs from July to June. Franking credits and tax withheld are only what was entered."],
            new("Year to June"), new("Account"), new("Code"), new("Paid to you", Total: true), new("Reinvested", Total: true), new("Franking credits", Total: true), new("Tax withheld", Total: true));
        var years = records.Entries.Where(e => e.Kind is HoldingEntryKind.Dividend or HoldingEntryKind.Reinvested)
            .GroupBy(e => (Year: HoldingHistory.FinancialYear(e.Date.ToDay()), e.AccountId, e.SecurityId))
            .OrderByDescending(g => g.Key.Year).ThenBy(g => names.AccountName(g.Key.AccountId), StringComparer.CurrentCulture).ThenBy(g => securities[g.Key.SecurityId].Code, StringComparer.Ordinal);
        foreach (var year in years)
        {
            sheet.AddRow([
                Cell.Number(year.Key.Year), Cell.Text(names.AccountName(year.Key.AccountId)), Cell.Text(securities[year.Key.SecurityId].Code),
                Cell.Money(year.Where(e => e.Kind == HoldingEntryKind.Dividend).Sum(e => e.AmountCents)), Cell.Money(year.Where(e => e.Kind == HoldingEntryKind.Reinvested).Sum(e => e.AmountCents)),
                Cell.Money(year.Sum(e => e.FrankingCreditCents)), Cell.Money(year.Sum(e => e.WithheldCents)),
            ]);
        }

        sheet.AddTotals();
    }

    private static void AddPrices(Workbook book, ShareRecords records, Dictionary<string, Security> securities)
    {
        var sheet = book.AddSheet("Prices", "Prices entered for what is held", ["Each is as it was on the day: a later split doesn't change it."], new("Code"), new("Date"), new("Price"));
        foreach (var (id, prices) in records.Prices.OrderBy(p => securities[p.Key].Code, StringComparer.Ordinal))
        {
            foreach (var price in prices) sheet.AddRow(Cell.Text(securities[id].Code), Cell.Date(price.Date.ToDay()), Cell.Price(price.PriceMicros));
        }
    }
}
