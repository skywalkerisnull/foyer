namespace Foyer;

/// <summary>
/// One kind of notification a part sends, listed in its <see cref="ModuleInfo.Notifications"/>. Each is its own switch for each person.
/// </summary>
/// <param name="Id">Its name within the part: "start_by". People's choices are kept by it, so it never changes.</param>
/// <param name="DefaultOn">For someone who never said.</param>
/// <param name="Lead">For one that comes ahead of its day: how long before, until a person says otherwise.</param>
/// <param name="Urgent">Wakes a sleeping phone: something is happening now.</param>
/// <param name="GoodFor">How long it's worth delivering to a phone that's off; an hour when not said.</param>
/// <param name="Feature">The feature it's part of: off for the household, it's sent to nobody. For one subject the part asks <see cref="IFeatures"/>.</param>
public sealed record NotificationKind(string Id, string Title, string Description, bool DefaultOn = true, NotificationLead? Lead = null, bool Urgent = false, TimeSpan? GoodFor = null, string? Feature = null);

public sealed record NotificationLead(int DaysBefore, TimeOnly Time)
{
    public const int MaxDays = 7;
}

/// <param name="Path">Where a tap goes, within Foyer: "/mise/plan".</param>
/// <param name="Tag">One with the tag of another still showing replaces it.</param>
public sealed record Notice(string Title, string Body, string Path, string Tag);

/// <summary>Someone who'd get a kind of notification: their sign-in's subject, and how long before they want it.</summary>
public sealed record Listener(string Subject, NotificationLead? Lead);

/// <summary>
/// Sends notifications for a part, wherever it runs. People are named by their sign-in's subject. Only those with a device on, the
/// kind on, and the part open to them ever get one.
/// </summary>
public interface INotifier
{
    /// <summary>Who'd get this kind now. Empty while the part is off, so a part can skip working out what's due.</summary>
    Task<IReadOnlyList<Listener>> ListenersAsync(string module, NotificationKind kind, CancellationToken ct);

    /// <summary>
    /// Sends to one person, once: the same kind, <paramref name="about"/> and due time is never sent again, across restarts and
    /// containers. Returns whether this call sent it.
    /// </summary>
    Task<bool> SendOnceAsync(string module, NotificationKind kind, string subject, string about, DateTimeOffset due, Notice notice, CancellationToken ct);
}
