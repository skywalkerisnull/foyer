using Google.Type;
using Prospera.Contracts.V1;
using Prospera.Server.Web.Components.Forecast;

namespace Prospera.UnitTests;

public class ForecastWarningTests
{
    /// <summary>The money that a transfer brought isn't repeated, and what was bought with it may be, so an account can only seem to run short.</summary>
    [Theory]
    [InlineData("everyday", ForecastGapKind.OneOffTransferLeftOut, true)]
    [InlineData("savings", ForecastGapKind.OneOffTransferLeftOut, false)]
    [InlineData("everyday", ForecastGapKind.TransfersFromHistory, false)]
    public void Running_short_after_a_one_off_transfer_says_why_it_may_not(string account, ForecastGapKind kind, bool isSaid)
    {
        var warning = new ForecastWarning { Kind = ForecastWarningKind.Shortfall, AccountId = "everyday", Label = "Everyday", Cents = -120_00, Date = new Date { Year = 2027, Month = 3, Day = 4 } };

        var more = WorthALook.Say(warning, ofPerson: false, capConfirmed: true, [new ForecastGap { Kind = kind, AccountId = account }]).More;

        Assert.StartsWith("From 4 Mar 2027", more);
        Assert.Equal(isSaid, more.EndsWith("isn't repeated, but what that paid for may still be in the average spending.", StringComparison.Ordinal));
    }
}
