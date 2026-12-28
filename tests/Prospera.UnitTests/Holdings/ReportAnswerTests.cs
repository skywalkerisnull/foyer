using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Holdings;
using Prospera.Server.Holdings.Reports;
using Prospera.Server.Web.Components.Shares;
using static Prospera.UnitTests.Rendering;

namespace Prospera.UnitTests.Holdings;

/// <summary>What a person says to a report's plan, and what the plan's rows say to them.</summary>
public sealed class ReportAnswerTests
{
    private static readonly DateOnly Day = new(2026, 12, 24);

    private static PlannedSecurity Share(string code, bool needsYes = false, bool hasEntry = true, bool isFar = false)
    {
        HoldingEntryEntity[] entries = hasEntry ? [new() { Kind = HoldingEntryKind.Buy, Date = Day, UnitsE8 = Whole.Unit }] : [];
        return new(Guid.NewGuid(), new(code, code, entries, null, [], 0, [], [], Whole.Unit, needsYes ? 2 * Whole.Unit : Whole.Unit, [], null), [], isFar ? new(Day, Whole.Dollar, PriceSource.Typed) : null) { CanTakeFarPrice = isFar };
    }

    private static string? Refused(PlannedSecurity[] shares, ConfirmShareReportRequest request, bool isOther = false) => ReportAnswer.Refusal(shares, request, isOther)?.Field;

    [Fact]
    public void What_needs_a_yes_is_refused_without_one()
    {
        PlannedSecurity[] shares = [Share("KSM", needsYes: true), Share("OGB")];
        Assert.Equal("codes", Refused(shares, new() { Codes = { "KSM", "OGB" } }));
        Assert.Equal("codes", Refused(shares, new() { Codes = { "KSM" }, AgreedCodes = { "OGB" } }));
        Assert.Null(Refused(shares, new() { Codes = { "KSM", "OGB" }, AgreedCodes = { "KSM" } }));
        Assert.Null(Refused(shares, new() { Codes = { "OGB" } }));
        // A yes alone brings nothing in, and neither does nothing or what isn't there.
        Assert.Equal("codes", Refused(shares, new() { AgreedCodes = { "KSM" } }));
        Assert.Equal("codes", Refused(shares, new() { Codes = { "OLD" } }));
    }

    [Fact]
    public void A_far_price_comes_in_by_itself_or_with_its_share()
    {
        PlannedSecurity[] shares = [Share("KSM", isFar: true), Share("OGB", hasEntry: false, isFar: true), Share("WBI")];
        Assert.Null(Refused(shares, new() { PriceCodes = { "OGB" } }));
        Assert.Null(Refused(shares, new() { Codes = { "KSM" }, PriceCodes = { "KSM" } }));
        Assert.Null(Refused(shares, new() { Codes = { "KSM" } }));
        Assert.Equal("price_codes", Refused(shares, new() { PriceCodes = { "KSM" } }));
        Assert.Equal("price_codes", Refused(shares, new() { Codes = { "WBI" }, PriceCodes = { "WBI" } }));
    }

    [Fact]
    public void Another_of_the_brokers_accounts_needs_a_yes_of_its_own()
    {
        Assert.Equal("is_right_account", Refused([Share("KSM")], new() { Codes = { "KSM" } }, isOther: true));
        Assert.Null(Refused([Share("KSM")], new() { Codes = { "KSM" }, IsRightAccount = true }, isOther: true));
    }

    private const string NotWhat = "Not what the report holds";

    [Fact]
    public async Task Units_that_disagree_are_a_warning_with_nothing_new_too()
    {
        var share = new PlannedShare { Code = "KSM", UnitsE8 = 5 * Whole.Unit, ReportUnitsE8 = 4 * Whole.Unit, OutByE8 = Whole.Unit };
        Assert.Contains(NotWhat, await RowAsync(share), StringComparison.Ordinal);
        Assert.DoesNotContain(NotWhat, await RowAsync(new(share) { OutByE8 = 0 }), StringComparison.Ordinal);
        // The word that nobody has explained is the reason, and it is asked about.
        Assert.DoesNotContain(NotWhat, await RowAsync(new(share) { UnknownWords = { "Exit" } }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_reason_says_what_to_do()
    {
        var html = await RowAsync(new()
        {
            Code = "NEW", MayHaveBeen = { "OLD", "GUM" }, OwnedLater = new() { Year = 2026, Month = 12, Day = 1 }, ChangesNewer = true, ReversedRows = { 4, 9 },
            BeforeDoubts = { ShareBeforeDoubt.EntriesHere, ShareBeforeDoubt.LeftOut, ShareBeforeDoubt.NotAllRead, ShareBeforeDoubt.Split },
            Differing = { new DifferingShareEntry { Kind = HoldingEntryKind.Buy, Date = new() { Year = 2026, Month = 12, Day = 2 }, UnitsE8 = Whole.Unit, AmountCents = 100_00, HereUnitsE8 = Whole.Unit, HereAmountCents = 90_00 } },
        });
        foreach (var said in new[]
        {
            "May be OLD or GUM under a new code", "Delete that entry first", "Rows 4 and 9 of the transactions sheet may take back", "there are entries here", "a movement you left out", "a row that didn’t come in",
            "may be of a split", "$100.00, and here it is 1 for $90.00",
        })
        {
            Assert.Contains(said, html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Rows_with_an_odd_sign_are_told_from_those_that_may_be_ordinary()
    {
        var odd = await RowAsync(new() { Code = "KSM", ReversedRows = { 4 } });
        Assert.Contains("Row 4 of the transactions sheet may take back an earlier trade", odd, StringComparison.Ordinal);
        Assert.Contains("delete the trade it takes back", odd, StringComparison.Ordinal);
        var unclear = await RowAsync(new() { Code = "KSM", ReversedRows = { 4, 5 }, IsSignUnclear = true });
        Assert.Contains("Enter the ordinary ones yourself", unclear, StringComparison.Ordinal);
        Assert.DoesNotContain("delete", unclear, StringComparison.Ordinal);
    }

    [Fact]
    public async Task That_a_split_can_go_unseen_is_said_only_of_units_worked_out_from_trades()
    {
        const string said = "can’t always tell a split";
        PlannedShareEntry before = new() { Kind = HoldingEntryKind.AlreadyOwn, Date = new() { Year = 2026, Month = 3, Day = 2 }, UnitsE8 = Whole.Unit, IsFromBefore = true }, buy = new(before) { Kind = HoldingEntryKind.Buy, IsFromBefore = false };
        Assert.Contains(said, await RowAsync(new() { Entries = { before, buy } }), StringComparison.Ordinal);
        Assert.Contains(said, await RowAsync(new() { Entries = { before }, BeforeDoubts = { ShareBeforeDoubt.EntriesHere } }), StringComparison.Ordinal);
        // Holdings alone, trades alone, and where it is asked about already.
        Assert.DoesNotContain(said, await RowAsync(new() { Entries = { before } }), StringComparison.Ordinal);
        Assert.DoesNotContain(said, await RowAsync(new() { Entries = { buy } }), StringComparison.Ordinal);
        Assert.DoesNotContain(said, await RowAsync(new() { Entries = { before, buy }, BeforeDoubts = { ShareBeforeDoubt.Split } }), StringComparison.Ordinal);
    }

    private static Task<string> RowAsync(PlannedShare share) => RenderAsync<PlannedShareRow>(new() { ["Share"] = share });
}
