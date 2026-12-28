using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The periods that net worth over time is shown for, in the order they are offered, with what each is called in an address.</summary>
internal static class WorthPeriods
{
    public static readonly IReadOnlyList<(string Slug, string Name, HistoryRange Range)> All =
        [("1-year", "1 year", HistoryRange.OneYear), ("5-years", "5 years", HistoryRange.FiveYears), ("all", "All time", HistoryRange.All)];

    /// <summary>The one an address asks for; else, or when it isn't known, the one it opens on.</summary>
    public static HistoryRange Of(string? slug, string opensOn) => (All.FirstOrDefault(p => p.Slug == slug) is { Slug: not null } asked ? asked : All.First(p => p.Slug == opensOn)).Range;
}
