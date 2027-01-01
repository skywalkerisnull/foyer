using System.Globalization;

namespace Potager.Rules;

/// <param name="Hours">The label's. Null when it doesn't say, or nobody has.</param>
/// <param name="UntilDry">The label says until it's dry.</param>
public readonly record struct SprayedThere(DateTimeOffset At, int? Hours, bool UntilDry);

/// <summary>
/// How long children and pets stay off something that was sprayed, by its label and nothing else. Never that it's safe: once the time's up, nothing is said.
/// </summary>
public static class KeepOff
{
    public const int MostHours = 336;

    /// <summary>Nobody here can see whether it's dry, so it's said for the rest of that day, and for this many hours at least.</summary>
    private const int Least = 6;

    /// <param name="sprays">All that was sprayed there, however long ago.</param>
    /// <param name="ask">Whether to send them to the label when nobody has typed what it says.</param>
    /// <returns>Null when there's nothing to say.</returns>
    public static KeptOffNow? Of(IEnumerable<SprayedThere> sprays, DateTimeOffset now, TimeZoneInfo zone, bool ask = true)
    {
        DateTimeOffset Here(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone);
        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(Here(at).DateTime);
        List<SprayedThere> all = [.. sprays], fresh = [.. all.Where(s => s.At <= now && (Day(s.At) == Day(now) || now - s.At < TimeSpan.FromHours(Least)))];
        var until = all.Where(s => s.Hours is not null).Select(s => (DateTimeOffset?)s.At.AddHours(s.Hours!.Value)).Where(at => at > now).Max();
        // The first day that's clear of it from its first minute.
        DateOnly Free(DateTimeOffset end) => Here(end).TimeOfDay == TimeSpan.Zero ? Day(end) : Day(end).AddDays(1);
        var dry = fresh.Where(s => s.UntilDry).Select(s => (DateOnly?)(Day(s.At.AddHours(Least)) == Day(s.At) ? Day(s.At).AddDays(1) : Free(s.At.AddHours(Least)))).Max();
        var unsaid = ask && fresh.Any(s => s.Hours is null && !s.UntilDry);
        if (until is null && dry is null && !unsaid) return null;
        // Within a week its day is enough.
        var at = until is not { } end ? "" : Here(end) - Here(now) < TimeSpan.FromDays(6) ? SprayRules.Until(Here(end)) : $"{SprayRules.Clock(Here(end))} on {Here(end).ToString("dddd d MMMM", CultureInfo.GetCultureInfo("en-AU"))}";
        DateOnly? clear = until is { } last ? Free(last) : null;
        return new(string.Join(", and until ", new[] { at, dry is null ? "" : "it's dry" }.Where(t => t.Length > 0)), unsaid, dry > clear || clear is null ? dry : clear);
    }

    /// <summary>What to say now, or null for nothing.</summary>
    /// <param name="where">"Back lawn", or empty for a page that's about it.</param>
    public static string? Says(IEnumerable<SprayedThere> sprays, string where, DateTimeOffset now, TimeZoneInfo zone, bool ask = true) => Of(sprays, now, zone, ask)?.ForAll(where);
}

/// <param name="Until">"4 pm on Tuesday, and until it's dry". Empty when nobody has typed what the label says.</param>
/// <param name="Unsaid">The label is to be looked at.</param>
/// <param name="Free">The first whole day it may be walked on. Null when only the label knows.</param>
public sealed record KeptOffNow(string Until, bool Unsaid, DateOnly? Free)
{
    /// <summary>For everyone at home.</summary>
    public string ForAll(string where)
    {
        var off = $"children and pets off{(where.Length == 0 ? "" : " " + where)}";
        return Say($"Keep {off} until ", $"Check the label for how long to keep {off}.");
    }

    /// <summary>For whoever goes there to do a job, beside the job.</summary>
    public string ForWork => Say("It was sprayed: keep off until ", Until.Length > 0 ? "Check the label of the other spray too." : "It was sprayed: check the label for how long to keep off.");

    private string Say(string keep, string check) => string.Join(" ", new[] { Until.Length > 0 ? $"{keep}{Until}." : "", Unsaid ? check : "" }.Where(t => t.Length > 0));
}
