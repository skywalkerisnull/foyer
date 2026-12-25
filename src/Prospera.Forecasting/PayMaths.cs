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

    /// <summary>One pay, from the yearly figures in force that day. The share of pay, for leave or part-time, scales all of it.</summary>
    internal static Payslip Slip(Pay pay, long grossYearlyCents, long? netPerPayCents, TaxYearTable table)
    {
        var perYear = pay.Schedule.PerYear;
        var gross = Scaled(GrossPerPay(grossYearlyCents, perYear));
        var sacrifice = Math.Min(gross, Scaled(pay.SacrificePerPayCents));
        var net = Scaled(netPerPayCents ?? EstimatedNet(grossYearlyCents, perYear, pay.SacrificePerPayCents, table));
        return new(gross, sacrifice, net, Math.Max(0, gross - sacrifice - net));

        long Scaled(long cents) => Rates.Portion(cents, pay.PercentOfPayBp, 10_000);
    }
}

internal sealed record Payslip(long GrossCents, long SacrificeCents, long NetCents, long WithheldCents);
