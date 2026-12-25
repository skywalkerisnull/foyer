namespace Prospera.Forecasting;

/// <summary>
/// Every tax and super rate the engine knows. They come from the forecast design, never from memory: change one
/// there and here together, with its source.
/// </summary>
public static class TaxTables
{
    private const string Ato = "https://www.ato.gov.au/";
    private const string ResidentRates = Ato + "tax-rates-and-codes/tax-rates-australian-residents";
    private const string Contributions = Ato + "individuals-and-families/super-for-individuals-and-families/super/growing-and-keeping-track-of-your-super/caps-limits-and-tax-on-super-contributions/";
    private const string LevyReduction = Ato + "individuals-and-families/medicare-and-private-health-insurance/medicare-levy/medicare-levy-reduction/medicare-levy-reduction-for-low-income-earners";

    // The Acts as in force on 1 July 2026, and the Assessment Act as on 27 August 2026.
    private static readonly Law Levy = new("Medicare Levy Act 1986", "",
        "https://www.legislation.gov.au/C2004A03351/2026-07-01/2026-07-01/text/original/epub/OEBPS/document_1/document_1.html");
    private static readonly Law Rates1986 = new("Income Tax Rates Act 1986", "",
        "https://www.legislation.gov.au/C2004A03348/2026-07-01/2026-07-01/text/original/epub/OEBPS/document_1/document_1.html");
    private static readonly Law Guarantee = new("Superannuation Guarantee (Administration) Act 1992", "",
        "https://www.legislation.gov.au/C2004A04402/2026-07-01/2026-07-01/text/original/epub/OEBPS/document_1/document_1.html");
    private static readonly Law Assessment1997 = new("Income Tax Assessment Act 1997", "",
        "https://www.legislation.gov.au/C2004A05138/2026-08-27/2026-08-27/text/original/epub/OEBPS/document_2/document_2.html");

    // The same Act, whose first sections are in another file.
    private static readonly Law Assessment1997Start = Assessment1997 with { Url = Assessment1997.Url.Replace("document_2", "document_1", StringComparison.Ordinal) };

    private static readonly DateOnly Checked = new(2026, 12, 25);

    private static readonly TaxYearTable To2027 = new(2027,
        Resident: Read<IReadOnlyList<Bracket>>([new(0, 0), new(18_200_00, 150), new(45_000_00, 300), new(135_000_00, 370), new(190_000_00, 450)],
            ResidentRates, Rates1986, "section 3 and Schedule 7, Part I, clause 1"),
        MedicareBp: Read(200, ResidentRates, Levy, "section 6(1)"),
        MedicareSingle: Read((28_011_00L, 35_013_00L), LevyReduction, Levy, "section 3(1)"),
        MedicareShadeInBp: Read(1000, LevyReduction, Levy, "section 7(2)"),
        Offset: Read(new LowIncomeOffset([new(0, 700_00, 0), new(37_500_00, 700_00, 50), new(45_000_00, 325_00, 15), new(66_667_00, 0, 0)]),
            Ato + "individuals-and-families/income-deductions-offsets-and-records/tax-offsets/low-income-tax-offset", Assessment1997, "sections 61-110 and 61-115"),
        SuperGuaranteeBp: Read(1200, Ato + "tax-rates-and-codes/key-superannuation-rates-and-thresholds/super-guarantee", Guarantee, "section 17A(2)"),
        // The Act indexes the cap without stating it, and works the base out from it (section 10A(5)), so neither was read there.
        MaximumContributionBaseCents: Seen(270_830_00L, Ato + "businesses-and-organisations/super-for-employers/paying-super-on-payday/what-payments-are-qualifying-earnings/maximum-contributions-base"),
        ConcessionalCapCents: Seen(32_500_00L, Contributions + "concessional-contributions-cap"),
        ContributionsTaxBp: Read(1500, Contributions + "understanding-concessional-and-non-concessional-contributions",
            Rates1986, "section 26(1)(a), on contributions that are income under section 295-160 of the Income Tax Assessment Act 1997"),
        Assumed: false,
        StandardDeductionCents: Read(1_000_00L, Ato + "individuals-and-families/income-deductions-offsets-and-records/deductions-you-can-claim/work-related-deductions/standard-deduction-for-work-related-expenses",
            Assessment1997Start, "section 25-130, from 2026–27 by Act No. 49 of 2026, Schedule 4, item 17"));

    // Confirmed where the Act's own text covers this year. The rest is 2026–27's, so the year as a whole is assumed.
    private static readonly TaxYearTable To2028 = new(2028,
        Resident: Read<IReadOnlyList<Bracket>>([new(0, 0), new(18_200_00, 140), .. To2027.Resident.Value.Skip(2)],
            Ato + "about-ato/new-legislation/in-detail/individuals/personal-income-tax-new-tax-cuts-for-every-australian-taxpayer", Rates1986, "section 3 and Schedule 7, Part I, clause 1"),
        MedicareBp: Carried(To2027.MedicareBp),
        MedicareSingle: Carried(To2027.MedicareSingle),
        MedicareShadeInBp: Carried(To2027.MedicareShadeInBp),
        // For 2020–21 "or a later income year".
        Offset: To2027.Offset,
        SuperGuaranteeBp: Carried(To2027.SuperGuaranteeBp),
        MaximumContributionBaseCents: Carried(To2027.MaximumContributionBaseCents),
        ConcessionalCapCents: Carried(To2027.ConcessionalCapCents),
        ContributionsTaxBp: Carried(To2027.ContributionsTaxBp),
        Assumed: true,
        Working: Read(new WorkingOffset(18_200_00, 250_00), Ato + "about-ato/new-legislation/in-detail/individuals/working-australians-tax-offset",
            Assessment1997, "sections 61-155, 61-160 and 63-10(1), from 2027–28 by Act No. 49 of 2026, Schedule 3, item 4"),
        // For 2026–27 "and later income years".
        StandardDeductionCents: To2027.StandardDeductionCents);

    /// <summary>The years there are figures for, in order.</summary>
    public static readonly IReadOnlyList<TaxYearTable> Published = [To2027, To2028];

    /// <summary>
    /// The figures for the financial year a date falls in. A year without its own uses the nearest one's, whose
    /// <see cref="TaxYearTable.EndsIn"/> it keeps, as an assumption.
    /// </summary>
    public static TaxYearTable For(DateOnly date)
    {
        var year = YearEndingFor(date);
        return Published.FirstOrDefault(t => t.EndsIn == year)
            ?? (year < Published[0].EndsIn ? Published[0] : Published[^1]) with { Assumed = true };
    }

    /// <summary>The year the date's financial year ends in: 30 June 2027 is in 2027, and 1 July 2027 in 2028.</summary>
    public static int YearEndingFor(DateOnly date) => date.Month >= 7 ? date.Year + 1 : date.Year;

    private static Sourced<T> Read<T>(T value, string url, Law act, string section) => new(value, url, Checked, Standing.Confirmed, act with { Section = section });

    private static Sourced<T> Seen<T>(T value, string url) => new(value, url, Checked, Standing.SeenInExtract);

    // The Act that was read is the one in force in 2026–27, so it says nothing for sure about a later year.
    private static Sourced<T> Carried<T>(Sourced<T> figure) => figure with { Standing = Standing.CarriedForward, Law = null };
}
