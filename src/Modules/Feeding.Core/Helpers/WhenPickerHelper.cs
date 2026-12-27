namespace Feeding.Helpers;

/// <summary>
/// Shared helper for the v4 "When" segmented picker (Now / 5 min ago /
/// 15 min ago / Custom). Resolves the picker state to a UTC instant.
///
/// Custom is parsed as a local HH:mm value and converted to UTC via
/// <see cref="DateTime.ToUniversalTime"/>. Failure to parse silently
/// falls back to <c>DateTime.UtcNow</c>.
/// </summary>
public static class WhenPickerHelper
{
    public static DateTime ResolveUtc(string when, string customTime)
    {
        var nowUtc = DateTime.UtcNow;
        return when switch
        {
            "5"      => nowUtc.AddMinutes(-5),
            "15"     => nowUtc.AddMinutes(-15),
            "Custom" => CombineCustomTime(nowUtc, customTime),
            "custom" => CombineCustomTime(nowUtc, customTime),
            _        => nowUtc,
        };
    }

    private static DateTime CombineCustomTime(DateTime nowUtc, string customTime)
    {
        if (TimeSpan.TryParse(customTime, out var t))
        {
            var local = DateTime.SpecifyKind(DateTime.Today.Add(t), DateTimeKind.Local);
            return local.ToUniversalTime();
        }
        return nowUtc;
    }
}
