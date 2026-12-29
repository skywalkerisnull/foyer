using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Potager.Contracts.Garden.V1;

namespace Potager.Links;

/// <summary>What's to be said of a plant in the pantry.</summary>
/// <param name="Note">This harvest's.</param>
/// <param name="Newer">Something picked later has already been put there.</param>
/// <param name="Ours">Whether a note that's there is one of this part's own.</param>
public sealed record ForPantry(string Plant, string Note, bool Newer, Func<string, bool> Ours);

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
    private sealed record Item([property: JsonPropertyName("id")] string? Id, [property: JsonPropertyName("name")] string? Name, [property: JsonPropertyName("key"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key,
        [property: JsonPropertyName("location")] string? Location, [property: JsonPropertyName("note")] string? Note, [property: JsonPropertyName("inSeason")] bool InSeason);

    private sealed record List([property: JsonPropertyName("items")] List<Item>? Items);

    /// <summary>Whether to offer it to this person.</summary>
    public async Task<Pantry> StateAsync(ClaimsPrincipal user, CancellationToken ct) => user.IsAssistant() ? Pantry.Unspecified : await parts.StateAsync(Mise, user, ct: ct) switch
    {
        PartState.Ready => Pantry.Ready,
        PartState.NotAnswering => Pantry.NotAnswering,
        _ => Pantry.Unspecified,
    };

    /// <summary>
    /// Says it's in the garden and ready, which the shopping list and "what can we make" go by. Ready only when Mise gave back the item it keeps. A note
    /// someone wrote themselves stays, and where something newer has been put there already nothing changes.
    /// </summary>
    public async Task<Pantry> PutAsync(ClaimsPrincipal user, ForPantry what, CancellationToken ct)
    {
        if (await StateAsync(user, ct) is var state && state != Pantry.Ready) return state;
        try
        {
            using var asked = await http.GetAsync(Items, ct);
            if (No(asked) is { } no) return no;
            var there = (await asked.Content.ReadFromJsonAsync<List>(ct))?.Items?.FirstOrDefault(i => i is { Id.Length: > 0, Location: Garden } && i.Key == Key(what.Plant));
            if (there is not null && what.Newer) return Pantry.Ready;
            var item = new Item(there?.Id, there?.Name ?? what.Plant, null, Garden, there?.Note is { Length: > 0 } note && !what.Ours(note) ? note : what.Note, true);
            using var put = there is null ? await http.PostAsJsonAsync(Items, item, ct) : await http.PutAsJsonAsync($"{Items}/{Uri.EscapeDataString(there.Id!)}", item, ct);
            // Removed from the pantry since it was read: that's for trying again, which adds it.
            if (there is not null && put.StatusCode == HttpStatusCode.NotFound) return Pantry.NotAnswering;
            if (No(put) is { } refused) return refused;
            return await put.Content.ReadFromJsonAsync<Item>(ct) is { Id.Length: > 0 } ? Pantry.Ready : Pantry.NotAnswering;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Mise didn't take a harvest.");
            return Pantry.NotAnswering;
        }
    }

    /// <summary>Says it isn't ready after all, on an item with a note of ours: anyone else's is theirs. Whether Mise now has none of ours that says it is.</summary>
    public async Task<bool> NotReadyAsync(ClaimsPrincipal user, string plant, Func<string, bool> ours, CancellationToken ct)
    {
        if (await StateAsync(user, ct) != Pantry.Ready) return false;
        try
        {
            using var asked = await http.GetAsync(Items, ct);
            if (No(asked) is not null || (await asked.Content.ReadFromJsonAsync<List>(ct))?.Items is not { } items) return false;
            var there = items.FirstOrDefault(i => i is { Id.Length: > 0, Location: Garden } && i.Key == Key(plant));
            if (there is not { InSeason: true }) return true;
            if (!ours(there.Note ?? "")) return false;
            using var put = await http.PutAsJsonAsync($"{Items}/{Uri.EscapeDataString(there.Id!)}", there with { Key = null, InSeason = false }, ct);
            return put.StatusCode == HttpStatusCode.NotFound || No(put) is null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Mise wasn't told that something can't be picked.");
            return false;
        }
    }

    /// <summary>What an answer that isn't a yes comes to. Not found is how a part that's off, or closed to them, answers.</summary>
    private Pantry? No(HttpResponseMessage answer)
    {
        if (answer.IsSuccessStatusCode) return null;
        log.LogWarning("Mise answered a harvest with {Status}.", (int)answer.StatusCode);
        return answer.StatusCode switch
        {
            HttpStatusCode.NotFound => Pantry.Unspecified,
            HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests => Pantry.NotAnswering,
            >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError => Pantry.Refused,
            _ => Pantry.NotAnswering,
        };
    }

    /// <summary>The key Mise gives a name, by its rule: lower case, single spaces, the last word singular.</summary>
    internal static string Key(string name)
    {
        var words = name.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0) words[^1] = One(words[^1]);
        return string.Join(' ', words);
    }

    private static string One(string word)
    {
        bool Ends(string with) => word.EndsWith(with, StringComparison.Ordinal);
        if (word.Length <= 3 || Ends("sses")) return word;
        if (Ends("ies")) return word[..^3] + "y";
        if (Ends("oes") || Ends("ches") || Ends("shes")) return word[..^2];
        return Ends("s") && !Ends("ss") && !Ends("us") ? word[..^1] : word;
    }
}
