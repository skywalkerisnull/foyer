using Prospera.Contracts.V1;
using Prospera.Forecasting;

namespace Prospera.Server.Web;

/// <summary>What a check of a loan's interest found, in words.</summary>
internal static class InterestText
{
    public const string TotalLabel = "Differences found, if your records and rates are complete";
    public const string DaysDiffer = "Only the days differ", SoonAfter = "Soon after another", Unknown = "Can't be checked", WaitingOnRate = "Waiting on the rate", WaitingOnOffset = "Waiting on an offset's records", WaitingOnStart = "Waiting on an offset's date";
    public const string CheckBalances = "Before you ask the bank, check the balance of the loan and each offset account against a statement. A missing or repeated transaction makes a charge look wrong.";
    public const string AtRateEntered = "The amounts are at the rate you entered, and aren't in a total.";
    public const string NoTotal = "No total until the rate is settled";

    /// <summary>The check in a few words, and whether it wants looking at. What the check's page leads with.</summary>
    public static (string Words, bool Attention) InShort(CheckLoanInterestResponse check)
    {
        if (check.Block != InterestCheckBlock.Unspecified) return (Blocked(check.Block), false);
        if (check.Patterns.Count > 0) return (Heading(check.Patterns[0]), true);
        var (off, extra) = (Count(InterestChargeState.Out), check.Charges.Count(c => c.State == InterestChargeState.Unknown && c.UnknownReason == InterestUnknownReason.ExtraCharge));
        if (off > 0) return (off == 1 ? "1 charge is out by more than rounding" : $"{off} charges are out by more than rounding", true);
        if (extra > 0) return (CameSoonAfter(extra), true);
        var needYou = check.Charges.Count(NeedsYou);
        if (needYou > 0) return (NeedYou(needYou), true);
        var (right, timing) = (Count(InterestChargeState.Right), Count(InterestChargeState.Timing));
        return (right > 0 ? AllRight(right, timing) : timing > 0 ? "Only the days differ" : "None of the charges can be checked", false);

        int Count(InterestChargeState state) => check.Charges.Count(c => c.State == state);
    }

    /// <summary>What a pattern asks for first.</summary>
    public static string Heading(InterestPattern pattern) => pattern.Kind == InterestPatternKind.Rate ? "Check the rate first" : "Check your records first";

    /// <summary>
    /// Whether a charge was worked out and doesn't fit, for a reason in its own note. Nothing is shown as all right while one is. One before the
    /// records isn't worked out, a pattern or a second charge has its own heading, and nothing can settle the first charge, so <see cref="First"/> says it beside the result.
    /// </summary>
    public static bool NeedsYou(InterestCharge charge) => charge.State == InterestChargeState.Unknown
        && charge.UnknownReason is not (InterestUnknownReason.BeforeRecords or InterestUnknownReason.FirstCharge or InterestUnknownReason.ExtraCharge or InterestUnknownReason.RecordsOut or InterestUnknownReason.RateDoubtful);

    /// <summary><c>6 charges don't fit, and need something from you</c>.</summary>
    public static string NeedYou(int count) => count == 1 ? "1 charge doesn't fit, and needs something from you" : $"{count} charges don't fit, and need something from you";

    /// <summary>The result when nothing is out: <c>All 8 charges that can be checked are right, 2 of them on other days</c>.</summary>
    public static string AllRight(int right, int timing) => right + timing == 1 ? "The one charge that can be checked is right"
        : $"All {right + timing} charges that can be checked are right{(timing > 0 ? $", {timing} of them on other days" : "")}";

    /// <summary><c>1 charge came soon after another</c>.</summary>
    public static string CameSoonAfter(int count) => count == 1 ? "1 charge came soon after another" : $"{count} charges came soon after another";

    /// <summary>What the first charge is out by, on the days it probably covers; null when it fits or can't be worked out.</summary>
    public static string? First(CheckLoanInterestResponse check) => check.Charges.FirstOrDefault(c => c.UnknownReason == InterestUnknownReason.FirstCharge) is { } first
        ? $"The first charge in your records, on {DayText.Short(first.ChargedOn)}, doesn't fit, and nothing shows which days it covers. If they are {Days(first.From, first.To)}, it is {Out(first.DifferenceCents)}. That isn't in a total." : null;

    /// <summary>What the charges that wait on an offset's records come to together; null when there are none.</summary>
    public static string? IfNothingMoved(CheckLoanInterestResponse check)
    {
        var waiting = check.Charges.Where(c => c.UnknownReason == InterestUnknownReason.OffsetRecordsStop).ToList();
        if (waiting.Count == 0) return null;
        var sum = waiting.Sum(c => c.DifferenceCents);
        return $"If nothing has moved in the offset{(waiting.SelectMany(c => c.QuietOffsets).Select(q => q.AccountId).Distinct().Count() > 1 ? "s" : "")}, {(waiting.Count == 1 ? "this is" : "these are")} {(sum == 0 ? "out by nothing" : Out(sum))}{(waiting.Count == 1 ? "" : " together")}. That isn't in a total.";
    }

    /// <summary>
    /// The day that charges agree an offset account became one, what they come to as it is entered, and what to do whichever way it turns out. One for
    /// each account.
    /// </summary>
    public static IEnumerable<(string AccountId, Google.Type.Date From, string Words)> Starts(CheckLoanInterestResponse check, Func<string, string> accountName) =>
        check.Charges.Where(c => c.UnknownReason == InterestUnknownReason.OffsetStart).GroupBy(c => (Id: c.Cause.AccountIds[0], c.Cause.From)).Select(g =>
        {
            var (count, sum) = (g.Count(), g.Sum(c => c.DifferenceCents));
            return (g.Key.Id, g.Key.From, $"{count} charges fit if {accountName(g.Key.Id)} became an offset on {DayText.Long(g.Key.From)}. As your records are, {(sum == 0 ? "they come to nothing together" : $"they are {Out(sum)} together")}. "
                + $"That isn't in a total. If that is the day, set it. If it isn't, ask the bank to explain{(sum > 0 ? " and refund" : "")} the difference.");
        });

    /// <summary>The accounts that were only its offsets for a time, and when; null when each always was.</summary>
    public static string? OffsetDays(CheckLoanInterestResponse check, Func<string, string> accountName, DateOnly today)
    {
        var dated = check.OffsetPeriods.Where(p => p.From is not null || p.To is not null).Select(p => OffsetText.Named(accountName(p.AccountId), p, today)).ToList();
        return dated.Count == 0 ? null : $"Only the nights it was an offset count: {AccountText.List(dated)}. The first and last days' nights are both counted.";
    }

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
    public static string Reason(InterestCharge charge, Google.Type.Date firstRate, Func<string, string> accountName) => charge.UnknownReason switch
    {
        InterestUnknownReason.BeforeRecords => "Some of its days are before this loan's first records.",
        InterestUnknownReason.FirstCharge => "It is the first charge in your records, so nothing shows which days it covers. "
            + $"If they are {Days(charge.From, charge.To)}, and your records for then are complete, it is {Out(charge.DifferenceCents)}. Look for the days on its statement, and ask the bank if it is still out."
            + (charge.RateAssumed ? $" No rate is entered for before {DayText.Short(firstRate)}, so that day's rate was assumed." : ""),
        InterestUnknownReason.ChargeMissing => "No charge is recorded for the time before it, so which days it covers can't be told. Import the file with the missing one.",
        InterestUnknownReason.ExtraCharge => "It came soon after another charge. This may be a second charge for the same days, or a repeated row in your records. Look for it on a statement.",
        InterestUnknownReason.OffsetBeforeRecords => "Some of its days are before an offset account's first records, so what was in it isn't known. Look for it on a statement.",
        InterestUnknownReason.OffsetRecordsStop => Quiet(charge, accountName) + (charge.RateAssumed ? $" No rate is entered for before {DayText.Short(firstRate)}, so that day's rate was assumed." : ""),
        InterestUnknownReason.RecordsIncomplete => "A charge is missing or may be repeated before it, and none has come out right since. The balance may be out. Check it against a statement.",
        InterestUnknownReason.StatementDiffers => "A statement balance recorded around then isn't what your transactions come to, on the loan or an offset account. Look for a missing or repeated one.",
        InterestUnknownReason.FixedRate => "It fits with an offset not counted. Offsets often don't count while a rate is fixed, and this one was. Check your loan contract.",
        InterestUnknownReason.CountingUndecided => "It fits if this bank counts the night of the day it charges, as some do. Ask the bank, or wait: a few more charges will show.",
        InterestUnknownReason.OffsetStart => $"It fits if {accountName(charge.Cause.AccountIds[0])} became an offset on {DayText.Long(charge.Cause.From)}. If that is the day, set it on that account's page.",
        InterestUnknownReason.RecordsOut => "It fits if your records are out, as it says at the top.",
        InterestUnknownReason.RateDoubtful => "It fits another rate, as it says at the top.",
        _ => $"No rate is entered for before {DayText.Short(firstRate)}. At that day's rate it would be {MoneyText.Format(charge.ExpectedCents)}."
            + (charge.ImpliedRateBp > 0 ? $" The charge works out at {RateText.Format(charge.ImpliedRateBp)} a year. If that was your rate then, add it to the loan's rates." : " Add the rate from then to the loan's rates."),
    };

    private static string Quiet(InterestCharge charge, Func<string, string> accountName)
    {
        var quiet = string.Join(" or ", charge.QuietOffsets.Select(q => $"{accountName(q.AccountId)} since {DayText.Long(q.Since)}"));
        return $"This doesn't fit: {Out(charge.DifferenceCents)} if nothing has moved in {quiet}. "
            + (charge.QuietOffsets.Count == 1 ? "Import a newer file or, if there is nothing newer, record its balance from a statement." : "Import newer files or, if there is nothing newer, record their balances from statements.");
    }

    /// <summary>What charges in a row have in common, and what it comes to.</summary>
    public static string Pattern(InterestPattern pattern)
    {
        var together = pattern.DifferenceCents == 0 ? "they come to nothing together" : $"they are {Out(pattern.DifferenceCents)} together";
        return pattern.Kind == InterestPatternKind.Rate
            ? $"{pattern.ChargeCount} charges for {Days(pattern.From, pattern.To)} all fit {RateText.Format(pattern.RateBp)}. At the {(pattern.EnteredBp > 0 ? RateText.Format(pattern.EnteredBp) : "rates")} you entered, {together}."
            : $"Your records look out by about {Dollars(pattern.BalanceCents)} from {DayText.Short(pattern.From)}. {pattern.ChargeCount} charges fit if {Dollars(pattern.BalanceCents)} {(pattern.BalanceCents > 0 ? "more" : "less")} was owed, after offsets. As your records are, {together}.";
    }

    /// <summary>What to compare, and what to do whichever way it comes out.</summary>
    public static string NextStep(InterestPattern pattern) => pattern.Kind == InterestPatternKind.Rate
        ? $"Look at the bank's rate letter. If it says {RateText.Format(pattern.RateBp)}, correct the rate here. If it says {(pattern.EnteredBp > 0 ? RateText.Format(pattern.EnteredBp) : "what you entered")}, ask the bank to explain{(pattern.DifferenceCents > 0 ? " and refund" : "")} the difference."
        : "A transaction may be missing or repeated, or an opening balance wrong. Check the loan and each offset account against a recent statement. If they all agree, record the statement balances here and this page will show these as differences to ask the bank about.";

    private static string Dollars(long cents) => $"${Math.Abs(Forecasting.Rates.Portion(cents, 1, 100)):N0}";

    /// <summary>What makes a charge only a matter of timing.</summary>
    public static string Timing(InterestCharge charge) => charge.Cause.Kind == InterestCauseKind.Weekend
        ? "It is right if weekend money in offset counts from the Monday."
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
            InterestCauseKind.OffsetIgnored => $"{accounts} {(cause.AccountIds.Count == 1 ? "wasn't" : "weren't")} taken off what was owed",
            InterestCauseKind.OffsetStart => $"{accounts} became an offset on {DayText.Long(cause.From)}",
            InterestCauseKind.LeapYear => $"the days in the leap year were divided by {cause.DaysInYear}, not {(cause.DaysInYear == 366 ? 365 : 366)}",
            InterestCauseKind.Weekend => "weekend money in offset counted from the Monday",
            InterestCauseKind.OtherDays => $"it covers {Days(cause.From, cause.To)}, not {Days(charge.From, charge.To)}",
            InterestCauseKind.TransactionDay => $"{MoneyText.Format(Math.Abs(cause.TransactionCents))} {(cause.TransactionCents > 0 ? "into" : "out of")} {accounts} on {DayText.Short(cause.TransactionDate)} counted a day {(cause.DaysMoved > 0 ? "later" : "earlier")}",
            _ => $"the rate was {RateText.Format(cause.RateBp)}, not {Rates(charge)}",
        };
        return $"Likely cause: the charge is what it would be if {what}." + (cause.Kind is InterestCauseKind.RateDate or InterestCauseKind.OtherRate ? " Check the rate you entered against the bank's letters first."
            : cause.Kind == InterestCauseKind.OffsetIgnored ? " If the rate was fixed then, that may be right: offsets often don't count while it is. It is right too if the account wasn't an offset yet."
            : cause.Kind == InterestCauseKind.OffsetStart ? " Check the day entered for it first."
            : cause.Kind == InterestCauseKind.LeapYear ? " Some banks do that. Your loan contract says which." : "");
    }
}
