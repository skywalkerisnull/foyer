namespace Prospera.Forecasting;

public static class PayMaths
{
    /// <summary>A pay before tax. Something paid once is paid whole.</summary>
    public static long GrossPerPay(long grossYearlyCents, int perYear) => Rates.Portion(grossYearlyCents, 1, Math.Max(1, perYear));

    /// <summary>A pay after tax when no payslip gives it: the year's tax on the salary, less what is sacrificed, spread evenly over the pays.</summary>
    public static long EstimatedNet(long grossYearlyCents, int perYear, long sacrificePerPay, TaxYearTable table)
    {
        var pays = Math.Max(1, perYear);
        var taxable = new TaxLine(TaxLineKind.Pay, grossYearlyCents - sacrificePerPay * pays, "", null);
        var tax = Rates.Portion(TaxCalculator.Assess([taxable], table.ForWithholding()).PayableCents, 1, pays);
        return Math.Max(0, GrossPerPay(grossYearlyCents, perYear) - sacrificePerPay - tax);
    }

    /// <summary>A pay that comes once, such as a bonus, after the tax it adds to a year of the person's other pay.</summary>
    /// <param name="besides">What their other pays come to in a year before tax, less what is sacrificed.</param>
    public static long EstimatedNetOnce(long grossCents, long sacrifice, long besides, TaxYearTable table)
    {
        return Math.Max(0, grossCents - sacrifice - (Tax(besides + grossCents - sacrifice) - Tax(besides)));

        long Tax(long taxable) => TaxCalculator.Assess([new TaxLine(TaxLineKind.Pay, taxable, "", null)], table.ForWithholding()).PayableCents;
    }

    /// <summary>
    /// One pay, from the yearly figures in force that day. The share of pay, for leave or part-time, scales the salary and what is
    /// sacrificed, and the tax is worked out again: less pay is taxed at lower rates. What a payslip took beyond the
    /// estimate at full pay, or short of it, is scaled too.
    /// </summary>
    /// <param name="besides">For a pay that comes once: what the person's other pays come to in a year.</param>
    internal static Payslip Slip(Pay pay, long grossYearlyCents, long? netPerPayCents, TaxYearTable table, long besides = 0)
    {
        var perYear = pay.Schedule.PerYear;
        var gross = Scaled(GrossPerPay(grossYearlyCents, perYear));
        var sacrifice = Math.Min(gross, Scaled(pay.SacrificePerPayCents));
        var net = Net();
        return new(gross, sacrifice, net, Math.Max(0, gross - sacrifice - net));

        long Net()
        {
            if (pay.PercentOfPayBp == 10_000 && netPerPayCents is { } whole) return whole;
            var estimate = Estimate(Scaled(grossYearlyCents), sacrifice);
            return netPerPayCents is { } atFull ? Math.Clamp(estimate + Scaled(atFull - Estimate(grossYearlyCents, pay.SacrificePerPayCents)), 0, gross - sacrifice) : estimate;
        }

        long Estimate(long yearly, long sacrificed) => perYear == 0 ? EstimatedNetOnce(yearly, sacrificed, besides, table) : EstimatedNet(yearly, perYear, sacrificed, table);

        long Scaled(long cents) => Rates.Portion(cents, pay.PercentOfPayBp, 10_000);
    }
}

internal sealed record Payslip(long GrossCents, long SacrificeCents, long NetCents, long WithheldCents);
