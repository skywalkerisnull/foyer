namespace Prospera.Server.Forecasts;

/// <summary>
/// Tells a one-off from what is likely to come again, so that an average doesn't repeat it for ever. A payment is one when it is
/// $1,000 or more, is more than all the rest of its kind comes to in four weeks, and nothing with the same words and at least
/// half its size was ever there before or since. It takes records from well before the weeks averaged: otherwise a bill that
/// comes each quarter would look like one.
/// </summary>
internal static class OneOffs
{
    public const long LeastCents = 1_000_00;

    /// <summary>How long before the weeks averaged the records must begin: a quarter.</summary>
    public const int DaysBefore = 91;

    private const int RestWeeks = 4;

    /// <summary>Those that are big enough, of payments that all go one way, without their signs.</summary>
    public static IEnumerable<(Guid Id, long Cents)> Big(IReadOnlyCollection<(Guid Id, long Cents)> payments, int weeks)
    {
        var total = payments.Aggregate((Int128)0, (sum, p) => sum + p.Cents);
        return payments.Where(p => p.Cents >= LeastCents && (Int128)p.Cents * weeks > (total - p.Cents) * RestWeeks);
    }

    /// <summary>Whether another payment the same way is like this one. Money that went the other way never is.</summary>
    public static bool IsLike(long cents, string text, long otherCents, string otherText) =>
        Math.Sign(cents) == Math.Sign(otherCents) && 2 * (Int128)Math.Abs(otherCents) >= Math.Abs(cents) && Words(text) == Words(otherText);

    /// <summary>A description without what changes each time: dates, card numbers and references, which all have digits.</summary>
    internal static string Words(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => !w.Any(char.IsDigit))).ToUpperInvariant();
}
