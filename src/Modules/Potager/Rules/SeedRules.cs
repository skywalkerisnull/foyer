using System.Globalization;

namespace Potager.Rules;

/// <summary>In the order the contract has them.</summary>
public enum Freshness { Unknown, Good, UseThisSeason, Old }

/// <summary>In the order the contract has them.</summary>
public enum Timing { Unknown, Now, Soon, Wait }

/// <summary>How long seed keeps, when to sow it, and what's missing from the box.</summary>
public static class SeedRules
{
    /// <summary>How long ahead "soon" is, in days: time to buy a packet and have it come.</summary>
    public const int Soon = 42;

    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>What's printed on it, else as long as its plant's seed keeps. Null when neither is known.</summary>
    public static DateOnly? GoodUntil(DateOnly? useBy, DateOnly? packedOn, int? keepsYears) => useBy ?? (keepsYears is { } years ? packedOn?.AddYears(years) : null);

    public static Freshness Age(DateOnly? goodUntil, DateOnly today) =>
        goodUntil is not { } until ? Freshness.Unknown : until < today ? Freshness.Old : until < today.AddYears(1) ? Freshness.UseThisSeason : Freshness.Good;

    /// <summary>What a packet says of its own variety, else what's known of the plant.</summary>
    public static int? DaysToHarvest(int? packet, int? plant) => packet ?? plant;

    /// <summary>Whether to start it, and until or from when.</summary>
    public static (Timing Timing, string Says) When(SowingWindow? window, DateOnly today)
    {
        if (window is not { } w) return (Timing.Unknown, "");
        if (w.AllYear) return (Timing.Now, "All year");
        if (w.Around(today) is { } open) return (Timing.Now, $"{(w.IsLastWeeks(today) ? "Last weeks: until" : "Until")} {open.Last.ToString("d MMMM", Here)}");
        var opens = new DateOnly(w.From > today.Month ? today.Year : today.Year + 1, w.From, 1);
        return (opens.DayNumber - today.DayNumber <= Soon ? Timing.Soon : Timing.Wait, $"From {opens.ToString("d MMMM", Here)}");
    }

    /// <summary>Why seed for something on the family's list is to be bought; null when it isn't. <paramref name="inTheBox"/> is the age of each packet with any left.</summary>
    public static string? ToBuy(SowingWindow? window, IReadOnlyCollection<Freshness> inTheBox, DateOnly today) =>
        When(window, today).Timing is not (Timing.Now or Timing.Soon) || inTheBox.Any(age => age != Freshness.Old) ? null
        : inTheBox.Count == 0 ? "None in the seed box." : "What's here is probably too old.";
}
