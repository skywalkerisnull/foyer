namespace Foyer;

/// <summary>The live pages open in this container.</summary>
public interface ILivePages
{
    /// <summary>The homes that have any.</summary>
    IReadOnlyCollection<Guid> Homes { get; }
}

/// <summary>
/// Who hears of a change on a live page: the connections of one home (ADR-0028, step 7). Foyer puts each in its home's group as it connects, in every hub, by the home of the sign-in it was opened with. A part never does so itself,
/// and never by what a page says. It tells <see cref="Mine"/>, or a group of its own with the home in the name.
/// </summary>
public static class LiveGroups
{
    /// <summary>Every live page of a home, in the hub that's asked.</summary>
    public static string Of(Guid home) => $"home:{home:N}";

    /// <summary>Some of this home's, by a name of the part's.</summary>
    public static string Mine(string name) => $"{Of(CurrentHome.Id)}:{name}";
}
