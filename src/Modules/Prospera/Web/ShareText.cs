using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Shares accounts and what they hold, in words.</summary>
internal static class ShareText
{
    /// <summary>What can be entered, in the order it is offered, with what each is called in an address.</summary>
    public static readonly IReadOnlyList<(HoldingEntryKind Kind, string Slug, string Name)> Kinds =
    [
        (HoldingEntryKind.AlreadyOwn, "already-own", "Already own"),
        (HoldingEntryKind.Buy, "buy", "Buy"),
        (HoldingEntryKind.Sell, "sell", "Sale"),
        (HoldingEntryKind.Dividend, "dividend", "Dividend"),
        (HoldingEntryKind.Reinvested, "reinvested", "Reinvested"),
        (HoldingEntryKind.TransferIn, "transfer-in", "Transfer in"),
        (HoldingEntryKind.TransferOut, "transfer-out", "Transfer out"),
        (HoldingEntryKind.Correction, "correction", "Correct units"),
    ];

    /// <summary>The periods, in the order they are offered, with what each is called in an address.</summary>
    public static readonly IReadOnlyList<(HoldingPeriod Period, string Slug, string Name)> Periods =
    [
        (HoldingPeriod.OneMonth, "1-month", "1 month"),
        (HoldingPeriod.ThreeMonths, "3-months", "3 months"),
        (HoldingPeriod.SixMonths, "6-months", "6 months"),
        (HoldingPeriod.OneYear, "1-year", "1 year"),
        (HoldingPeriod.FinancialYear, "financial-year", "This financial year"),
        (HoldingPeriod.All, "all", "All"),
    ];

    /// <summary>The one an address asks for; else, or when it isn't known, the one that shares open on (<see cref="ProsperaSettings.SharesPeriod"/>).</summary>
    public static HoldingPeriod PeriodOf(string? slug, HoldingPeriod opensOn = HoldingPeriod.All) =>
        Periods.FirstOrDefault(p => p.Slug == slug).Period is not HoldingPeriod.Unspecified and var period ? period : opensOn;

    /// <summary>What shares open on for whoever is asking.</summary>
    public static HoldingPeriod OpensOn(ISettings settings, HttpContext? context) => PeriodOf(settings.Get(ProsperaSettings.SharesPeriod, context));

    /// <summary>A page's address with a period, unless it opens on that by itself or none is given, and a person when one is chosen.</summary>
    public static string WithPeriod(string page, HoldingPeriod? period, HoldingPeriod opensOn, string? personId = null)
    {
        var query = string.Join('&', new[] { period is null || period == opensOn ? null : $"period={Periods.First(p => p.Period == period).Slug}", personId is null ? null : $"person={personId}" }.OfType<string>());
        return query.Length == 0 ? page : $"{page}?{query}";
    }

    /// <summary>"since 28 Nov 2026"; for all time, "since you began".</summary>
    public static string Since(Google.Type.Date? from) => from is null ? "since you began" : $"since {DayText.Short(from)}";

    /// <summary>"up 11.4%", to a tenth: a rate, never money.</summary>
    public static string Percent(int basisPoints)
    {
        var tenths = Math.Abs(Holdings.Whole.Divide(basisPoints, 10));
        return $"{(tenths == 0 ? "" : basisPoints > 0 ? "+" : "\u2212")}{tenths / 10}.{tenths % 10}%";
    }

    /// <summary>"on 24 Dec" or, when the price before it isn't the weekday's before, "from 18 Dec to 24 Dec".</summary>
    public static string DayOf(DayChange change)
    {
        var (on, since) = (change.Date.ToDay(), change.Since.ToDay());
        return IsLatest(since, on) ? $"on {DayText.Short(on)}" : $"from {DayText.Short(since)} to {DayText.Short(on)}";
    }

    public static HoldingEntryKind KindOf(string? slug) => Kinds.FirstOrDefault(k => k.Slug == slug).Kind;

    public static string Slug(HoldingEntryKind kind) => Kinds.First(k => k.Kind == kind).Slug;

    /// <summary>In the list of a holding's entries.</summary>
    public static string Name(HoldingEntryKind kind) => kind switch
    {
        HoldingEntryKind.AlreadyOwn => "Already owned",
        HoldingEntryKind.Buy => "Bought",
        HoldingEntryKind.Sell => "Sold",
        HoldingEntryKind.Dividend => "Dividend",
        HoldingEntryKind.Reinvested => "Dividend reinvested",
        HoldingEntryKind.TransferIn => "Transferred in",
        HoldingEntryKind.TransferOut => "Transferred out",
        HoldingEntryKind.Correction => "Units corrected",
        _ => "Entry",
    };

    /// <summary>For a sentence: "added a sale of".</summary>
    public static string Noun(HoldingEntryKind kind) => kind switch
    {
        HoldingEntryKind.AlreadyOwn => "what was already owned",
        HoldingEntryKind.Buy => "a buy",
        HoldingEntryKind.Sell => "a sale",
        HoldingEntryKind.Dividend => "a dividend",
        HoldingEntryKind.Reinvested => "a reinvested dividend",
        HoldingEntryKind.TransferIn => "a transfer in",
        HoldingEntryKind.TransferOut => "a transfer out",
        HoldingEntryKind.Correction => "a correction to the units",
        _ => "an entry",
    };

    public static string Name(SecurityKind kind) => kind switch
    {
        SecurityKind.Share => "Share",
        SecurityKind.Etf => "Exchange-traded fund (ETF)",
        SecurityKind.Fund => "Unlisted fund",
        _ => "Something else",
    };

    public static string Name(SecurityExchange exchange) => exchange == SecurityExchange.Asx ? "ASX" : "Not listed";

    public static string Link(Holding holding) => Link(holding.AccountId, holding.Security.Id);

    public static string Link(string accountId, string securityId) => $"/prospera/shares/{accountId}/{securityId}";

    public static string Add(HoldingEntryKind kind, string accountId = "", string securityId = "") =>
        $"/prospera/shares/add?kind={Slug(kind)}{(accountId.Length == 0 ? "" : $"&account={accountId}")}{(securityId.Length == 0 ? "" : $"&security={securityId}")}";

    /// <summary>Whether a price is the last trading day's, as near as can be told without a calendar of holidays: today's, or the weekday's before it.</summary>
    public static bool IsLatest(DateOnly price, DateOnly today)
    {
        var last = today.AddDays(-1);
        while (last.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) last = last.AddDays(-1);
        return price >= last;
    }

    /// <summary>What the API says of a price that is far from the last one.</summary>
    public const string FarPrice = Holdings.ShareGrpcService.FarPrice;
    /// <summary>The same of a list, whose table says which.</summary>
    public const string FarPrices = "Some of these are more than double the last price, or less than half of it. Check them, and tick that they are right if they are.";

    /// <summary>"Last: $98.765 on 24 Dec", to type a new one beside.</summary>
    public static string LastPrice(Security security, DateOnly today, int freshDays) => security.LastPrice is not { } price ? "No price yet."
        : $"{(security.NoLongerTradesFrom is null && IsOld(price.Date.ToDay(), today, freshDays) ? "Old" : "Last")}: {UnitText.Price(price.PriceMicros)} on {DayText.Short(price.Date)}{From(price.Source)}.";

    /// <summary>Where a price that nobody entered is from.</summary>
    public static string From(PriceSource source) => source switch { PriceSource.Trade => ", from your own trade", PriceSource.Cost => ", worked out from what they cost", _ => "" };

    /// <summary>As the API has it, after <see cref="ProsperaSettings.PriceFresh"/> days.</summary>
    public static bool IsOld(DateOnly price, DateOnly today, int freshDays) => price < today.AddDays(-freshDays);

    /// <summary>A holding's figures for everyone, or one person's part of them.</summary>
    public static (long Worth, long? Gain) For(Holding holding, string? personId)
    {
        if (personId is null) return (holding.Figures.WorthCents, holding.Figures.HasGainCents ? holding.Figures.GainCents : null);
        var part = holding.Parts.FirstOrDefault(p => p.PersonId == personId);
        return (part?.WorthCents ?? 0, part is { HasGainCents: true } ? part.GainCents : null);
    }
}
