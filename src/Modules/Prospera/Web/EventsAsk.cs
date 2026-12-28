using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Which of the forecast's events a page's address asks for: for the list of them, and for the panel that chooses.</summary>
internal sealed record EventsAsk(ForecastAsk Ask, string Account, ForecastFigure Figure, ForecastEventKind Kind, DateOnly? From, DateOnly? To, string TaxOf)
{
    public const string Page = "/prospera/forecast/events";

    /// <summary>Whether both dates could be read, or weren't given.</summary>
    public bool HasDates { get; private init; } = true;

    /// <summary>Whether anything narrows them.</summary>
    public bool IsNarrowed => Account.Length + TaxOf.Length > 0 || Figure != default || Kind != default || From is not null || To is not null;

    /// <summary>
    /// Whether what a month's events add up to can be read off the forecast's own months: for all events, one account's or one figure's,
    /// over all of the forecast. Of others the events themselves are listed.
    /// </summary>
    public bool ByMonth => HasDates && From is null && To is null && Kind == default && TaxOf.Length == 0 && (Account.Length == 0 || Figure == default);

    /// <summary>From an address, where anything unknown is left out.</summary>
    public static EventsAsk Of(HttpRequest request, HouseholdNames names, HomeChoices home)
    {
        var query = request.Query;
        var good = Day(query["from"], out var from) & Day(query["to"], out var to);
        return new(ForecastAsk.Of(query["years"], query["who"], names, home) with { ScenarioId = Guid.TryParse(query["whatif"], out var id) ? id.ToString() : "" },
            names.Account(query["account"].ToString())?.Id ?? "", Named<ForecastFigure>(query["figure"]), Named<ForecastEventKind>(query["kind"]), from, to,
            names.People.Any(p => p.Id == query["tax"]) ? query["tax"].ToString() : "") { HasDates = good };
    }

    public string Address(string page = "") => Ask.Events(Account, Figure, Kind, From, To, page, TaxOf);

    /// <summary>The address with one more thing in it.</summary>
    public string With(string name, string value, string page = "") => Address(page) is var address ? $"{address}{(address.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{name}={value}" : "";

    /// <summary>What a month's events add up to, by the forecast's points at its end and at the end before.</summary>
    public long Sum(RunForecastResponse run, ForecastPoint before, ForecastPoint end)
    {
        if (Account.Length > 0) return run.Accounts.Index().FirstOrDefault(a => a.Item.Id == Account) is { Item: not null } one ? end.BalancesCents[one.Index] - before.BalancesCents[one.Index] : 0;
        return Figure switch
        {
            ForecastFigure.MoneyIn => end.MoneyInCents,
            ForecastFigure.MoneyOut => -end.MoneyOutCents,
            ForecastFigure.OneOff => end.OneOffCents,
            ForecastFigure.InterestCharged => -end.InterestChargedCents,
            ForecastFigure.InterestEarned => end.InterestEarnedCents,
            _ => end.NetWorthCents - before.NetWorthCents,
        };
    }

    private static bool Day(string? text, out DateOnly? day)
    {
        var good = DayText.TryParse(text, out var read);
        day = good ? read : null;
        return good || string.IsNullOrWhiteSpace(text);
    }

    private static T Named<T>(string? name) where T : struct, Enum => Enum.TryParse<T>(name, out var value) && Enum.IsDefined(value) ? value : default;
}

/// <summary>What the forecast's figures and events are called.</summary>
internal static class EventWords
{
    public static string Of(ForecastFigure figure) => figure switch
    {
        ForecastFigure.MoneyIn => "Money in",
        ForecastFigure.MoneyOut => "Money out",
        ForecastFigure.InterestCharged => "Interest charged",
        ForecastFigure.InterestEarned => "Interest earned",
        ForecastFigure.OneOff => "One-off transfers",
        _ => "Everything",
    };

    public static string Of(ForecastEventKind kind) => kind switch
    {
        ForecastEventKind.PayIn => "Pay, after tax",
        ForecastEventKind.IncomeIn => "Income",
        ForecastEventKind.InterestEarned => "Interest earned",
        ForecastEventKind.DividendIn => "Dividend",
        ForecastEventKind.TaxRefund => "Tax refund",
        ForecastEventKind.SuperContribution => "Paid into super",
        ForecastEventKind.ContributionsTax => "Tax on money into super",
        ForecastEventKind.TransferOut => "Transfer out",
        ForecastEventKind.TransferIn => "Transfer in",
        ForecastEventKind.InterestCharged => "Interest charged",
        ForecastEventKind.Repayment => "Loan repayment",
        ForecastEventKind.BillOut => "Bill",
        ForecastEventKind.Spending => "Spending",
        ForecastEventKind.CardPayment => "Card payment",
        ForecastEventKind.TaxBill => "Tax to pay",
        ForecastEventKind.Growth => "Change in value",
        _ => "Anything",
    };
}
