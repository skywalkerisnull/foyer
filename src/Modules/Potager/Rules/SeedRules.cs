using Potager.Contracts.Garden.V1;

namespace Potager.Rules;

/// <summary>In the order the contract has them.</summary>
public enum Freshness { Unknown, Good, UseThisSeason, Old }

/// <summary>How long seed keeps, when to sow it, and what's missing from the box.</summary>
public static class SeedRules
{
    /// <summary>What's printed on it, else as long as its plant's seed keeps. Null when neither is known.</summary>
    public static DateOnly? GoodUntil(DateOnly? useBy, DateOnly? packedOn, int? keepsYears) => useBy ?? (keepsYears is { } years ? packedOn?.AddYears(years) : null);

    /// <summary>How many months before it's too old it's to be used, unless the home has it otherwise.</summary>
    public const int UseWithin = 12;

    public static Freshness Age(DateOnly? goodUntil, DateOnly today, int useWithin = UseWithin) =>
        goodUntil is not { } until ? Freshness.Unknown : until < today ? Freshness.Old : until < today.AddMonths(useWithin) ? Freshness.UseThisSeason : Freshness.Good;

    /// <summary>What a packet says of its own variety, else what's known of the plant.</summary>
    public static int? DaysToHarvest(int? packet, int? plant) => packet ?? plant;

    /// <summary>Why seed for something on the family's list is to be bought; null when it isn't. <paramref name="inTheBox"/> is the age of each packet with any left.</summary>
    public static string? ToBuy(Advice advice, IReadOnlyCollection<Freshness> inTheBox) =>
        advice is Advice.Unspecified or Advice.Wait || inTheBox.Any(age => age != Freshness.Old) ? null
        : inTheBox.Count == 0 ? "None in the seed box." : "What's here is probably too old.";
}
