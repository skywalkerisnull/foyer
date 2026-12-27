namespace Prospera.Forecasting;

public enum TaxLineKind { Pay, SalarySacrifice, NetRent, RentalLossCarried, Interest, Dividends, OtherDeduction, OtherIncome, StandardDeduction }

/// <summary>One amount in a person's taxable income. It is signed: what reduces the income is negative.</summary>
public sealed record TaxLine(TaxLineKind Kind, long Cents, string Label, Guid? SourceId);

/// <summary>One part of the tax. An offset is negative.</summary>
public sealed record TaxComponent(string Name, long Cents);

/// <summary>A person's tax for a year. The components add up to what is payable.</summary>
/// <param name="Lines">The lines given, and the standard deduction when it adds to them. They add up to the taxable income, unless that would be below zero.</param>
public sealed record TaxAssessment(long TaxableCents, IReadOnlyList<TaxComponent> Components, long PayableCents, IReadOnlyList<TaxLine> Lines);

/// <summary>Works out a resident's income tax and Medicare levy.</summary>
public static class TaxCalculator
{
    public const string IncomeTax = "Tax on income";
    public const string LowIncomeOffset = "Low income tax offset";
    public const string WorkingOffset = "Working Australians tax offset";
    public const string MedicareLevy = "Medicare levy";
    public const string StandardDeduction = "Standard deduction for work expenses";

    /// <param name="lines">What the year held, without the standard deduction, which is worked out here.</param>
    public static TaxAssessment Assess(IReadOnlyList<TaxLine> lines, TaxYearTable table)
    {
        if (table.StandardDeductionCents is { } standard && Standard(lines, standard.Value) is > 0 and var added)
            lines = [.. lines, new(TaxLineKind.StandardDeduction, -added, StandardDeduction, null)];

        var taxable = Math.Max(0, lines.Sum(l => l.Cents));
        var tax = OnIncome(taxable, table.Resident.Value);
        var components = new List<TaxComponent> { new(IncomeTax, tax) };

        // An offset can only use up the tax on income that is left: it is never refunded, and never reduces the levy.
        var left = tax;
        if (table.Working is { } working) Use(WorkingOffset, Working(lines, working.Value, table));
        Use(LowIncomeOffset, table.Offset.Value.At(taxable));

        var levy = Levy(taxable, table);
        components.Add(new(MedicareLevy, levy));
        return new(taxable, components, left + levy, lines);

        void Use(string name, long offset)
        {
            var used = Math.Min(left, offset);
            left -= used;
            components.Add(new(name, -used));
        }
    }

    /// <summary>
    /// What the standard deduction adds: up to the maximum, or the year's pay less what is sacrificed when that is less, reduced
    /// by the deductions claimed. All of those are taken to be for work, so the larger of the two counts, never both.
    /// </summary>
    private static long Standard(IReadOnlyList<TaxLine> lines, long maximum)
    {
        var pay = lines.Where(l => l.Kind is TaxLineKind.Pay or TaxLineKind.SalarySacrifice).Sum(l => l.Cents);
        var claimed = -lines.Where(l => l.Kind is TaxLineKind.OtherDeduction).Sum(l => l.Cents);
        return Math.Min(maximum, Math.Max(0, pay)) - claimed;
    }

    /// <summary>
    /// The offset for income from work: pay less what is sacrificed and the standard and other deductions, all taken to be for work.
    /// Other income isn't counted, because the plan doesn't say whether it was worked for.
    /// </summary>
    private static long Working(IReadOnlyList<TaxLine> lines, Forecasting.WorkingOffset offset, TaxYearTable table)
    {
        var labour = lines.Where(l => l.Kind is TaxLineKind.Pay or TaxLineKind.SalarySacrifice or TaxLineKind.OtherDeduction or TaxLineKind.StandardDeduction).Sum(l => l.Cents);
        return labour > offset.IncomeOverCents ? Math.Min(offset.MaximumCents, OnIncome(labour, table.Resident.Value)) : 0;
    }

    private static long OnIncome(long taxable, IReadOnlyList<Bracket> brackets)
    {
        var tax = 0L;
        for (var i = 0; i < brackets.Count && taxable > brackets[i].OverCents; i++)
        {
            var top = i + 1 < brackets.Count ? Math.Min(taxable, brackets[i + 1].OverCents) : taxable;
            tax += Rates.Portion(top - brackets[i].OverCents, brackets[i].RateTenthsOfPercent, 1000);
        }

        return tax;
    }

    private static long Levy(long taxable, TaxYearTable table)
    {
        var (lower, upper) = table.MedicareSingle.Value;
        if (taxable <= lower) return 0;
        return taxable <= upper
            ? Rates.Portion(taxable - lower, table.MedicareShadeInBp.Value, 10_000)
            : Rates.Portion(taxable, table.MedicareBp.Value, 10_000);
    }
}
