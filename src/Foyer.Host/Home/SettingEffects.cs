using System.Security.Claims;
using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>What a setting's or feature's own part says a change to it would do (<see cref="ISaysWhatChanges"/>).</summary>
/// <param name="Unchecked">It may have something to say and couldn't be asked.</param>
internal sealed record SettingEffect(string Says = "", string Link = "", string LinkTitle = "", bool Unchecked = false)
{
    public const string NotChecked = "Couldn't check what this changes.";
    private static readonly SettingEffect Nothing = new();

    /// <param name="change">What's in force, and what would be after the change: not always what was asked for, as the home's off is off for each child.</param>
    public static async Task<SettingEffect> OfAsync(PartsGateway gateway, ClaimsPrincipal user, string part, Setting setting, (string Now, string Then) change, string? subject, CancellationToken ct) =>
        // What Foyer's own delete is counted by itself.
        !setting.AsksFirst || part == ModuleSet.Home || change.Now == change.Then ? Nothing : Of(await gateway.ChangesAsync(user, part, new(setting.Id, change.Then, subject), ct));

    /// <param name="asked">Empty when the part wasn't asked, as it's turned off: a change does nothing there now.</param>
    public static SettingEffect Of(IReadOnlyList<FromPart<PartsGateway.Said>> asked) =>
        asked.Count == 0 ? Nothing : asked[0].Answer is not { } said ? new(Unchecked: true) : said.Of is { } of ? new(of.Says, of.Link ?? "", of.LinkTitle ?? "") : Nothing;

    /// <summary>Whether to ask before it's done.</summary>
    /// <param name="told">What the page they've just gone on from said, empty when it couldn't be checked; or null when there was no such page.</param>
    public static bool Asks(string says, bool isUnchecked, string? told) => isUnchecked ? told is null : says.Length > 0 && Even(says) != Even(told);

    /// <summary>A browser sends a line's end its own way.</summary>
    private static string? Even(string? said) => said?.ReplaceLineEndings("\n");
}
