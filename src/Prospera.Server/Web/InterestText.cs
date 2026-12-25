using Prospera.Contracts.V1;
using Prospera.Forecasting;

namespace Prospera.Server.Web;

/// <summary>What a check of a loan's interest found, in words.</summary>
internal static class InterestText
{
    /// <summary>Why none of a loan's interest can be checked; empty when it can be.</summary>
    public static string Blocked(InterestCheckBlock block) => block switch
    {
        InterestCheckBlock.Unspecified => "",
        InterestCheckBlock.FromValues => "Its balance comes from values you record, so what was owed each day isn't known.",
        InterestCheckBlock.NoRate => "It has no rate yet.",
        _ => "No interest charges were found.",
    };

    /// <summary>The rates a charge was worked out at, in order: <c>6.09%, then 5.84%</c>.</summary>
    public static string Rates(InterestCharge charge)
    {
        var rates = new List<int>();
        foreach (var stretch in charge.Stretches)
        {
            if (rates.Count == 0 || rates[^1] != stretch.RateBp) rates.Add(stretch.RateBp);
        }

        return string.Join(", then ", rates.Select(RateText.Format));
    }

    /// <summary>A stretch's interest, or a charge's before it is rounded: to a hundredth of a cent, which is still a rounded figure.</summary>
    public static string Exact(long units)
    {
        var parts = Forecasting.Rates.Portion(units, 100, Forecasting.Rates.UnitsPerCent);
        return $"{MoneyText.Format(parts / 100)}{parts % 100:00}";
    }

    /// <summary><c>1 May 2026 to 31 May 2026</c>, or the one day.</summary>
    public static string Days(Google.Type.Date from, Google.Type.Date to) => from.Equals(to) ? DayText.Short(from) : $"{DayText.Short(from)} to {DayText.Short(to)}";

    /// <summary><c>$93.22 too much</c>.</summary>
    public static string Out(long cents) => $"{MoneyText.Format(Math.Abs(cents))} too {(cents > 0 ? "much" : "little")}";

    /// <summary>Why a charge can't be checked, and what would help.</summary>
    public static string Reason(InterestCharge charge, Google.Type.Date firstRate) => charge.UnknownReason switch
    {
        InterestUnknownReason.BeforeRecords => "Some of its days are before this loan's first records.",
        InterestUnknownReason.FirstCharge => "It is the first charge in your records, so nothing shows which days it covers.",
        InterestUnknownReason.ChargeMissing => "No charge is recorded for the time before it, so which days it covers can't be told.",
        InterestUnknownReason.ExtraCharge => "It came soon after another charge, so which days it covers can't be told. Ask the bank what it is for.",
        InterestUnknownReason.OffsetBeforeRecords => "Some of its days are before an offset account's first records, so what was in it isn't known.",
        InterestUnknownReason.OffsetRecordsStop => "An offset account's records stop before its last day. Import a newer file for it.",
        _ => $"No rate is entered for before {DayText.Short(firstRate)}. At that day's rate it would be {MoneyText.Format(charge.ExpectedCents)}."
            + (charge.ImpliedRateBp > 0 ? $" The charge works out at {RateText.Format(charge.ImpliedRateBp)} a year. If that was your rate then, add it to the loan's rates." : " Add the rate from then to the loan's rates."),
    };

    /// <summary>What a charge that is out would be explained by, or that nothing tried does.</summary>
    public static string Cause(InterestCharge charge, Func<string, string> accountName)
    {
        if (charge.Cause is not { } cause)
            return "No cause was found." + (charge.ImpliedRateBp > 0 ? $" The charge works out at {RateText.Format(charge.ImpliedRateBp)} a year." : "") + " Ask the bank how it was worked out.";

        var accounts = AccountText.List([.. cause.AccountIds.Select(accountName)]);
        var what = cause.Kind switch
        {
            InterestCauseKind.RateDate => $"the {RateText.Format(cause.RateBp)} rate had started on {DayText.Short(cause.From)}"
                + (cause.From.ToDay() <= charge.From.ToDay() ? " or earlier" : cause.From.ToDay() > charge.To.ToDay() ? " or later" : ""),
            InterestCauseKind.OffsetIgnored => $"{accounts} wasn't taken off what was owed",
            InterestCauseKind.OtherDays => $"it covers {Days(cause.From, cause.To)}, not {Days(charge.From, charge.To)}",
            InterestCauseKind.TransactionDay => $"{MoneyText.Format(Math.Abs(cause.TransactionCents))} {(cause.TransactionCents > 0 ? "into" : "out of")} {accounts} on {DayText.Short(cause.TransactionDate)} counted a day {(cause.DaysMoved > 0 ? "later" : "earlier")}",
            _ => $"the rate was {RateText.Format(cause.RateBp)}, not {Rates(charge)}",
        };
        return $"Likely cause: the charge is what it would be if {what}." + (cause.Kind is InterestCauseKind.RateDate or InterestCauseKind.OtherRate ? " Check the rate you entered against the bank's letters first." : "");
    }
}
