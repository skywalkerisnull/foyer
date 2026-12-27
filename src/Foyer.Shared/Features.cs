using System.Security.Claims;

namespace Foyer;

/// <summary>
/// Something in a part the household can turn off, listed in <see cref="ModuleInfo.Switches"/> (ADR-0012). Off, it's hidden and takes nothing new; nothing of it is deleted.
/// It isn't who may do something: that's a <see cref="Permission"/>.
/// </summary>
/// <param name="Id">The part's id and a name, in lower case: "feeding.solids". What's chosen is kept by it, so it never changes.</param>
/// <param name="Title">"Solids". A refusal says it too: "Solids is turned off in Foyer's settings."</param>
/// <param name="Description">What it is, and what won't be seen without it where that could matter.</param>
/// <param name="On">Until somebody chooses.</param>
/// <param name="ForEach">Whether it can also be turned off for one of what the part looks after (<see cref="IFeatureSubjects"/>).</param>
public sealed record Feature(string Id, string Title, string Description, bool On = true, bool ForEach = false)
{
    /// <summary>Where the household's answer is in configuration, as any setting's is. Ask <see cref="IFeatures"/> rather than read it.</summary>
    public string Key => "Features:" + Id;
}

/// <summary>What a part has features for: Feeding's children. Registered by the part where it runs, once, when any of its features is <see cref="Feature.ForEach"/>. Asked only as an adult who can open the part.</summary>
public interface IFeatureSubjects
{
    string Module { get; }

    /// <summary>What one is called: "child".</summary>
    string Noun { get; }

    Task<IReadOnlyList<FeatureSubject>> GetAsync(ClaimsPrincipal user, CancellationToken ct);
}

/// <param name="Id">Lower-case letters, digits and dashes, 80 at most. Never given to another, even once this one is gone.</param>
public sealed record FeatureSubject(string Id, string Name)
{
    public static bool IsId(string? id) => id is { Length: > 0 and <= 80 } && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
}

/// <summary>Whether a feature is on now: a change is seen within a few seconds, in any container. An id no part lists throws, so a typing mistake never reads as on or off.</summary>
public interface IFeatures
{
    /// <summary>For the household.</summary>
    bool On(string feature);

    /// <summary>For one of what the part looks after: on for the household, and not turned off for this one. One that isn't <see cref="Feature.ForEach"/> is the household's answer.</summary>
    bool On(string feature, string subject);
}

/// <summary>For a part whose subject is gone for good: what was chosen for it goes too.</summary>
public interface IFeatureChoices
{
    Task ForgetAsync(string module, string subject, CancellationToken ct);
}

/// <summary>
/// On a page, an API's method or its class, or an address of the part's (<c>.WithMetadata(new NeedsFeatureAttribute("feeding.solids"))</c>). While it's off for the household a page answers
/// 404 and the API FAILED_PRECONDITION, but only to someone who could otherwise have it. One subject's own answer is for the part to ask of <see cref="IFeatures"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class NeedsFeatureAttribute(string feature) : Attribute
{
    public string Feature { get; } = feature;
}
