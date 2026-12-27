using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Potager.Contracts.Garden.V1;

namespace Potager.Links;

/// <summary>
/// The garden's one link to Mise: what's been picked, put in its pantry. Mise is asked through its API as the person, and only when it's there for them. The
/// harvest is always saved before this is called, and nothing here can undo it.
/// </summary>
public sealed class MisePantry(HttpClient http, IParts parts, ILogger<MisePantry> log)
{
    private const string Mise = "mise", Items = "mise/v1/pantry-items", Garden = "PANTRY_LOCATION_GARDEN";

    /// <summary>For each call, so a page waits twice this at most.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    // As proto/mise/pantry/v1/pantry.proto has them.
    private sealed record Item([property: JsonPropertyName("id")] string? Id, [property: JsonPropertyName("name")] string? Name, [property: JsonPropertyName("location")] string? Location,
        [property: JsonPropertyName("note")] string? Note, [property: JsonPropertyName("inSeason")] bool InSeason);

    private sealed record List([property: JsonPropertyName("items")] List<Item>? Items);

    /// <summary>Whether to offer it to this person.</summary>
    public async Task<Pantry> StateAsync(ClaimsPrincipal user, CancellationToken ct) => user.IsAssistant() ? Pantry.Unspecified : await parts.StateAsync(Mise, user, ct: ct) switch
    {
        PartState.Ready => Pantry.Ready,
        PartState.NotAnswering => Pantry.NotAnswering,
        _ => Pantry.Unspecified,
    };

    /// <summary>
    /// Says it's in the garden and ready, which the shopping list and "what can we make" go by. Ready only when Mise said so. Doing it again changes
    /// the note and no more; a note someone wrote themselves is left alone.
    /// </summary>
    public async Task<Pantry> PutAsync(ClaimsPrincipal user, string plant, string picked, CancellationToken ct)
    {
        if (await StateAsync(user, ct) is var state && state != Pantry.Ready) return state;
        try
        {
            using var asked = await http.GetAsync(Items, ct);
            asked.EnsureSuccessStatusCode();
            var there = (await asked.Content.ReadFromJsonAsync<List>(ct))?.Items?.FirstOrDefault(i => i is { Id: not null, Location: Garden, Name: { } name } && Same(name, plant));
            var item = new Item(there?.Id, there?.Name ?? plant, Garden, there?.Note is { Length: > 0 } note && !note.StartsWith("Picked ", StringComparison.Ordinal) ? note : picked, true);
            using var put = there is null ? await http.PostAsJsonAsync(Items, item, ct) : await http.PutAsJsonAsync($"{Items}/{Uri.EscapeDataString(there.Id!)}", item, ct);
            put.EnsureSuccessStatusCode();
            return Pantry.Ready;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Mise didn't take a harvest.");
            return Pantry.NotAnswering;
        }
    }

    /// <summary>Whether two names are one thing but for its plural. Mise decides for itself; this only finds a note worth keeping.</summary>
    internal static bool Same(string a, string b) => One(a) == One(b);

    private static string One(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        return n.EndsWith("ies", StringComparison.Ordinal) ? n[..^3] + "y" : n.EndsWith("oes", StringComparison.Ordinal) ? n[..^2] : n.EndsWith('s') && !n.EndsWith("ss", StringComparison.Ordinal) ? n[..^1] : n;
    }
}
