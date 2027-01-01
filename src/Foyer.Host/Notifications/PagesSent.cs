using Foyer.Host.Home;

namespace Foyer.Host.Notifications;

/// <summary>
/// Pages people send to their own phones, or to each other (ADR-0018, section 10): an iPhone never opens a link in Foyer on the Home Screen, and a notification does. How many each has lately sent is
/// counted here, in the front, which is the only one that sends them.
/// </summary>
internal sealed class PagesSent(SettingsReader settings, TimeProvider clock)
{
    /// <summary>What another sends. One's own is sent whether this is on or not.</summary>
    public static NotificationKind Kind { get; } = new("page_sent", "Someone sends you a page", "When another adult at home sends you one of Foyer's pages. What you send to your own phone always comes.", GoodFor: TimeSpan.FromHours(12), ListedFor: TimeSpan.FromDays(3));

    public static Setting<int> AnHour { get; } = Setting.Number("home.pages_sent", "Home:PagesSent", "Pages one person sends to phones", "An hour, to their own and to other people's together.", 30, 5, 200)
        with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Measure = "an hour", Group = "How fast requests may come" };

    private readonly Dictionary<Guid, Queue<DateTimeOffset>> lately = [];
    private readonly Lock counting = new();

    /// <summary>Whether they may send one now, and counts it.</summary>
    public bool Take(Guid person)
    {
        var (now, most) = (clock.GetUtcNow(), settings.Get(AnHour));
        lock (counting)
        {
            foreach (var (who, sent) in lately)
            {
                while (sent.TryPeek(out var first) && now - first >= TimeSpan.FromHours(1)) sent.Dequeue();
                if (sent.Count == 0) lately.Remove(who);
            }

            if (!lately.TryGetValue(person, out var theirs)) lately[person] = theirs = new();
            if (theirs.Count >= most) return false;
            theirs.Enqueue(now);
            return true;
        }
    }
}
