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

    /// <summary>What to say now, or null for nothing.</summary>
    /// <param name="where">"Back lawn", or empty for a page that's about it.</param>
    /// <param name="ask">Whether to send them to the label when nobody has typed what it says.</param>
    public static string? Says(IEnumerable<SprayedThere> sprays, string where, DateTimeOffset now, TimeZoneInfo zone, bool ask = true)
    {
        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        List<SprayedThere> all = [.. sprays], fresh = [.. all.Where(s => s.At <= now && (Day(s.At) == Day(now) || now - s.At < TimeSpan.FromHours(Least)))];
        var until = all.Where(s => s.Hours is not null).Select(s => (DateTimeOffset?)s.At.AddHours(s.Hours!.Value)).Max();
        var (dry, unsaid) = (fresh.Any(s => s.UntilDry), ask && fresh.Any(s => s.Hours is null && !s.UntilDry));
        var keep = $"Keep children and pets off{(where.Length == 0 ? "" : " " + where)} until ";
        List<string> says = [];
        if (until > now)
        {
            var (at, here) = (TimeZoneInfo.ConvertTime(until.Value, zone), TimeZoneInfo.ConvertTime(now, zone));
            // Within a week its day is enough.
            says.Add($"{keep}{(at - here < TimeSpan.FromDays(6) ? SprayRules.Until(at) : $"{SprayRules.Clock(at)} on {at.ToString("dddd d MMMM", CultureInfo.GetCultureInfo("en-AU"))}")}{(dry ? ", and until it's dry" : "")}.");
        }
        else if (dry) says.Add(keep + "it's dry.");
        if (unsaid) says.Add($"Check the label for how long to keep children and pets off{(where.Length == 0 ? "" : " " + where)}.");
        return says.Count == 0 ? null : string.Join(" ", says);
    }
}
