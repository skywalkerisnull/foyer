using Prospera.Contracts.V1;
using Prospera.Server.Loans;
using PaidRate = Prospera.Forecasting.Checks.PaidRate;

namespace Prospera.Server.Savings;

/// <summary>The rate and bonus in an account's terms. Without terms there are no rates.</summary>
internal sealed record EnteredTerms(IReadOnlyList<EnteredRate> Rates, int BonusBp, BonusRule Bonus)
{
    public static readonly EnteredTerms None = new([], 0, BonusRule.Never);

    /// <summary>What the bonus adds in a month that earns it.</summary>
    public int Added => Bonus is BonusRule.Always or BonusRule.WhenBalanceGrew ? BonusBp : 0;

    /// <summary>The earliest also counts before its date, as in the forecast.</summary>
    public int? On(DateOnly night) => Rates.Count == 0 ? null : (Rates.Any(r => r.From <= night) ? Rates.Where(r => r.From <= night).MaxBy(r => r.From) : Rates.MinBy(r => r.From)).RateBp;
}

/// <summary>What an account has paid, beside its terms and what somebody has answered already.</summary>
/// <param name="EnteredBp">What the terms give for the last night, with the bonus when they count one then.</param>
/// <param name="UseBp">The rate that accepting enters, without the bonus. Null when it can't be.</param>
internal sealed record PaidRateComparison(PaidRateState State, int? EnteredBp, int? UseBp)
{
    /// <summary>While a rate keeps moving, how many times as far as no longer fits it goes from what was last answered before it is said again. The setting's own words say so too.</summary>
    public const int SaidAgain = 5;

    /// <param name="canUse">Whether the forecast takes a rate for this account.</param>
    /// <param name="answered">The rate somebody last used, undid or dismissed.</param>
    /// <param name="limitBp">How far out a rate no longer fits.</param>
    public static PaidRateComparison Of(PaidRate paid, EnteredTerms terms, bool canUse, EnteredRate? answered, int limitBp)
    {
        if (!canUse) return new(PaidRateState.OnlyTold, null, null);
        int? use = paid.RateBp >= terms.Added ? paid.RateBp - terms.Added : null;
        if (terms.On(paid.Through) is not { } rate) return new(IsAnswered() ? PaidRateState.Dismissed : PaidRateState.Offered, null, use);

        var entered = rate + terms.Added;
        // A bonus that is only earned when the balance grows may well not have been.
        if (terms.Bonus == BonusRule.WhenBalanceGrew && Math.Abs(paid.RateBp - rate) < Math.Abs(paid.RateBp - entered)) entered = rate;
        // Somebody who has entered a rate from since then knows more than these payments.
        if (Math.Abs(paid.RateBp - entered) < limitBp || terms.Rates.Any(r => r.From > paid.From && r.From.AddMonths(1) > paid.Through)) return new(PaidRateState.Fits, entered, null);
        return new(IsAnswered() ? PaidRateState.Dismissed : PaidRateState.Differs, entered, use);

        // It is asked about again once the account has paid another rate since, even if that is over. While it moves nearly every month, one answer is
        // until it stays or has gone much further: another each month would be a nuisance.
        bool IsAnswered() => (answered is { } told && paid.Moving.Count > 1 && told.From >= paid.Moving[1].From && Math.Abs(paid.RateBp - told.RateBp) < SaidAgain * limitBp) || IsTheSame();
        bool IsTheSame() => answered is { } told && Math.Abs(paid.RateBp - told.RateBp) < limitBp && !paid.Earlier.Any(e => e.From > told.From && Math.Abs(e.RateBp - told.RateBp) >= limitBp);
    }

    /// <summary>
    /// Since when it is one thing to be told of: from the rate's first night, or while it moves from the first month of that, or from the last that was
    /// as far again from the one it was said for.
    /// </summary>
    public static DateOnly SaidSince(PaidRate paid, int limitBp) => paid.Moving.Count < 2 ? paid.From
        : paid.Moving.Skip(2).Aggregate(paid.Moving[1], (said, next) => Math.Abs(next.RateBp - said.RateBp) >= SaidAgain * limitBp ? next : said).From;

    /// <summary>The rates with this one from the first night it was paid for. Those from before stay, and those from while it was paid go.</summary>
    public static IReadOnlyList<EnteredRate> Taking(IReadOnlyList<EnteredRate> rates, DateOnly from, int useBp)
    {
        List<EnteredRate> kept = [.. rates.Where(r => r.From < from).OrderBy(r => r.From)];
        if (kept.Count == 0 || kept[^1].RateBp != useBp) kept.Add(new(from, useBp));
        return kept;
    }
}
