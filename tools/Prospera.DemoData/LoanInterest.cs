namespace Prospera.DemoData;

/// <summary>A yearly rate in hundredths of a percent, from a date.</summary>
internal sealed record RateStep(DateOnly From, int BasisPoints);

/// <summary>What a loan was agreed to: its rates, when it ends, and until when only interest is paid.</summary>
internal sealed record LoanTerms(IReadOnlyList<RateStep> Rates, DateOnly TermEnds, DateOnly? InterestOnlyUntil = null)
{
    /// <summary>What the savings account pays.</summary>
    public const int SavingsBasisPoints = 460;

    // The household's loans, from the first of the month its history starts on. A forecast carries on with the same terms.
    public static LoanTerms Home(DateOnly start) => new([new(start, 609), new(start.AddMonths(9), 584)], start.AddYears(27));
    public static LoanTerms Unit(DateOnly start) => new([new(start, 640), new(start.AddMonths(9), 615)], start.AddMonths(28 * 12 + 1), start.AddMonths(37));
    public static LoanTerms Car(DateOnly start) => new([new(start, 749)], start.AddYears(4));

    public int RateOn(DateOnly date) => Rates.Last(r => r.From <= date).BasisPoints;
}

/// <summary>
/// Interest by the forecast design's rule, written here on its own: at each day's close, balance times basis points is added
/// up; on the charge day the sum is divided by 10,000 x 365 and rounded half away from zero.
/// </summary>
internal sealed class InterestMeter
{
    public const long UnitsPerCent = 3_650_000;

    private long units;

    public void AccrueDay(long balanceCents, int basisPoints) => units = checked(units + Math.Max(0, balanceCents) * basisPoints);

    public long Charge()
    {
        var cents = (units + UnitsPerCent / 2) / UnitsPerCent;
        units = 0;
        return cents;
    }

    /// <summary>The smallest monthly repayment that clears a loan in the months left, rounded up to a cent.</summary>
    public static long MinimumRepayment(long owedCents, int basisPoints, int monthsLeft)
    {
        var rate = basisPoints / 10_000.0 / 12;
        return (long)Math.Ceiling(owedCents * rate / (1 - Math.Pow(1 + rate, -monthsLeft)));
    }
}
