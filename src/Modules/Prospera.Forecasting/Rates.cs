namespace Prospera.Forecasting;

/// <summary>Money and rate arithmetic in whole cents and basis points.</summary>
public static class Rates
{
    /// <summary>One cent of interest, in cents × basis points × days: 10,000 basis points × 365 days. Every year counts 365 days.</summary>
    public const long UnitsPerCent = 3_650_000;

    /// <summary>One day's interest on a balance, in units.</summary>
    public static long Accrue(long balanceCents, int rateBp) => balanceCents * rateBp;

    /// <summary>The cents that accrued units come to, rounded half away from zero.</summary>
    public static long Interest(long units) => Portion(units, 1, UnitsPerCent);

    /// <summary>cents × numerator ÷ denominator, rounded half away from zero. The denominator is positive.</summary>
    public static long Portion(long cents, long numerator, long denominator)
    {
        // Nearly always the product is within 64 bits, which are many times quicker to divide.
        if (Math.BigMul(cents, numerator, out var product) == product >> 63)
        {
            var (whole, rest) = Math.DivRem(product, denominator);
            return (ulong)Math.Abs(rest) * 2 >= (ulong)denominator ? whole + Math.Sign(rest) : whole;
        }

        var (quotient, remainder) = Int128.DivRem((Int128)cents * numerator, denominator);
        if (Int128.Abs(remainder) * 2 >= denominator) quotient += Int128.Sign(remainder);
        return checked((long)quotient);
    }

    /// <summary>
    /// The smallest level repayment that clears a debt in the repayments left, rounded up to a cent. With none left, all of it.
    /// </summary>
    public static long Repayment(long owedCents, int rateBp, int perYear, int repaymentsLeft)
    {
        if (owedCents <= 0) return 0;
        if (repaymentsLeft <= 0) return owedCents;
        if (rateBp <= 0 || perYear <= 0) return (owedCents - 1) / repaymentsLeft + 1;

        // The only decimals in the engine. The power is of a number below one, so it can reach zero but never overflow.
        var rate = rateBp / (10_000m * perYear);
        var discount = Power(1 / (1 + rate), repaymentsLeft);
        var exact = owedCents * rate / (1 - discount);

        // Rounding off the last places first: an exact number of cents must not go up a cent for an error in the 20th place.
        return (long)decimal.Ceiling(decimal.Round(exact, 8));
    }

    /// <summary>A month's growth at a nominal yearly rate, rounded half away from zero.</summary>
    public static long GrowMonth(long cents, int yearlyRateBp) => Portion(cents, yearlyRateBp, 120_000);

    /// <summary>A yearly amount that goes out, a week: a part of a cent counts as one, as budgets do.</summary>
    internal static long Weekly(long yearlyCents) => (yearlyCents + 51) / 52;

    /// <summary>An amount after a year's rise, the rise rounded half away from zero.</summary>
    public static long Index(long cents, int rateBp) => cents + Portion(cents, rateBp, 10_000);

    private static decimal Power(decimal value, int exponent)
    {
        var result = 1m;
        for (; exponent > 0; exponent >>= 1)
        {
            if ((exponent & 1) == 1) result *= value;
            value *= value;
        }

        return result;
    }
}
