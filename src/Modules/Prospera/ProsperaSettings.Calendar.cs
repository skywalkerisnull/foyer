namespace Prospera.Server;

/// <summary>What of Prospera a person's own calendar shows. Foyer's calendar goes by them (<see cref="Foyer.DateKind"/>), and nothing else does. Which categories of bills is kept with the categories.</summary>
internal static partial class ProsperaSettings
{
    public static readonly Setting<bool> CalendarBills = Shows("prospera.calendar_bills", "Calendar: bills", "On the day each is due.", on: true);
    public static readonly Setting<bool> CalendarPaid = Shows("prospera.calendar_paid", "Calendar: bills already paid", "They stay on their day once they're paid. Goes with Bills.", on: true);
    public static readonly Setting<bool> CalendarIncome = Shows("prospera.calendar_income", "Calendar: money in", "Pays and other money on the day it's due to arrive.", on: false);
    public static readonly Setting<bool> CalendarTransfers = Shows("prospera.calendar_transfers", "Calendar: transfers", "Regular ones between your own accounts.", on: false);

    public static IReadOnlyList<DateKind> CalendarKinds =>
        [new(CalendarBills, "Bills", Web.RecurringForms.CalendarPage, "Choose which bills, by category"), new(CalendarPaid, "Bills already paid"), new(CalendarIncome, "Money in"), new(CalendarTransfers, "Transfers")];
}
