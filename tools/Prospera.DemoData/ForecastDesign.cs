using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>A pay before tax.</summary>
internal sealed record DemoPay(AccountKey Into, AccountKey Super, long GrossYearlyCents);

/// <summary>What stage 3 enters: the terms the history was made with, so that the forecast carries on from it.</summary>
internal static class ForecastDesign
{
    /// <summary>The household clears the card on the 14th, as it stood the night before.</summary>
    public const int CardStatementDay = 13;
    public const int CardDueDay = 14;
    public const int CardBasisPoints = 2_099;

    public const long HomeRepaymentCents = 3_300_00;
    public const long CarRepaymentCents = 600_00;
    public const int CarRepaymentDay = 15;

    public const long CapitalWorksCents = 5_200_00;
    public const long FirstDeductionsCents = 1_450_00;

    /// <summary>When the household's refunds came, every year so far.</summary>
    public const int SettlementMonth = 8;
    public const int SettlementDay = 19;

    // About what each has done since the history began.
    public const int HomeGrowth = 350;
    public const int UnitGrowth = 275;
    public const int CarGrowth = -1_100;
    public const int FundsGrowth = 400;
    /// <summary>The distributions, each March and September.</summary>
    public const int FundsYield = 250;

    public static readonly DemoPay[] Pays = [new(First, FirstSuper, 118_000_00), new(Second, SecondSuper, 92_000_00)];

    /// <summary>
    /// Joint everyday has never got by on the contributions alone: the first person sent more whenever it ran low, $10,000 in the
    /// first half of 2026. A forecast moves nothing by itself, so the plan has it as regular amounts, a day after each is paid.
    /// </summary>
    public static IReadOnlyList<DemoRecurring> Extras(string first, string second) =>
    [
        new($"{first}'s extra for shared costs", RecurringKind.Transfer, First, "EXTRA TO JOINT 4821", Frequency.Monthly, new(2026, 1, 2), -400_00, Other: Joint),
        new($"{second}'s extra for shared costs", RecurringKind.Transfer, Second, "EXTRA TO JOINT 4821", Frequency.Monthly, new(2026, 1, 16), -200_00, Other: Joint),
    ];

    /// <summary>What the rent and the costs of the unit are called among <see cref="BudgetDesign.Recurring"/>.</summary>
    public static bool IsOfRental(DemoRecurring item) => item.Category == Catalogue.RentReceived || item.Category == Catalogue.UnitCosts;
}
