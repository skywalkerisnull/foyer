using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>How many years ahead a forecast can look.</summary>
internal static class Horizons
{
    /// <summary>As far as anything looks, whatever is offered: when loans are gone is always looked for this far ahead.</summary>
    public const int Longest = 30;

    /// <summary>More of them would leave the switch no room on a phone.</summary>
    private const int Most = 4;

    /// <summary>Those the home chose, the shortest first.</summary>
    public static IReadOnlyList<int> Offered(HomeChoices home) => [.. home.Get(ProsperaSettings.Horizons).Distinct().Order().Take(Most)];

    /// <summary>"1, 5, 10 or 30 years".</summary>
    public static string Words(IReadOnlyList<int> offered, string last = "or") => offered is [var only] ? $"{only} {(only == 1 ? "year" : "years")}" : $"{string.Join(", ", offered.SkipLast(1))} {last} {offered[^1]} years";
}
