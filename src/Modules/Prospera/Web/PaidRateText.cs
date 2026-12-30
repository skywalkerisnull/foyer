using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What an account's own interest shows it has paid, in words.</summary>
internal static class PaidRateText
{
    /// <summary>The most of a moving rate that is said: the last few tell which way it goes.</summary>
    private const int MostMoves = 3;

    /// <summary>Whether it is paid none today, so nobody is asked for its rate.</summary>
    public static bool IsPaidNone(this Account account) => account.NoInterest || account.OffsetLoanId.Length > 0;

    /// <param name="loan">The loan that has it as an offset today; null when none has and somebody said so.</param>
    public static string None(string? loan) => loan is null ? "No interest." : $"Pays no interest: it takes it off {loan} instead.";

    /// <summary>For one that is to be paid none and still is.</summary>
    public static string StillPaid(Google.Type.Date on, string? loan) =>
        $"But it was paid interest on {DayText.Short(on)}. {(loan is null ? "If it is paid some after all, say so." : "Check that it is linked for the right days.")}";

    /// <summary>"Has paid about 4.75% a year since October 2026", or "Paid 4.9% a year in November 2026" while it moves.</summary>
    public static string Paid(PaidRate rate) => rate.Moving.Count > 0 ? $"Paid {RateText.Format(rate.RateBp)} a year in {Month(rate.From)}." : $"Has paid about {RateText.Format(rate.RateBp)} a year since {Month(rate.From)}.";

    /// <summary>What makes the figure less than plain; null when nothing does.</summary>
    public static string? Besides(PaidRate rate) => rate.Less switch
    {
        _ when rate.Moving.Count > 2 => $"The rate has been moving: {string.Join(", ", rate.Moving.TakeLast(MostMoves).Select(Move))}.",
        _ when rate.Moving.Count == 2 => $"Before that it paid {RateText.Format(rate.Moving[0].RateBp)}.",
        0 => null,
        1 => $"1 of those {rate.Agreeing + 1} payments was much less, as when a bonus isn't earned.",
        var less => $"{less} of those {rate.Agreeing + less} payments were much less, as when a bonus isn't earned.",
    };

    private static string Move(PaidMove move) => $"{(move.IsBetween ? "about " : "")}{RateText.Format(move.RateBp)}";

    /// <summary>What it paid before; null when the payments don't tell it.</summary>
    public static string? Before(PaidRate rate) => rate.Earlier.Count == 0 ? null
        : $"Before that: {string.Join(", ", rate.Earlier.Reverse().Select(e => $"{RateText.Format(e.RateBp)} from {Month(e.From)}"))}.";

    /// <summary>How it stands beside what the forecast goes by, and what accepting it does.</summary>
    public static string Beside(PaidRate rate) => (rate.State, rate.HasEnteredBp) switch
    {
        (PaidRateState.OnlyTold, _) => "The forecast counts interest on savings and offset accounts only.",
        (PaidRateState.Fits, _) => $"The forecast goes by {RateText.Format(rate.EnteredBp)}, which fits.",
        (_, true) => $"The forecast goes by {RateText.Format(rate.EnteredBp)}.{(rate is { BonusBp: > 0, HasUseBp: true } ? $" With this it goes by {RateText.Format(rate.UseBp)} and the bonus of {RateText.Format(rate.BonusBp)}." : "")}",
        _ => "The forecast has no rate for this account yet.",
    };

    /// <summary>For "Needs a look": it says no balance, and stays the same while the rate does.</summary>
    public static string NoLongerFits(string account) => $"{account}: the rate you entered no longer fits its interest";

    public static string Both(PaidRate rate) => $"It {(rate.Moving.Count > 0 ? $"paid {RateText.Format(rate.RateBp)} in" : $"has paid about {RateText.Format(rate.RateBp)} since")} {Month(rate.From)}, and the forecast goes by {RateText.Format(rate.EnteredBp)}.";

    /// <summary>What two people asking at different times are told is the same thing: which rate no longer fits, and since when. One that moves is the same thing until it has gone much further.</summary>
    public static string Occasion(PaidRate rate) => $"{rate.EnteredBp} {DayText.ForInput(rate.SaidSince.ToDay())}";

    /// <summary>The month a payment is mostly for: many are for the last night of a month to the one before the last of the next.</summary>
    public static string Month(Google.Type.Date from) => from.ToDay().AddDays(14).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>What a payment comes to a year: one figure where rounding leaves no more than that.</summary>
    public static string Range(PaidMonth month) => !month.HasLowestBp ? "Can't be told"
        : month.HighestBp - month.LowestBp <= 3 ? $"About {RateText.Format((month.LowestBp + month.HighestBp) / 2)}" : $"{RateText.Format(month.LowestBp)} to {RateText.Format(month.HighestBp)}";

    public static string Words(PaidMonthState state) => state switch
    {
        PaidMonthState.Agrees => "Yes",
        PaidMonthState.Less => "No, much less",
        PaidMonthState.Other => "No, before it",
        _ => "Not counted",
    };
}
