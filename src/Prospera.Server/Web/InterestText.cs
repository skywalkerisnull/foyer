using Prospera.Contracts.V1;
using Prospera.Forecasting;

namespace Prospera.Server.Web;

/// <summary>What a check of a loan's interest found, in words.</summary>
internal static class InterestText
{
    public const string TotalLabel = "Differences found, if your records and rates are complete";
    public const string DaysDiffer = "Only the days differ", SoonAfter = "Soon after another", Unknown = "Can't be checked";
    public const string CheckBalances = "Before you ask the bank, check the balance of the loan and each offset account against a statement. A missing or repeated transaction makes a charge look wrong.";
    public const string NoTotal = "No total until the rate is settled";

    /// <summary>What a pattern asks for first.</summary>
    public static string Heading(InterestPattern pattern) => pattern.Kind == InterestPatternKind.Rate ? "Check the rate first" : "Check your records first";

    /// <summary>How a leap year is counted; null when there is none.</summary>
    public static string? LeapYears(CheckLoanInterestResponse check) =>
        check.CountsLeapYears ? "This bank's charges fit when the nights of a leap year are divided by 366, so they are here. Some banks do that."
        : check.Charges.Any(c => c.From is not null && (DateTime.IsLeapYear(c.From.Year) || DateTime.IsLeapYear(c.To.Year))) ? "Leap years are divided by 365 too. Some banks divide them by 366, but this bank's charges don't show that."
        : null;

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

    /// <summary>What some stretches' interest adds up to before it is rounded: to a hundredth of a cent, which is still a rounded figure.</summary>
    public static string Exact(params IEnumerable<InterestStretch> stretches)
    {
        // Parts that nights of 365 and of 366 to the year both come to exactly.
        var parts = Forecasting.Rates.Portion(stretches.Sum(s => s.InterestUnits * (s.DaysInYear == 366 ? 365 : 366)), 100, Forecasting.Rates.UnitsPerCent * 366);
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
        InterestUnknownReason.ExtraCharge => "It came soon after another charge. This may be a second charge for the same days, or a repeated row in your records. Look for it on a statement.",
        InterestUnknownReason.OffsetBeforeRecords => "Some of its days are before an offset account's first records, so what was in it isn't known.",
        InterestUnknownReason.OffsetRecordsStop => "An offset account's records stop before its last day. Import a newer file for it.",
        InterestUnknownReason.RecordsIncomplete => "A charge is missing or may be repeated before it, and none has come out right since. The balance may be out.",
        InterestUnknownReason.StatementDiffers => "A statement balance recorded around then isn't what your transactions come to, on the loan or an offset account.",
        InterestUnknownReason.FixedRate => "It fits without the offset. Offsets often don't count while a rate is fixed, and this one was. Your loan contract says.",
        InterestUnknownReason.CountingUndecided => "It fits if this bank counts the night of the day it charges, as some do. A few more charges will show whether it does.",
        InterestUnknownReason.RecordsOut => "It fits if your records are out, as it says at the top.",
        InterestUnknownReason.RateDoubtful => "It fits another rate, or follows ones that do, as it says at the top.",
        _ => $"No rate is entered for before {DayText.Short(firstRate)}. At that day's rate it would be {MoneyText.Format(charge.ExpectedCents)}."
            + (charge.ImpliedRateBp > 0 ? $" The charge works out at {RateText.Format(charge.ImpliedRateBp)} a year. If that was your rate then, add it to the loan's rates." : " Add the rate from then to the loan's rates."),
    };

    /// <summary>What charges in a row have in common, and what to compare.</summary>
    public static string Pattern(InterestPattern pattern) => pattern.Kind == InterestPatternKind.Rate
        ? $"{pattern.ChargeCount} charges for {Days(pattern.From, pattern.To)} all fit {RateText.Format(pattern.RateBp)}. Check the rate you entered against the bank's rate letter or a statement. If yours is what the letter says, ask the bank why it charged another."
        : $"Your records look out by about {Dollars(pattern.BalanceCents)} from {DayText.Short(pattern.From)}: {pattern.ChargeCount} charges fit if {Dollars(pattern.BalanceCents)} {(pattern.BalanceCents > 0 ? "more" : "less")} was owed, after offsets. "
            + "A transaction may be missing or repeated, or an opening balance wrong. Record a statement balance for the loan and each offset account to find where.";

    private static string Dollars(long cents) => $"${Math.Abs(Forecasting.Rates.Portion(cents, 1, 100)):N0}";

    /// <summary>What makes a charge only a matter of timing.</summary>
    public static string Timing(InterestCharge charge) => charge.Cause.Kind == InterestCauseKind.Weekend
        ? "It is right if weekend money in the offset counts from the Monday."
        : $"It is right if it covers {Days(charge.Cause.From, charge.Cause.To)}. The charge next to it makes up the difference.";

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
            InterestCauseKind.LeapYear => $"the days in the leap year were divided by {cause.DaysInYear}, not {(cause.DaysInYear == 366 ? 365 : 366)}",
            InterestCauseKind.Weekend => "weekend money in the offset counted from the Monday",
            InterestCauseKind.OtherDays => $"it covers {Days(cause.From, cause.To)}, not {Days(charge.From, charge.To)}",
            InterestCauseKind.TransactionDay => $"{MoneyText.Format(Math.Abs(cause.TransactionCents))} {(cause.TransactionCents > 0 ? "into" : "out of")} {accounts} on {DayText.Short(cause.TransactionDate)} counted a day {(cause.DaysMoved > 0 ? "later" : "earlier")}",
            _ => $"the rate was {RateText.Format(cause.RateBp)}, not {Rates(charge)}",
        };
        return $"Likely cause: the charge is what it would be if {what}." + (cause.Kind is InterestCauseKind.RateDate or InterestCauseKind.OtherRate ? " Check the rate you entered against the bank's letters first."
            : cause.Kind == InterestCauseKind.OffsetIgnored ? " If the rate was fixed then, that may be right: offsets often don't count while it is."
            : cause.Kind == InterestCauseKind.LeapYear ? " Some banks do that. Your loan contract says which." : "");
    }
}
