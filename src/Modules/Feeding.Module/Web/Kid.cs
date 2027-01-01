using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>The child a page or form is about, as it says who: by the same <c>baby</c> the form carries, never by what's been looked at since.</summary>
/// <param name="Name">Nothing for the only child there is, if they've no name yet.</param>
/// <param name="Colour">Null where it isn't shown.</param>
/// <param name="Among">Every child there's a way to from here, this one too, in the order they're shown.</param>
public sealed record Kid(int Id, string Name, string? Colour, DateOnly? Born, bool PutAway, IReadOnlyList<(int Id, string Name, string? Colour, bool Away)> Among)
{
    public string Initial => Name.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(Name).ToUpper(System.Globalization.CultureInfo.CurrentCulture) : "";

    public static async Task<Kid?> OfAsync(FeedingClient api, Ways ways)
    {
        var all = await api.BabiesAsync();
        if (await api.WhoseAsync() is not { } id || all.FirstOrDefault(b => b.Id == id) is not { } baby) return null;
        // One who's put away is there only while it's them who's shown.
        var among = all.Where(b => !b.PutAway || b.Id == id).ToList();
        var shows = ways.ShowsColour(all.Count(b => !b.PutAway));
        string? Colour(Baby b) => shows && ChildColours.Is(b.Colour) ? b.Colour : null;
        string Name(Baby b) => all.Count > 1 ? Words.Name(all, b) : b.Name;
        DateOnly? born = DateOnly.TryParseExact(baby.BirthDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : null;
        return new(id, Name(baby), Colour(baby), born, baby.PutAway, [.. among.Select(b => (b.Id, Name(b), Colour(b), b.PutAway))]);
    }
}
