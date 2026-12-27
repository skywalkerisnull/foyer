namespace Feeding.Helpers;

/// <summary>
/// Mirrors the JS <c>urgency(mins, amber, red)</c> helper from the v4
/// reference design (docs/claude-design-v4/feeding/project/helpers.jsx):
/// returns one of "ok", "amber", or "red" based on a minutes value and two
/// thresholds. Boundary behaviour: <c>mins == amber</c> -&gt; "amber";
/// <c>mins == red</c> -&gt; "red".
/// </summary>
public static class UrgencyHelper
{
    public const string Ok = "ok";
    public const string Amber = "amber";
    public const string Red = "red";

    public static string Band(int mins, int amber, int red)
    {
        if (mins >= red) return Red;
        if (mins >= amber) return Amber;
        return Ok;
    }
}
