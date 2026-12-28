using Date = Google.Type.Date;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// Reads a request's fields, keeping what is wrong with each so a form can show all of it at once. Call
/// <see cref="ThrowIfInvalid"/> before using what was read.
/// </summary>
/// <param name="prefix">What comes before each field's name, for one of several of the same: <c>changes[0].</c></param>
internal sealed class Fields(string prefix = "")
{
    /// <summary>Ten trillion cents either way: far more than a household has, and sums of a million of them still fit.</summary>
    public const long MaxCents = 10_000_000_000_000;

    public const int EarliestYear = 1900;
    internal const int PlanYears = 10;
    private readonly Dictionary<string, string> errors = [];

    /// <summary>Notes what is wrong with a field; its first error is the one shown.</summary>
    public void Wrong(string field, string message) => errors.TryAdd(prefix + field, message);

    public void ThrowIfInvalid()
    {
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
    }

    /// <summary>One line of text, trimmed. <paramref name="missing"/> is the error when it is empty; null allows that.</summary>
    public string Line(string field, string value, int max, string? missing = null)
    {
        var text = value.Trim();
        if (text.Length == 0 && missing is not null) Wrong(field, missing);
        else if (text.Length > max) Wrong(field, $"Use at most {max} characters.");
        else if (text.Any(char.IsControl)) Wrong(field, "Use one line of ordinary text.");
        return text;
    }

    public long Cents(string field, long value)
    {
        if (value is < -MaxCents or > MaxCents) Wrong(field, "This amount is too large.");
        return value;
    }

    /// <summary>A whole date from 1900 on; null, with an error only when <paramref name="missing"/> is given, when it is left out.</summary>
    public DateOnly? Day(string field, Date? value, string? missing = null)
    {
        if (value is null)
        {
            if (missing is not null) Wrong(field, missing);
            return null;
        }

        if (value.Year is >= EarliestYear and <= 9999 && value.Month is >= 1 and <= 12 && value.Day >= 1 && value.Day <= DateTime.DaysInMonth(value.Year, value.Month))
        {
            return new DateOnly(value.Year, value.Month, value.Day);
        }

        Wrong(field, $"Enter a real date from {EarliestYear} on.");
        return null;
    }

    /// <summary>The same, refusing a date after <paramref name="today"/>.</summary>
    public DateOnly? PastDay(string field, Date? value, DateOnly today, string? missing = null)
    {
        var day = Day(field, value, missing);
        if (day > today) Wrong(field, "This date is in the future.");
        return day;
    }

    /// <summary>A date something is planned for: any from 1900 on, at most ten years after <paramref name="today"/>.</summary>
    public DateOnly? PlanDay(string field, Date? value, DateOnly today, string? missing = null)
    {
        var day = Day(field, value, missing);
        if (day > today.AddYears(PlanYears)) Wrong(field, $"Enter a date in the next {PlanYears} years.");
        return day;
    }

    /// <summary>An id; null, with an error, when it isn't one.</summary>
    public Guid? Id(string field, string value)
    {
        if (Guid.TryParse(value, out var id)) return id;
        Wrong(field, value.Length == 0 ? "Choose one." : "This is not a valid id.");
        return null;
    }

    /// <summary>An id that may be left out.</summary>
    public Guid? OptionalId(string field, string value) => value.Length == 0 ? null : Id(field, value);
}

internal static class ProtoDates
{
    // The contract's week begins with Monday as 1, and .NET's with Sunday as 0.
    public static Google.Type.DayOfWeek ToProto(this DayOfWeek day) => day == DayOfWeek.Sunday ? Google.Type.DayOfWeek.Sunday : (Google.Type.DayOfWeek)day;

    /// <summary>One that isn't given is Monday, as weeks are until someone chooses.</summary>
    public static DayOfWeek ToDay(this Google.Type.DayOfWeek day) => day == Google.Type.DayOfWeek.Unspecified ? DayOfWeek.Monday : (DayOfWeek)((int)day % 7);

    public static Date ToProto(this DateOnly date) => new() { Year = date.Year, Month = date.Month, Day = date.Day };

    public static Date? ToProto(this DateOnly? date) => date is { } d ? d.ToProto() : null;
}
