using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Foyer;

/// <summary>
/// What's in force of a <see cref="Setting"/> for someone (ADR-0019). It's in memory, so ask each time it's needed, and never keep it in a constant, a timer or a client. A change is seen within a few
/// seconds in every container. What's missing or can't be read is passed over: it never throws for a value, only for a setting no part declares.
/// </summary>
public interface ISettings
{
    T Get<T>(Setting<T> setting, Whom whom = default);
}

/// <summary>
/// For whom a setting is asked, and in which home (ADR-0028): always the one it's being done for (<see cref="CurrentHome"/>), so that one can't be asked about from another. Nothing said is that
/// home. Where nobody has said which home it is, there's no answer: it fails, and never takes the only one there is. What's set for all of Foyer alone needs none.
/// </summary>
public readonly struct Whom
{
    private Guid? InHome { get; init; }
    /// <summary>The sign-in's subject, as <see cref="INotifier"/> uses.</summary>
    public string? SignIn { get; private init; }
    /// <summary>One of what a part looks after, as <see cref="FeatureSubject"/> has it.</summary>
    public string? Subject { get; private init; }
    /// <summary>The request a device made, for the few settings that are a screen's.</summary>
    public HttpRequest? Device { get; private init; }
    /// <summary>Foyer itself, whatever a home has chosen. It has no home.</summary>
    public bool IsPlatform { get; private init; }

    public static Whom Home => new() { InHome = CurrentHome.Id };
    public static Whom Platform => new() { IsPlatform = true };

    /// <summary>Someone signed in. Nobody in particular is the home.</summary>
    public static Whom Person(ClaimsPrincipal user) => new() { InHome = CurrentHome.Id, SignIn = SubjectOf(user) };
    public static Whom Person(string signIn) => new() { InHome = CurrentHome.Id, SignIn = signIn };
    /// <summary>A child, or whatever else a part looks after: not someone who signs in.</summary>
    public static Whom For(string subject) => new() { InHome = CurrentHome.Id, Subject = subject };
    /// <summary>Whoever is asking, on what they're asking with.</summary>
    public static Whom Asking(HttpContext context) => new() { InHome = CurrentHome.Id, SignIn = SubjectOf(context.User), Device = context.Request };

    /// <summary>The home whose answer it is, or null when it's Foyer's own. It fails where it's a home's and nobody has said which.</summary>
    public Guid? HomeOf(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return IsPlatform || setting.Lowest == SettingLevel.Platform ? null : InHome ?? CurrentHome.Id;
    }

    private static string? SubjectOf(ClaimsPrincipal user) => Said("sub", user) ?? Said(ClaimTypes.NameIdentifier, user);
    private static string? Said(string claim, ClaimsPrincipal user) => user.FindFirst(claim)?.Value.Trim() is { Length: > 0 } said ? said : null;
}
