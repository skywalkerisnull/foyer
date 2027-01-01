using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Web.Shell;

namespace Prospera.UnitTests.Recurring;

public class CalendarKindTests
{
    /// <summary>Paid ones are bills as well, so they go when either is off. A late one is a bill still to be paid.</summary>
    [Theory]
    [InlineData(RecurringKind.Bill, OccurrenceState.Due, "prospera.calendar_bills")]
    [InlineData(RecurringKind.Bill, OccurrenceState.Late, "prospera.calendar_bills")]
    [InlineData(RecurringKind.Bill, OccurrenceState.Skipped, "prospera.calendar_bills")]
    [InlineData(RecurringKind.Bill, OccurrenceState.Paid, "prospera.calendar_bills prospera.calendar_paid")]
    [InlineData(RecurringKind.Income, OccurrenceState.Paid, "prospera.calendar_income")]
    [InlineData(RecurringKind.Transfer, OccurrenceState.Due, "prospera.calendar_transfers")]
    public void Each_date_is_of_a_kind(RecurringKind kind, OccurrenceState state, string kinds) =>
        Assert.Equal(kinds.Split(' '), ShellDates.Kinds(new() { Kind = kind, State = state }));

    [Fact]
    public void Bills_show_to_begin_with_and_money_in_and_transfers_do_not() =>
        Assert.Equal(["Bills True", "Bills already paid True", "Money in False", "Transfers False"], ProsperaSettings.CalendarKinds.Select(k => $"{k.Name} {k.Shown.Usual == "true"}"));
}
