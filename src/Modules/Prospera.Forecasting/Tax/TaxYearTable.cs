namespace Prospera.Forecasting;

/// <summary>How sure a published figure is.</summary>
public enum Standing
{
    /// <summary>Read in the Act that applies to the year, or on the ATO page itself.</summary>
    Confirmed,

    /// <summary>Read in a search engine's extract of the ATO page.</summary>
    SeenInExtract,

    /// <summary>An earlier year's figure, used because this year's is not published or was not found.</summary>
    CarriedForward,

    /// <summary>Not found in the source.</summary>
    NotVerified,
}

/// <summary>The provision a figure was read in.</summary>
public sealed record Law(string Act, string Section, string Url);

/// <summary>A figure with the ATO page it is on, when it was looked up, and how sure it is.</summary>
/// <param name="Law">The provision it was read in, which is what confirms it; null when it wasn't read in one.</param>
public sealed record Sourced<T>(T Value, string SourceUrl, DateOnly CheckedOn, Standing Standing, Law? Law = null);

/// <summary>The rate on income over an amount, up to the next bracket's.</summary>
public sealed record Bracket(long OverCents, int RateTenthsOfPercent);

/// <summary>The offset for income over an amount, less a part of the income over it.</summary>
public sealed record OffsetBand(long OverCents, long OffsetCents, int LessTenthsOfPercent);

/// <summary>The low income tax offset, in bands of taxable income.</summary>
public sealed record LowIncomeOffset(IReadOnlyList<OffsetBand> Bands)
{
    /// <summary>The offset at a taxable income, before it is limited to the tax there is.</summary>
    public long At(long taxableCents)
    {
        var band = Bands.LastOrDefault(b => taxableCents > b.OverCents) ?? Bands[0];
        return Math.Max(0, band.OffsetCents - Rates.Portion(Math.Max(0, taxableCents - band.OverCents), band.LessTenthsOfPercent, 1000));
    }
}

/// <summary>
/// The working Australians tax offset: none until income from work passes an amount, then the tax on that income alone, up to
/// a maximum.
/// </summary>
public sealed record WorkingOffset(long IncomeOverCents, long MaximumCents);

/// <summary>The tax and super figures of one financial year.</summary>
/// <param name="EndsIn">The year it ends in: 2027 is 1 July 2026 to 30 June 2027.</param>
/// <param name="Assumed">Whether it stands in for figures that are not published.</param>
/// <param name="Working">Null for a year before it began.</param>
/// <param name="StandardDeductionCents">The most the standard deduction for work-related expenses can be. Null when there is none.</param>
public sealed record TaxYearTable(int EndsIn, Sourced<IReadOnlyList<Bracket>> Resident, Sourced<int> MedicareBp,
    Sourced<(long LowerCents, long UpperCents)> MedicareSingle, Sourced<int> MedicareShadeInBp, Sourced<LowIncomeOffset> Offset,
    Sourced<int> SuperGuaranteeBp, Sourced<long> MaximumContributionBaseCents, Sourced<long> ConcessionalCapCents,
    Sourced<int> ContributionsTaxBp, bool Assumed, Sourced<WorkingOffset>? Working = null,
    Sourced<long>? StandardDeductionCents = null)
{
    /// <summary>
    /// The table to estimate the tax taken from pay with. The working Australians tax offset and the standard deduction are
    /// left out: they are claimed in the return, so they only count when the year is settled.
    /// </summary>
    public TaxYearTable ForWithholding() => this with { Working = null, StandardDeductionCents = null };
}
