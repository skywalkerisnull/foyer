namespace Prospera.Server.Holdings;

/// <summary>
/// The sums of units, prices and cents. All of it is whole numbers, worked out in 128 bits with overflow checked, and rounded once at the end.
/// </summary>
internal static class Whole
{
    /// <summary>One unit, in the hundred-millionths that units are kept in.</summary>
    public const long Unit = 100_000_000;
    /// <summary>One dollar, in the millionths that a price is kept in.</summary>
    public const long Dollar = 1_000_000;
    /// <summary>A hundred million units: far more than a household has.</summary>
    public const long MostUnits = 100_000_000 * Unit;
    /// <summary>A million dollars for one unit.</summary>
    public const long MostPrice = 1_000_000 * Dollar;

    /// <summary>Hundred-millionths of a unit times millionths of a dollar, for each cent.</summary>
    private const long PerCent = 1_000_000_000_000;

    /// <summary>To the nearest whole number, halves away from zero.</summary>
    public static long Divide(Int128 amount, Int128 by)
    {
        if (by <= 0) throw new ArgumentOutOfRangeException(nameof(by));
        checked
        {
            var (whole, left) = Int128.DivRem(amount, by);
            if (Int128.Abs(left) >= by - Int128.Abs(left)) whole += Int128.Sign(amount);
            return (long)whole;
        }
    }

    /// <summary>What units come to at a price that <paramref name="since"/> splits have changed, to the cent.</summary>
    public static long Worth(long unitsE8, long priceMicros, Ratio since) =>
        Divide(checked((Int128)unitsE8 * priceMicros * since.Old), checked(PerCent * since.New));

    public static long Worth(long unitsE8, long priceMicros) => Worth(unitsE8, priceMicros, Ratio.One);

    /// <summary>The price of one unit, when some cost this much. For showing, and for a day without another price: money is never worked back from it.</summary>
    public static long Price(long cents, long unitsE8) => Divide((Int128)cents * PerCent, unitsE8);

    /// <summary>A part of an amount, as units out of all the units: all of it for all of them.</summary>
    public static long Part(long cents, long unitsE8, long allE8) => Divide((Int128)cents * unitsE8, allE8);
}

/// <summary>New units for old, in lowest terms.</summary>
internal readonly record struct Ratio(Int128 New, Int128 Old)
{
    public static Ratio One => new(1, 1);

    public Ratio Then(int newUnits, int oldUnits)
    {
        var (up, down) = checked((New * newUnits, Old * oldUnits));
        var (a, b) = (up, down);
        while (b != 0) (a, b) = (b, a % b);
        return new(up / a, down / a);
    }
}
