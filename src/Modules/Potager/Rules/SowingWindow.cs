namespace Potager.Rules;

/// <summary>The months something can be started in, both included. August to January goes over the new year.</summary>
public readonly record struct SowingWindow(int From, int To)
{
    /// <summary>How close its end has to be for "the last weeks", unless the home has it otherwise.</summary>
    public const int LastWeeks = 21;

    /// <summary>Null when the months aren't both known.</summary>
    public static SowingWindow? Of(int? from, int? to) => from is >= 1 and <= 12 && to is >= 1 and <= 12 ? new(from.Value, to.Value) : null;

    /// <summary>It never closes: January to December, or any other twelve months in a row.</summary>
    public bool AllYear => To % 12 + 1 == From;

    public bool Has(int month) => From <= To ? month >= From && month <= To : month >= From || month <= To;

    /// <summary>The run of days it's open for around <paramref name="on"/>; null when it's closed then, or never closes.</summary>
    public (DateOnly First, DateOnly Last)? Around(DateOnly on)
    {
        if (AllYear || !Has(on.Month)) return null;
        var opened = on.Month >= From ? on.Year : on.Year - 1;
        var closes = From <= To ? opened : opened + 1;
        return (new(opened, From, 1), new(closes, To, DateTime.DaysInMonth(closes, To)));
    }

    /// <summary>The day it next opens; null when it's open.</summary>
    public DateOnly? Opens(DateOnly on) => Has(on.Month) ? null : new(From > on.Month ? on.Year : on.Year + 1, From, 1);

    /// <summary>Open now, and closing within that many days.</summary>
    public bool IsLastWeeks(DateOnly on, int days = LastWeeks) => Around(on) is { } open && open.Last.DayNumber - on.DayNumber < days;
}
