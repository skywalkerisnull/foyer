using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What an account's own interest shows it has paid, in words.</summary>
internal static class PaidRateText
{
    /// <summary>"Has paid about 4.75% a year since October 2026".</summary>
    public static string Paid(PaidRate rate) => $"Has paid about {RateText.Format(rate.RateBp)} a year since {Month(rate.From)}.";

    /// <summary>What makes the figure less than plain; null when nothing does.</summary>
    public static string? Besides(PaidRate rate) => rate.Less switch
    {
        0 => null,
        1 => $"1 of those {rate.Agreeing + 1} payments was much less, as when a bonus isn't earned.",
        var less => $"{less} of those {rate.Agreeing + less} payments were much less, as when a bonus isn't earned.",
    };

    /// <summary>What it paid before; null when the payments don't tell it.</summary>
    public static string? Before(PaidRate rate) => rate.Earlier.Count == 0 ? null
        : $"Before that: {string.Join(", ", rate.Earlier.Reverse().Select(e => $"{RateText.Format(e.RateBp)} from {Month(e.From)}"))}.";

    /// <summary>How it stands beside what the forecast goes by, and what accepting it does.</summary>
    public static string Beside(PaidRate rate) => (rate.State, rate.HasEnteredBp) switch
    {
        (PaidRateState.OnlyTold, _) => "The forecast counts interest on savings accounts only.",
        (PaidRateState.Fits, _) => $"The forecast goes by {RateText.Format(rate.EnteredBp)}, which fits.",
        (_, true) => $"The forecast goes by {RateText.Format(rate.EnteredBp)}.{(rate is { BonusBp: > 0, HasUseBp: true } ? $" With this it goes by {RateText.Format(rate.UseBp)} and the bonus of {RateText.Format(rate.BonusBp)}." : "")}",
        _ => "The forecast has no rate for this account yet.",
    };

    /// <summary>For "Needs a look": it says no balance, and stays the same while the rate does.</summary>
    public static string NoLongerFits(string account) => $"{account}: the rate you entered no longer fits its interest";

    public static string Both(PaidRate rate) => $"It has paid about {RateText.Format(rate.RateBp)} since {Month(rate.From)}, and the forecast goes by {RateText.Format(rate.EnteredBp)}.";

    /// <summary>What two people asking at different times are told is the same thing: which rate no longer fits, and since when.</summary>
    public static string Occasion(PaidRate rate) => $"{rate.EnteredBp} {DayText.ForInput(rate.From.ToDay())}";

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
