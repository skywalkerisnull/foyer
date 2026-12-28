using System.Collections.Frozen;
using Prospera.Contracts.V1;

namespace Prospera.Server.Holdings.Reports;

/// <summary>What the words under Movement Type mean. Only words that can mean one thing are known; a person says what the others do.</summary>
internal static class Movement
{
    private static readonly FrozenDictionary<string, HoldingEntryKind> Known = new Dictionary<string, HoldingEntryKind>
    {
        ["BUY"] = HoldingEntryKind.Buy, ["BOUGHT"] = HoldingEntryKind.Buy, ["PURCHASE"] = HoldingEntryKind.Buy,
        ["SELL"] = HoldingEntryKind.Sell, ["SOLD"] = HoldingEntryKind.Sell, ["SALE"] = HoldingEntryKind.Sell,
        ["DRP"] = HoldingEntryKind.Reinvested, ["DRP ALLOTMENT"] = HoldingEntryKind.Reinvested,
        ["DIVIDEND REINVESTMENT"] = HoldingEntryKind.Reinvested, ["DIVIDEND REINVESTMENT PLAN"] = HoldingEntryKind.Reinvested,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a person can say that a word means, besides leaving it out.</summary>
    public static readonly IReadOnlyList<HoldingEntryKind> Choices =
        [HoldingEntryKind.Buy, HoldingEntryKind.Sell, HoldingEntryKind.Reinvested, HoldingEntryKind.TransferIn, HoldingEntryKind.TransferOut];

    /// <summary>Whether a word can only mean one thing, so that nobody is asked.</summary>
    public static bool IsPlain(string word) => Known.ContainsKey(word);

    /// <summary>Null when nobody has said and it isn't plain. An answer of Unspecified leaves it out.</summary>
    public static HoldingEntryKind? Of(string word, IReadOnlyDictionary<string, HoldingEntryKind> answers) =>
        answers.TryGetValue(word, out var said) || Known.TryGetValue(word, out said) ? said : null;
}
