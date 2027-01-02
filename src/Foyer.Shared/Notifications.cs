namespace Foyer;

/// <summary>
/// One kind of notification a part sends, listed in its <see cref="ModuleInfo.Notifications"/>. Each is its own switch for each person.
/// </summary>
/// <param name="Id">Its name within the part: "start_by". People's choices are kept by it, so it never changes.</param>
/// <param name="DefaultOn">For someone who never said.</param>
/// <param name="Lead">For one that comes ahead of its day: how long before, until a person says otherwise.</param>
/// <param name="Urgent">Wakes a sleeping phone: something is happening now.</param>
/// <param name="GoodFor">How long it's worth delivering to a phone that's off; an hour when not said.</param>
/// <param name="ListedFor">
/// How long it stays on a person's list under the bell; <paramref name="GoodFor"/> when not said, and never more than <see cref="MostListed"/>. Zero for what's only news, or is waiting
/// (<see cref="IAttention"/>) anyway: that goes to phones alone.
/// </param>
/// <param name="Feature">The feature it's part of: off for the household, it's sent to nobody. For one subject the part asks <see cref="IFeatures"/>.</param>
public sealed record NotificationKind(string Id, string Title, string Description, bool DefaultOn = true, NotificationLead? Lead = null, bool Urgent = false, TimeSpan? GoodFor = null, string? Feature = null, TimeSpan? ListedFor = null)
{
    /// <summary>
    /// Sent to a phone in quiet hours too, because somebody set its time (a meal, a medicine, a timer), somebody's waiting for an answer, or by morning it's too late (a frost). Everything else waits,
    /// and is told once when they're over.
    /// </summary>
    public bool AnyHour { get; init; }

    public static readonly TimeSpan MostListed = TimeSpan.FromDays(7);

    /// <summary>How long one is listed, zero when it isn't.</summary>
    public TimeSpan Listed => TimeSpan.FromTicks(Math.Min((ListedFor ?? GoodFor ?? TimeSpan.FromHours(1)).Ticks, MostListed.Ticks));
}

public sealed record NotificationLead(int DaysBefore, TimeOnly Time)
{
    public const int MaxDays = 7;
}

/// <param name="Path">Where a tap goes, within Foyer: "/mise/plan".</param>
/// <param name="Tag">One with the tag of another still showing replaces it, on the phone and on the list. No words: it's kept as it is.</param>
/// <param name="About">
/// What it's about, as an id and never words: "job:4f…", 120 characters at most. While an <see cref="AttentionItem"/> from the same part has the same one, that's listed
/// instead: it's current. Needed to withdraw it, and to be told what became of it (<see cref="IHearsBack"/>).
/// </param>
/// <param name="Occasion">
/// Which time round: the day it's due, say. No words, and 120 characters at most. With the same one as the <see cref="AttentionItem"/>, clearing either clears both. So one said ahead of its
/// day needs another: whoever clears "due tomorrow" still wants to see it tomorrow.
/// </param>
public sealed record Notice(string Title, string Body, string Path, string Tag, string? About = null, string? Occasion = null)
{
    public const int LongestAbout = 120;
}

/// <summary>Someone to tell of a kind of thing: their sign-in's subject, how long before they want it, and who they are in <see cref="IPeople"/>.</summary>
public sealed record Listener(string Subject, NotificationLead? Lead, Guid PersonId);

/// <summary>
/// Tells people things for a part, wherever it runs. People are named by their sign-in's subject, and only those the part is open to are ever told. Each is put on
/// their list under the bell, and sent to their phones when they have the kind on.
/// </summary>
public interface INotifier
{
    /// <summary>Who to tell of this kind now, with or without a phone: Foyer decides about phones as it sends. Empty while the part is off, so a part can skip working out what's due.</summary>
    Task<IReadOnlyList<Listener>> ListenersAsync(string module, NotificationKind kind, CancellationToken ct);

    /// <summary>
    /// Tells one person, once: the same kind, <paramref name="about"/> and due time is never told again, across restarts and
    /// containers. Returns whether this call did. When a container stopped as it was sending one, the next call about it sends it, for as long as the part still asks.
    /// </summary>
    Task<bool> SendOnceAsync(string module, NotificationKind kind, string subject, string about, DateTimeOffset due, Notice notice, CancellationToken ct);

    /// <summary>
    /// Takes what was told about something (<see cref="Notice.About"/>) off everyone's list: it's done, or no longer so. Every occasion of it, unless one is given. It's for whoever has just told
    /// people and finds it's no longer so: a change that makes it so uses <see cref="TakenBack"/>, which a stop can't lose. It never fails, only logs it. Withdrawing what isn't there does nothing.
    /// </summary>
    Task WithdrawAsync(string module, string about, string? occasion = null, CancellationToken ct = default);

    /// <summary>Withdraws what a part's changes took back. Not called by parts: saving the change does (<see cref="TakenBack"/>).</summary>
    /// <param name="module">Whose.</param>
    /// <param name="just">Saved a moment ago, so whatever has been told of them goes. Null for all that a stop left: what was told after the change was told again, and stays.</param>
    /// <param name="ct">Stops it.</param>
    Task TakenBackAsync(string module, IReadOnlyCollection<Guid>? just, CancellationToken ct);
}

/// <summary>
/// For a part that wants to know what a person did with something it told them of or has waiting for them. Register one, and say so in <see cref="ModuleInfo.HearsBack"/>. It's called where the
/// part runs, soon afterwards.
/// <para>Clearing means "I've seen it", never "it's done": a part changes no record because of it, marks no job done, no medicine given and no payment made. It isn't permission either:
/// do only what that person could do by hand.</para>
/// <para>The same news can arrive twice, so doing it again must change nothing. When this throws it's tried again, for a day.</para>
/// </summary>
public interface IHearsBack
{
    string Module { get; }

    Task HeardAsync(HeardBack news, CancellationToken ct);
}

/// <param name="Id">The same each time this news arrives.</param>
/// <param name="Subject">The person: their sign-in's subject, as <see cref="INotifier"/> uses.</param>
/// <param name="Kind">The kind they were told by; null for something that was only waiting.</param>
/// <param name="About">As the part gave it. Things without one aren't told of.</param>
/// <param name="Occasion">As the part gave it, or empty.</param>
public sealed record HeardBack(Guid Id, string Subject, Did What, string? Kind, string About, string Occasion, DateTimeOffset At);

public enum Did
{
    /// <summary>Took this one thing off their list.</summary>
    Cleared = 1,

    /// <summary>Emptied their list, this among the rest: they may not have read it.</summary>
    ClearedWithAll = 2,

    PutBack = 3,

    /// <summary>Opened what they were told, from the list or their phone. Never said of something that's waiting, whose link is an ordinary one.</summary>
    Opened = 4,
}
