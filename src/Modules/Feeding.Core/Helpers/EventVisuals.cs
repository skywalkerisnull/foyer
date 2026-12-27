using Feeding.Models.Events;

namespace Feeding.Helpers;

/// <summary>
/// Visual mapping for generic events on the timeline. Each <see cref="EventCategory"/>
/// gets its own accent so events stand out and read by type at a glance:
/// Milestone = gold, Medical = green, Health = pink, Other = purple. The returned
/// class pairs with the <c>--event-{class}</c> CSS tokens in v4-tokens.css and the
/// per-category marker rules in the ribbon / lane / timeline-row stylesheets.
/// </summary>
public static class EventVisuals
{
    public static string CategoryClass(EventCategory c) => c switch
    {
        EventCategory.Milestone => "milestone",
        EventCategory.Health    => "health",
        EventCategory.Medical   => "medical",
        _                       => "other",
    };
}
