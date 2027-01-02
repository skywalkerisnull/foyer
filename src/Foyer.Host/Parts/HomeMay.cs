using System.Collections.Frozen;

namespace Foyer.Host.Parts;

/// <summary>What the installation lets a home do, said from outside it (docs/design/homes-apart.md, 12a). Kept as one row of <c>home.server_marks</c>, and none is everything.</summary>
/// <param name="Without">The parts it may not have, by id.</param>
/// <param name="OnlyLook">It may read everything and change nothing.</param>
public sealed record HomeMay(FrozenSet<string> Without, bool OnlyLook)
{
    private const string Looks = "only-look", No = "without:";

    public const string WithheldSays = "Not available for this home. Whoever runs Foyer decides this. What you've recorded is kept.";
    public const string LookSays = "This home can only be looked at for now. Nothing can be added or changed. Whoever runs Foyer decides this.";

    public static readonly HomeMay Everything = new([], false);

    /// <summary>The id of its row.</summary>
    public static string MarkOf(Guid home) => $"may:{home:D}";

    /// <summary>One that can't be read is a mistake, and doesn't take anything from anyone: a word not known is passed over.</summary>
    public static HomeMay Read(string? kept)
    {
        var words = (kept ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? Everything : new(words.Where(w => w.StartsWith(No, StringComparison.Ordinal)).Select(w => w[No.Length..]).ToFrozenSet(StringComparer.Ordinal), words.Contains(Looks));
    }

    /// <summary>As it's kept, or null for everything.</summary>
    public string? Kept => this is { OnlyLook: false, Without.Count: 0 } ? null : string.Join(' ', (string[])[.. OnlyLook ? [Looks] : (string[])[], .. Without.Order(StringComparer.Ordinal).Select(w => No + w)]);
}
