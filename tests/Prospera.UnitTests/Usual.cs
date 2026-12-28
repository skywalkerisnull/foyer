using Foyer.Tests;
using Prospera.Forecasting;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests;

/// <summary>What the rules are handed in a home that has chosen nothing.</summary>
internal static class Usual
{
    public static readonly HomeChoices Home = Of(new());
    public static readonly PaymentMatch Match = PaymentMatch.Of(Home);
    public static readonly TransferRules Transfers = TransferRules.Of(Home);
    public static readonly AmountsAlike Alike = AmountsAlike.Of(Home);
    public static readonly YearDay Rises = PlanBuilder.RisesOn(Home);

    /// <summary>A home's choices, as what is worked out from the records reads them.</summary>
    public static HomeChoices Of(Chosen chosen) => new(chosen);
}
