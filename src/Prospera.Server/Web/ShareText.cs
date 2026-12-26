using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Shares accounts and what they hold, in words.</summary>
internal static class ShareText
{
    /// <summary>A price older than this many days is marked as old, as the API has it.</summary>
    public const int FreshDays = 5;

    /// <summary>What can be entered, in the order it is offered, with what each is called in an address.</summary>
    public static readonly IReadOnlyList<(HoldingEntryKind Kind, string Slug, string Name)> Kinds =
    [
        (HoldingEntryKind.AlreadyOwn, "already-own", "Already own"),
        (HoldingEntryKind.Buy, "buy", "Buy"),
        (HoldingEntryKind.Sell, "sell", "Sale"),
    ];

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

    public static string Link(string accountId, string securityId) => $"/shares/{accountId}/{securityId}";

    public static string Add(HoldingEntryKind kind, string accountId = "", string securityId = "") =>
        $"/shares/add?kind={Slug(kind)}{(accountId.Length == 0 ? "" : $"&account={accountId}")}{(securityId.Length == 0 ? "" : $"&security={securityId}")}";

    /// <summary>Whether a price is the last trading day's, as near as can be told without a calendar of holidays: today's, or the weekday's before it.</summary>
    public static bool IsLatest(DateOnly price, DateOnly today)
    {
        var last = today.AddDays(-1);
        while (last.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) last = last.AddDays(-1);
        return price >= last;
    }

    public static bool IsOld(DateOnly price, DateOnly today) => price < today.AddDays(-FreshDays);

    /// <summary>A holding's figures for everyone, or one person's part of them.</summary>
    public static (long Worth, long? Gain) For(Holding holding, string? personId)
    {
        if (personId is null) return (holding.Figures.WorthCents, holding.Figures.HasGainCents ? holding.Figures.GainCents : null);
        var part = holding.Parts.FirstOrDefault(p => p.PersonId == personId);
        return (part?.WorthCents ?? 0, part is { HasGainCents: true } ? part.GainCents : null);
    }
}
