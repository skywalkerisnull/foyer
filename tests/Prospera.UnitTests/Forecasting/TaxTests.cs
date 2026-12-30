using Prospera.Forecasting;

namespace Prospera.UnitTests.Forecasting;

// Expected values come from docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py, never from the engine.
public class TaxTests
{
    private static readonly TaxYearTable To2027 = TaxTables.For(new(2026, 7, 1));
    private static readonly TaxYearTable To2028 = TaxTables.For(new(2027, 7, 1));

    private static TaxAssessment Assess(TaxYearTable table, params (TaxLineKind Kind, long Cents)[] lines) =>
        TaxCalculator.Assess([.. lines.Select(l => new TaxLine(l.Kind, l.Cents, "", null))], table);

    private static long Component(TaxAssessment assessment, string name) => assessment.Components.Single(c => c.Name == name).Cents;

    [Theory]
    [InlineData(1820000, 0, 70000, 0, 0)]
    [InlineData(3000000, 177000, 70000, 19890, 126890)]
    [InlineData(4000000, 327000, 57500, 80000, 349500)]
    [InlineData(4500000, 402000, 32500, 90000, 459500)]
    [InlineData(9200000, 1812000, 0, 184000, 1996000)]
    [InlineData(11800000, 2592000, 0, 236000, 2828000)]
    [InlineData(13500000, 3102000, 0, 270000, 3372000)]
    [InlineData(20000000, 5587000, 0, 400000, 5987000)]
    public void Tax_for_2026_27(long taxable, long onIncome, long offset, long medicare, long payable)
    {
        // Interest, which the standard deduction doesn't touch.
        var assessment = Assess(To2027, (TaxLineKind.Interest, taxable));

        Assert.Equal((taxable, payable), (assessment.TaxableCents, assessment.PayableCents));
        Assert.Equal(onIncome, Component(assessment, TaxCalculator.IncomeTax));
        Assert.Equal(medicare, Component(assessment, TaxCalculator.MedicareLevy));
        Assert.Equal(offset, To2027.Offset.Value.At(taxable));
        // Only as much of the offset as there is tax: it never makes tax negative.
        Assert.Equal(-Math.Min(offset, onIncome), Component(assessment, TaxCalculator.LowIncomeOffset));
        Assert.Equal(payable, assessment.Components.Sum(c => c.Cents));
    }

    [Theory]
    [InlineData(11800000, -707313, 2569660)]
    [InlineData(9200000, -707312, 1737660)]
    public void A_rental_loss_reduces_tax(long pay, long netRent, long payable) =>
        Assert.Equal(payable, Assess(To2027, (TaxLineKind.Pay, pay), (TaxLineKind.NetRent, netRent)).PayableCents);

    [Fact]
    public void Lines_of_every_kind_add_up_by_their_signs() =>
        Assert.Equal(5_000_00 - 200_00 - 30_00 + 4_00 + 5_00 - 1_200_00 + 7_00, Assess(To2027,
            (TaxLineKind.Pay, 5_000_00), (TaxLineKind.SalarySacrifice, -200_00), (TaxLineKind.NetRent, -30_00), (TaxLineKind.Interest, 4_00),
            (TaxLineKind.Dividends, 5_00), (TaxLineKind.OtherDeduction, -1_200_00), (TaxLineKind.OtherIncome, 7_00)).TaxableCents);

    [Fact]
    public void Income_below_zero_is_taxed_as_none()
    {
        var assessment = Assess(To2027, (TaxLineKind.Pay, 100), (TaxLineKind.NetRent, -500));
        Assert.Equal((0L, 0L), (assessment.TaxableCents, assessment.PayableCents));
        Assert.Equal((0L, 0L), (Assess(To2027).TaxableCents, Assess(To2027).PayableCents));
    }

    [Fact]
    public void The_next_year_differs_only_in_its_first_rate_the_working_offset_and_being_assumed()
    {
        Assert.False(To2027.Assumed);
        Assert.Null(To2027.Working);
        Assert.True(To2028.Assumed);
        Assert.Equal(To2027.Resident.Value.Select(b => b.OverCents == 1820000 ? b with { RateTenthsOfPercent = 140 } : b), To2028.Resident.Value);
        Assert.Equal(
            (To2027.MedicareBp.Value, To2027.MedicareSingle.Value, To2027.MedicareShadeInBp.Value, To2027.Offset.Value, To2027.SuperGuaranteeBp.Value,
                To2027.MaximumContributionBaseCents.Value, To2027.ConcessionalCapCents.Value, (To2027.ContributionsTaxBp.Value, To2027.StandardDeductionCents)),
            (To2028.MedicareBp.Value, To2028.MedicareSingle.Value, To2028.MedicareShadeInBp.Value, To2028.Offset.Value, To2028.SuperGuaranteeBp.Value,
                To2028.MaximumContributionBaseCents.Value, To2028.ConcessionalCapCents.Value, (To2028.ContributionsTaxBp.Value, To2028.StandardDeductionCents)));
        Assert.Equal(375200, Component(Assess(To2028, (TaxLineKind.Interest, 4500000)), TaxCalculator.IncomeTax));
    }

    // Section X: pay, then the other lines; what is used of each offset; what is payable.
    [Theory]
    [InlineData(11800000, 0, 0, 0, 2535200, 25000, 0, 2744200)]
    [InlineData(0, 0, 4000000, 0, 305200, 0, 57500, 327700)]           // interest is not income from work
    [InlineData(1920000, 0, 0, 0, 0, 0, 0, 0)]                         // the threshold itself, once deducted, doesn't pass it
    [InlineData(2000000, 0, 0, 0, 11200, 11200, 0, 0)]                 // no more than the tax on that income
    [InlineData(2000000, 0, 1100000, 0, 165200, 11200, 70000, 103890)]
    [InlineData(3000000, -1100000, 0, 0, 0, 0, 0, 0)]                  // what is sacrificed isn't counted
    [InlineData(2100000, 0, 0, -150000, 4200, 4200, 0, 0)]             // used first, and the rest is not refunded
    [InlineData(4600000, 0, 0, 0, 375200, 25000, 32500, 407700)]
    public void Working_Australians_offset_from_2027_28(long pay, long sacrificed, long interest, long rent, long onIncome, long working, long low, long payable)
    {
        var assessment = Assess(To2028, (TaxLineKind.Pay, pay), (TaxLineKind.SalarySacrifice, sacrificed), (TaxLineKind.Interest, interest), (TaxLineKind.NetRent, rent));

        Assert.Equal((onIncome, -working, -low), (Component(assessment, TaxCalculator.IncomeTax), Component(assessment, TaxCalculator.WorkingOffset), Component(assessment, TaxCalculator.LowIncomeOffset)));
        Assert.Equal((payable, payable), (assessment.PayableCents, assessment.Components.Sum(c => c.Cents)));
        // The one used first is listed first.
        Assert.Equal([TaxCalculator.IncomeTax, TaxCalculator.WorkingOffset, TaxCalculator.LowIncomeOffset, TaxCalculator.MedicareLevy], assessment.Components.Select(c => c.Name));
    }

    // Section Z: pay, sacrificed, claimed, interest; what the deduction adds; what is taxable and payable.
    [Theory]
    [InlineData(11800000, 0, 0, 0, 100000, 11700000, 2796000)]
    [InlineData(11800000, 0, 40000, 0, 60000, 11700000, 2796000)]     // the larger of the two, never both
    [InlineData(11800000, 0, 150000, 0, 0, 11650000, 2780000)]
    [InlineData(0, 0, 0, 4000000, 0, 4000000, 349500)]                // only for income from work
    [InlineData(60000, 0, 0, 4000000, 60000, 4000000, 349500)]        // and no more than it
    [InlineData(80000, -30000, 0, 4000000, 50000, 4000000, 349500)]
    [InlineData(60000, 0, 70000, 4000000, 0, 3990000, 347300)]
    public void Standard_deduction_for_work_expenses(long pay, long sacrificed, long claimed, long interest, long added, long taxable, long payable)
    {
        var assessment = Assess(To2027, (TaxLineKind.Pay, pay), (TaxLineKind.SalarySacrifice, sacrificed), (TaxLineKind.OtherDeduction, -claimed), (TaxLineKind.Interest, interest));

        Assert.Equal((taxable, payable), (assessment.TaxableCents, assessment.PayableCents));
        Assert.Equal(added == 0 ? [] : [-added], assessment.Lines.Where(l => l.Kind == TaxLineKind.StandardDeduction).Select(l => l.Cents));
        Assert.Equal((4 + (added == 0 ? 0 : 1), taxable), (assessment.Lines.Count, assessment.Lines.Sum(l => l.Cents)));
    }

    [Fact]
    public void Tax_taken_from_pay_leaves_what_is_claimed_in_the_return()
    {
        // Section Y.
        Assert.Equal(3185200, Assess(To2028.ForWithholding(), (TaxLineKind.Pay, 13000000)).PayableCents);
        // "Estimated pay after tax": the year's tax on $118,000 without the deduction.
        Assert.Equal(2828000, Assess(To2027.ForWithholding(), (TaxLineKind.Pay, 11800000)).PayableCents);
    }

    [Fact]
    public void Super_figures_are_the_designs()
    {
        Assert.Equal((1200, 27083000L, 3250000L, 1500),
            (To2027.SuperGuaranteeBp.Value, To2027.MaximumContributionBaseCents.Value, To2027.ConcessionalCapCents.Value, To2027.ContributionsTaxBp.Value));
    }

    [Fact]
    public void A_year_without_figures_uses_the_nearest_ones()
    {
        Assert.Equal(TaxTables.Published[^1] with { Assumed = true }, TaxTables.For(new(2031, 3, 1)));
        Assert.NotNull(TaxTables.For(new(2031, 3, 1)).Working);
        Assert.Equal(TaxTables.Published[0] with { Assumed = true }, TaxTables.For(new(2026, 6, 30)));
        Assert.Equal(TaxTables.Published[0], TaxTables.For(new(2027, 6, 30)));
    }

    [Fact]
    public void A_financial_year_ends_on_30_June()
    {
        Assert.Equal(2027, TaxTables.YearEndingFor(new(2027, 6, 30)));
        Assert.Equal(2028, TaxTables.YearEndingFor(new(2027, 7, 1)));
    }

    [Fact]
    public void Every_figure_has_a_source_on_ato_gov_au()
    {
        foreach (var table in TaxTables.Published)
        {
            (string Url, DateOnly CheckedOn, Standing Standing, Law? Law)[] sources =
            [
                Of(table.Resident), Of(table.MedicareBp), Of(table.MedicareSingle), Of(table.MedicareShadeInBp), Of(table.Offset),
                Of(table.SuperGuaranteeBp), Of(table.MaximumContributionBaseCents), Of(table.ConcessionalCapCents), Of(table.ContributionsTaxBp), Of(table.StandardDeductionCents!), .. table.Working is { } working ? [Of(working)] : Array.Empty<(string, DateOnly, Standing, Law?)>(),
            ];
            Assert.All(sources, s =>
            {
                Assert.StartsWith("https://www.ato.gov.au/", s.Url, StringComparison.Ordinal);
                Assert.Equal(new DateOnly(2026, 12, 25), s.CheckedOn);
                // Only what was read in an Act is confirmed, and it says where.
                Assert.Equal(s.Standing == Standing.Confirmed, s.Law is not null);
                Assert.True(s.Law is null || (s.Law.Section.Length > 0 && s.Law.Url.StartsWith("https://www.legislation.gov.au/", StringComparison.Ordinal)));
            });
        }

        // The Acts don't state the cap for a year, or so the base worked out from it.
        Assert.Equal((Standing.SeenInExtract, Standing.SeenInExtract), (To2027.ConcessionalCapCents.Standing, To2027.MaximumContributionBaseCents.Standing));
        Assert.Equal((Standing.Confirmed, Standing.Confirmed, Standing.Confirmed), (To2028.Resident.Standing, To2028.Offset.Standing, To2028.Working!.Standing));
        Assert.Equal((Standing.CarriedForward, Standing.CarriedForward), (To2028.MedicareSingle.Standing, To2028.ConcessionalCapCents.Standing));

        static (string, DateOnly, Standing, Law?) Of<T>(Sourced<T> figure) => (figure.SourceUrl, figure.CheckedOn, figure.Standing, figure.Law);
    }
}
