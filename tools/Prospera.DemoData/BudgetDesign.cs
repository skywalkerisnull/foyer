using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>When something recurs: from a date it was due on, so any later period can be worked out.</summary>
internal sealed record Schedule(Frequency Frequency, DateOnly Anchor)
{
    /// <summary>The dates it is due from one day to another, both included, before the anchor too.</summary>
    public IEnumerable<DateOnly> Between(DateOnly from, DateOnly to)
    {
        if (Frequency is Frequency.Weekly or Frequency.Fortnightly or Frequency.FourWeekly)
        {
            var step = Frequency switch { Frequency.Weekly => 7, Frequency.Fortnightly => 14, _ => 28 };
            var first = from.DayNumber + ((Anchor.DayNumber - from.DayNumber) % step + step) % step;
            for (var day = first; day <= to.DayNumber; day += step) yield return DateOnly.FromDayNumber(day);
            yield break;
        }

        var months = Frequency switch { Frequency.Monthly => 1, Frequency.Quarterly => 3, Frequency.HalfYearly => 6, Frequency.Yearly => 12, _ => throw new InvalidOperationException($"No dates for {Frequency}.") };
        // A little before, because a short month's date is earlier than its day says.
        var skip = ((from.Year - Anchor.Year) * 12 + from.Month - Anchor.Month) / months - 1;
        for (var i = skip; ; i++)
        {
            var due = Anchor.AddMonths(i * months);
            if (due > to) yield break;
            if (due >= from) yield return due;
        }
    }
}

/// <summary>A recurring item of the household, as its own account sees it. <paramref name="Text"/> is the whole description.</summary>
internal sealed record DemoRecurring(
    string Name, RecurringKind Kind, AccountKey Account, string Text, Frequency Frequency, DateOnly Anchor, long Cents,
    DemoCategory? Category = null, AccountKey? Other = null, bool Varies = false)
{
    public Schedule Schedule => new(Frequency, Anchor);
}

/// <summary>An envelope. <paramref name="Budget"/> is the everyday account whose budget it is in.</summary>
internal sealed record DemoEnvelope(
    AccountKey Budget, string Name, EnvelopeKind Kind, long WeeklyCents, DemoCategory[] Categories, AccountKey[]? Accounts = null, long OpeningCents = 0);

/// <summary>What stage 2 adds, before it is fitted to the household as it is now.</summary>
internal static class BudgetDesign
{
    public const string Overspent = "Eating out";
    public const string ShortOfABill = "Bills";
    public const string MovedFrom = "Groceries";
    public const string MovedTo = "Household";
    public const long MovedCents = 25_00;
    public const string MoveNote = "Shelves for the laundry";
    /// <summary>The one bill the household isn't ready for, by its transactions' text.</summary>
    public const string LargeBill = "UMBRELLA TREE HOME INSURANCE";
    public const long ShortByCents = 240_00;
    public const long OverByCents = 35_00;
    public const long LeastEatingOutCents = 90_00;

    /// <summary>Recur too, and are left for Prospera to notice.</summary>
    public static readonly string[] LeftToSuggest = ["STREAMBOX", "TUNEFUL PREMIUM"];

    /// <param name="first">What the first person's accounts call them.</param>
    /// <param name="second">What the second person's accounts call them.</param>
    public static IReadOnlyList<DemoRecurring> Recurring(string first, string second) =>
    [
        new($"{first}'s pay", RecurringKind.Income, First, "HALCYON SYSTEMS PAYROLL", Frequency.Fortnightly, HouseholdBuilder.APayday, 3_450_77, Catalogue.Salary),
        new($"{second}'s pay", RecurringKind.Income, Second, "NORTHSHORE HEALTH SALARY", Frequency.Monthly, On(1, 15), 6_003_34, Catalogue.Salary),
        new("Rent for the unit", RecurringKind.Income, Joint, "BRAY AND LOWE RENT 4/18 CARROW", Frequency.Monthly, On(1, 3), 2_239_81, Catalogue.RentReceived),

        new($"{first}'s contribution", RecurringKind.Transfer, First, "TRANSFER TO JOINT 4821", Frequency.Fortnightly, HouseholdBuilder.APayday, -2_300_00, Other: Joint),
        new($"{second}'s contribution", RecurringKind.Transfer, Second, "TRANSFER TO JOINT 4821", Frequency.Monthly, On(1, 15), -4_200_00, Other: Joint),
        new("Home loan repayment", RecurringKind.Transfer, Joint, "HOME LOAN REPAYMENT", Frequency.Monthly, On(1, 1), -3_300_00, Other: HomeLoan),
        new("Unit loan interest", RecurringKind.Transfer, Joint, "UNIT LOAN INTEREST PAYMENT", Frequency.Monthly, On(1, 1), -2_102_79, Other: UnitLoan, Varies: true),
        new("Car loan repayment", RecurringKind.Transfer, Second, "CAR LOAN REPAYMENT", Frequency.Monthly, On(1, 15), -600_00, Other: CarLoan),
        new("Rainy day savings", RecurringKind.Transfer, Joint, "TRANSFER TO RAINY DAY", Frequency.Monthly, On(1, 20), -200_00, Other: Rainy),
        new("Offset savings", RecurringKind.Transfer, Joint, "TRANSFER TO HOME OFFSET", Frequency.Monthly, On(1, 22), -1_000_00, Other: Offset),
        new("Index funds", RecurringKind.Transfer, First, "TALLOW STREET INVEST PURCHASE", Frequency.Monthly, On(1, 6), -500_00, Other: Funds),

        Gym($"{first}'s gym", First, new(2026, 12, 21)),
        Gym($"{second}'s gym", Second, new(2026, 12, 14)),
        Bill("Broadband", "PINGLE BROADBAND", Frequency.Monthly, On(1, 8), 89_00, Catalogue.Phone),
        Bill($"{first}'s mobile", "PINGLE MOBILE", Frequency.Monthly, On(1, 12), 45_00, Catalogue.Phone),
        Bill($"{second}'s mobile", "PINGLE MOBILE", Frequency.Monthly, On(1, 12), 45_00, Catalogue.Phone),
        Bill("Health insurance", "KINDLY HEALTH COVER", Frequency.Monthly, On(1, 25), 368_00, Catalogue.HealthInsurance),
        Bill("Electricity and gas", "BRIGHTWIRE ENERGY", Frequency.Quarterly, On(1, 23), 530_00, Catalogue.Energy, varies: true),
        Bill("Water", "CLEARWELL WATER", Frequency.Quarterly, On(2, 11), 275_00, Catalogue.Water, varies: true),
        Bill("Council rates", "MARLOW COUNCIL RATES", Frequency.Quarterly, On(2, 24), 610_00, Catalogue.Rates),
        Bill("Home insurance", LargeBill, Frequency.Yearly, On(1, 17), 2_150_00, Catalogue.Insurance),
        Bill("Car insurance", "UMBRELLA TREE CAR INSURANCE", Frequency.Yearly, On(5, 21), 1_380_00, Catalogue.CarCosts),
        Bill("Car registration", "VEHICLE REGISTRATION", Frequency.Yearly, On(11, 7), 890_00, Catalogue.CarCosts),
        Bill("Unit council rates", "MARLOW COUNCIL RATES 4/18 CARROW", Frequency.Quarterly, On(1, 16), 520_00, Catalogue.UnitCosts),
        Bill("Unit strata", "CARROW STREET STRATA", Frequency.Quarterly, On(3, 18), 1_150_00, Catalogue.UnitCosts),
        Bill("Unit water", "CLEARWELL WATER 4/18 CARROW", Frequency.Quarterly, On(3, 11), 210_00, Catalogue.UnitCosts),
        Bill("Landlord insurance", "LANDLORD COVER", Frequency.Yearly, On(3, 28), 480_00, Catalogue.UnitCosts),
    ];

    /// <summary>In the order they are shown.</summary>
    public static IReadOnlyList<DemoEnvelope> Envelopes { get; } =
    [
        new(Joint, MovedFrom, EnvelopeKind.Spending, 290_00, [Catalogue.Groceries]),
        new(Joint, Overspent, EnvelopeKind.Spending, 120_00, [Catalogue.EatingOut]),
        new(Joint, "Fuel and transport", EnvelopeKind.Spending, 85_00, [Catalogue.Fuel, Catalogue.PublicTransport]),
        new(Joint, MovedTo, EnvelopeKind.Spending, 60_00, [Catalogue.Repairs, Catalogue.OtherSpending]),
        new(Joint, "Home loan", EnvelopeKind.SetAside, 762_00, [], [HomeLoan]),
        new(Joint, "Unit", EnvelopeKind.SetAside, 655_00, [Catalogue.UnitCosts, Catalogue.UnitRepairs], [UnitLoan]),
        new(Joint, ShortOfABill, EnvelopeKind.SetAside, 105_00, [Catalogue.Rates, Catalogue.Insurance, Catalogue.Subscriptions], OpeningCents: 700_00),
        new(Joint, "Utilities", EnvelopeKind.SetAside, 105_00, [Catalogue.Energy, Catalogue.Water, Catalogue.Phone], OpeningCents: 200_00),
        new(Joint, "Car costs", EnvelopeKind.SetAside, 55_00, [Catalogue.CarCosts], OpeningCents: 300_00),
        new(Joint, "Health", EnvelopeKind.SetAside, 100_00, [Catalogue.HealthInsurance, Catalogue.Medical], OpeningCents: 150_00),
        new(Joint, "Holidays", EnvelopeKind.SetAside, 120_00, [Catalogue.Holidays], OpeningCents: 700_00),
        .. Personal(First, new(First, "Investing", EnvelopeKind.SetAside, 116_00, [], [Funds])),
        .. Personal(Second, new(Second, "Car loan", EnvelopeKind.SetAside, 139_00, [], [CarLoan])),
    ];

    /// <summary>
    /// What each person is saving for in their everyday account, where a year and a half of pay has built up. Each opens with
    /// whatever is there beyond <see cref="SafeCents"/>, which would otherwise all show as safe to spend by the next pay.
    /// </summary>
    public static IReadOnlyList<DemoEnvelope> Goals { get; } =
    [
        new(First, "New kitchen", EnvelopeKind.SetAside, 250_00, []),
        new(Second, "Next car", EnvelopeKind.SetAside, 100_00, []),
    ];

    /// <summary>About what is left safe to spend in each person's budget.</summary>
    public const long SafeCents = 850_00;

    private static DemoEnvelope[] Personal(AccountKey who, DemoEnvelope last) =>
    [
        new(who, "Everyday", EnvelopeKind.Spending, 130_00, [Catalogue.EatingOut, Catalogue.Hobbies, Catalogue.Gifts, Catalogue.OtherSpending]),
        new(who, "Clothing", EnvelopeKind.Spending, 35_00, [Catalogue.Clothing]),
        new(who, "Fitness", EnvelopeKind.SetAside, 18_00, [Catalogue.Fitness]),
        last,
    ];

    private static DemoRecurring Bill(string name, string text, Frequency frequency, DateOnly anchor, long cents, DemoCategory category, bool varies = false) =>
        new(name, RecurringKind.Bill, Joint, text, frequency, anchor, -cents, category, Varies: varies);

    private static DemoRecurring Gym(string name, AccountKey who, DateOnly monday) =>
        new(name, RecurringKind.Bill, who, "IRON LARK GYM", Frequency.Fortnightly, monday, -34_95, Catalogue.Fitness);

    // Any year would do: a schedule runs both ways from its anchor.
    private static DateOnly On(int month, int day) => new(2026, month, day);
}
