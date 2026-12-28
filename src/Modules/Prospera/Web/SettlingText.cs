using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>How a payment to a card and its purchases are told.</summary>
internal static class SettlingText
{
    public const string Page = "/prospera/settle/payments/{id:guid}";

    /// <summary>The page that says what a payment was for.</summary>
    public static string Link(CardPayment payment) => $"/prospera/settle/payments/{payment.Id}";

    /// <summary>"Joint everyday to Sam's card on 11 Dec 2026".</summary>
    public static string Route(CardPayment payment, HouseholdNames names) =>
        $"{names.AccountName(payment.FromAccountId)} to {names.AccountName(payment.AccountId)} on {DayText.Short(payment.Date.ToDay())}";

    /// <summary>Why Prospera chose these, or that a person did.</summary>
    /// <param name="days">How many days before a payment its purchases are looked for now. Once a home has chosen another number nothing here says which one an old payment
    /// went by, so it isn't said; the change record has it.</param>
    public static string Why(CardPayment payment, int days) => payment.How == SettledHow.None ? "Not for particular purchases." : payment.How != SettledHow.Prospera ? "Chosen by hand."
        : payment.Purchases.Count == 1 ? $"Settled by Prospera: the only purchase {Within(days)} of that amount."
        : $"Settled by Prospera: the only {payment.Purchases.Count} purchases {Within(days)} that come to it.";

    private static string Within(int days) => days == ProsperaSettings.SettleBefore.Usually() ? $"in {SpanText.Days(days)}" : "shortly before it";

    /// <summary>Why Prospera asks about the one set that fits.</summary>
    public static string WhyAsk(CardPayment payment) => payment.Doubt switch
    {
        SettleDoubt.BetweenPeople => "Prospera asks because the household didn't pay this.",
        SettleDoubt.Undone => "Prospera asks because someone took this back before.",
        SettleDoubt.NotAllSearched => "Prospera asks because there were too many purchases to try them all.",
        SettleDoubt.UnsureRefund => "Prospera asks because money that came in may be another payment and not a refund.",
        SettleDoubt.BeforeStart => "Prospera asks because there are older purchases too, from before shared spending started.",
        SettleDoubt.RoundAmount => "Prospera asks because a round amount is often just something off the card.",
        SettleDoubt.Chance => "Prospera asks because with these amounts one can fit by chance.",
        SettleDoubt.WasOwed => "Prospera asks because this is also exactly what was owed already.",
        _ => "Is this what it was for?",
    };

    /// <summary>"Paid from Joint everyday on 11 Dec 2026", when a payment settled a transaction; null otherwise.</summary>
    public static string? PaidFrom(Transaction row, HouseholdNames names) =>
        row.SettledOn is null ? null : $"Paid from {names.AccountName(row.SettledFromAccountId)} on {DayText.Short(row.SettledOn.ToDay())}";

    /// <summary>"$151.10 of $212.47, $61.37 to go". The script says the same as it is ticked.</summary>
    public static string Sum(long ticked, long payment) => $"{MoneyText.Format(ticked)} of {MoneyText.Format(payment)}, " + (ticked == payment ? "all of it"
        : ticked < payment ? $"{MoneyText.Format(payment - ticked)} to go" : $"{MoneyText.Format(ticked - payment)} too much");

    /// <summary>How many sets of purchases fit, in a sentence.</summary>
    public static string Found(CardPayment payment, int days) => (payment.SetCount, payment.AllSearched) switch
    {
        (0, true) => $"No purchases in the {SpanText.Days(days)} before it come to exactly this. Tick what it paid for.",
        (0, false) => "There are too many purchases to try them all. Tick what it paid for.",
        (1, true) => $"Only one set of purchases comes to exactly this. {WhyAsk(payment)}",
        (1, false) => "One set of purchases was found that comes to exactly this. There may be more: there were too many to try them all.",
        ( >= 100, _) => "More than 100 sets of purchases come to exactly this, so tick what it paid for if you know. The likeliest are here.",
        _ => $"{payment.SetCount} sets of purchases come to exactly this{(payment.AllSearched ? "" : ", and there may be more")}. Only you know which it was. The likeliest is first.",
    };
}
