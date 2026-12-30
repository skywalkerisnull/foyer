using Prospera.Forecasting;
using Prospera.Forecasting.Checks;

namespace Prospera.UnitTests.Forecasting;

/// <summary>When an invented bank pays.</summary>
public enum PaidOn
{
    /// <summary>On the 1st, for the month before.</summary>
    First,
    /// <summary>On the last day, that night included.</summary>
    LastNightIncluded,
    /// <summary>On the last weekday, for the nights before it.</summary>
    LastWeekday,
    /// <summary>On the first weekday, for the calendar month before.</summary>
    FirstWeekday,
    /// <summary>On the 15th, for the nights since the last.</summary>
    Fifteenth,
}

/// <summary>An invented bank's savings account, which works out its interest night by night by itself and not by the engine's sum.</summary>
/// <param name="Rates">The base rate, in basis points.</param>
/// <param name="BonusBp">On top, in the months it is earned.</param>
/// <param name="Missed">The months, counted from the first, that the bonus isn't earned.</param>
/// <param name="CapCents">Above this much the rate is <paramref name="AboveBp"/>, bonus and all. Null for no tiers.</param>
/// <param name="Moves">What goes in and out.</param>
internal sealed record InventedSavings(PaidOn PaidOn, long Opening, IReadOnlyList<RateStep> Rates, IReadOnlyList<Entry> Moves, int Months = 8, int BonusBp = 0, IReadOnlyList<int>? Missed = null, bool BonusApart = false,
    long? CapCents = null, int AboveBp = 0, bool RoundsDaily = false, bool LeapYears = false)
{
    public static readonly DateOnly Opened = new(2026, 1, 1);

    public IReadOnlyList<Entry> Paid { get; private set; } = [];
    public DateOnly LastPaid { get; private set; }
    /// <summary>What the last month's balance earns a year on average, with the bonus and the rate at its end.</summary>
    public decimal TrueBp { get; private set; }

    /// <summary>The rate with its bonus, below any cap, on the day somebody looks.</summary>
    public int NowBp => Rates.Last(r => r.From <= LastPaid.AddDays(3) || r == Rates[0]).RateBp + BonusBp;

    /// <summary>What the bank says that it holds at the end of a day.</summary>
    public Entry BankOn(DateOnly day) => new(day, Opening + Moves.Concat(Paid).Where(e => e.On <= day).Sum(e => e.Cents));

    /// <param name="banks">The bank's own balances; on the last day when none are given.</param>
    public PaidRecords Records(long wrongBy = 0, IReadOnlyList<DateOnly>? doubtful = null, IReadOnlyList<Entry>? stated = null, IReadOnlyList<Entry>? banks = null) =>
        new(new(Sample.Cash, Opened, Opening + wrongBy, [.. Moves.Where(m => m.On <= LastPaid), .. Paid], null, stated), Paid, doubtful ?? [], LastPaid.AddDays(3), banks ?? [BankOn(LastPaid)]);

    public InventedSavings Run()
    {
        var (paid, balance, accrued, bonus, night) = (new List<Entry>(), Opening, 0m, 0m, Opened);
        var (held, nights) = (0m, 0);
        for (var month = 0; month < Months; month++)
        {
            var on = Day(Opened.AddMonths(month));
            // The first night that the next payment is for.
            var until = PaidOn switch { PaidOn.LastNightIncluded => on.AddDays(1), PaidOn.FirstWeekday => Opened.AddMonths(month + 1), _ => on };
            (held, nights) = (0m, 0);
            var early = 0L;
            for (; night < until; night = night.AddDays(1))
            {
                balance += Moves.Where(m => m.On == night).Sum(m => m.Cents) + early;
                early = 0;
                if (paid.Count > 0 && PaidOn == PaidOn.FirstWeekday) balance += paid.Where(p => p.On == night).Sum(p => p.Cents);
                var rate = Rates.Last(r => r.From <= night || r == Rates[0]).RateBp;
                accrued += Round(Earns(balance, rate, 0) / (LeapYears && DateTime.IsLeapYear(night.Year) ? 366 : 365));
                bonus += Round((Earns(balance, rate, BonusBp) - Earns(balance, rate, 0)) / 365);
                (held, nights) = (held + balance, nights + 1);
            }

            var earned = Missed?.Contains(month) != true;
            var (cents, more) = ((long)decimal.Round(accrued, MidpointRounding.AwayFromZero), earned ? (long)decimal.Round(bonus, MidpointRounding.AwayFromZero) : 0);
            if (!BonusApart || more == 0) paid.Add(new(on, cents + more));
            else paid.AddRange([new(on, cents), new(on, more)]);
            if (PaidOn != PaidOn.FirstWeekday) balance += cents + more;
            (accrued, bonus) = (0, 0);
        }

        (Paid, LastPaid) = ([.. paid.Where(p => p.Cents > 0)], paid[^1].On);
        var average = held / nights;
        TrueBp = average <= 0 ? 0 : Earns(average, Rates.Last(r => r.From < night || r == Rates[0]).RateBp, BonusBp) / average * 10_000;
        return this;

        decimal Round(decimal cents) => RoundsDaily ? decimal.Round(cents, MidpointRounding.AwayFromZero) : cents;
    }

    private decimal Earns(decimal balance, int rate, int more) => balance <= 0 ? 0
        : CapCents is { } cap && balance > cap ? (cap * (rate + more) + (balance - cap) * Math.Min(AboveBp, rate + more)) / 10_000m : balance * (rate + more) / 10_000m;

    private DateOnly Day(DateOnly month)
    {
        var (next, last) = (month.AddMonths(1), month.AddMonths(1).AddDays(-1));
        while (PaidOn == PaidOn.LastWeekday && last.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) last = last.AddDays(-1);
        while (PaidOn == PaidOn.FirstWeekday && next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) next = next.AddDays(1);
        return PaidOn switch { PaidOn.First or PaidOn.FirstWeekday => next, PaidOn.Fifteenth => month.AddDays(14), _ => last };
    }
}
