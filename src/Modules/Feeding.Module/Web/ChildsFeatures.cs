using System.Net.Http.Json;
using System.Text.Json;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Web;

/// <summary>What of Feeding is on for one child, on that child's page. Kept, checked and written down by Foyer: it's asked as the person, so its rules decide who may.</summary>
public sealed class ChildsFeatures(HttpClient http, ILogger<ChildsFeatures> log)
{
    /// <summary>The child's page waits for this, and is of use without it.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    // As proto/foyer/home/v1/settings.proto has them.
    private sealed record Listed(List<One>? Settings);
    private sealed record One(string Id, string? Value, List<Theirs>? Subjects);
    private sealed record Theirs(string Id, string? Value, string? Chosen, bool YoursToChange);

    /// <param name="Chosen">What was chosen for this child: null while they go by everyone's.</param>
    public sealed record OneOfTheirs(Feature Of, bool On, string? Chosen, bool MayChange);

    /// <summary>Each that's on for the household, and whether it is for this child.</summary>
    /// <param name="Each">Empty when there's nobody to tell the child from: Foyer's settings have all there is to choose.</param>
    public sealed record Found(IReadOnlyList<OneOfTheirs> Each, IReadOnlyList<Feature> OffForAll);

    /// <summary>Null when Foyer doesn't answer.</summary>
    public async Task<Found?> ReadAsync(int baby, CancellationToken ct)
    {
        try
        {
            using var answer = await http.GetAsync("v1/settings", ct);
            if (!answer.IsSuccessStatusCode || (await answer.Content.ReadFromJsonAsync<Listed>(ct))?.Settings is not { } all) return null;
            var known = all.Join(Switches.All.Where(f => f.ForEach), a => a.Id, f => f.Id, (a, f) => (Now: a, Of: f)).ToList();
            var id = FeedingChildren.IdOf(baby);
            return new([.. known.Where(k => k.Now.Value == "true").SelectMany(k => (k.Now.Subjects ?? []).Where(s => s.Id == id).Select(s => new OneOfTheirs(k.Of, s.Value == "true", s.Chosen, s.YoursToChange)))], [.. known.Where(k => k.Now.Value != "true").Select(k => k.Of)]);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Foyer didn't say which features are on.");
            return null;
        }
    }

    /// <summary>For this child alone. False when it wasn't changed.</summary>
    public Task<bool> TurnAsync(string feature, int baby, bool on, CancellationToken ct) =>
        SaveAsync(feature, () => http.PutAsJsonAsync("v1/settings/" + feature, new { subject = FeedingChildren.IdOf(baby), value = on ? "true" : "false" }, ct), ct);

    /// <summary>Goes by everyone's again, unless something else has been chosen since the page was shown.</summary>
    public Task<bool> AsEveryoneAsync(string feature, int baby, string seen, CancellationToken ct) =>
        SaveAsync(feature, () => http.PostAsJsonAsync($"v1/settings/{feature}:reset", new { subject = FeedingChildren.IdOf(baby), chosen = seen }, ct), ct);

    private async Task<bool> SaveAsync(string feature, Func<Task<HttpResponseMessage>> save, CancellationToken ct)
    {
        // One of these, and always whose: without a child it would be the whole household's.
        if (!Switches.All.Any(f => f.ForEach && f.Id == feature)) return false;
        try
        {
            using var answer = await save();
            if (!answer.IsSuccessStatusCode) log.LogWarning("Foyer answered a child's feature with {Status}.", (int)answer.StatusCode);
            return answer.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Foyer didn't take a child's feature.");
            return false;
        }
    }
}

internal static class ChildsFeaturesEndpoints
{
    public const string At = "/feeding/baby/features", AsEveryone = At + "/reset";

    public static void MapChildsFeatures(this IEndpointRouteBuilder routes)
    {
        // The switch comes after a hidden "false", which is all there is when it's off.
        routes.MapPost("/baby/features", ([FromForm] IFormCollection form, FeedingClient api, ChildsFeatures features, HttpContext http, CancellationToken ct) =>
            SaveAsync(api, http, form["id"].ToString(), baby => features.TurnAsync(form["id"].ToString(), baby, form["on"].LastOrDefault() == "true", ct))).WithMetadata(Why);
        routes.MapPost("/baby/features/reset", ([FromForm] IFormCollection form, FeedingClient api, ChildsFeatures features, HttpContext http, CancellationToken ct) =>
            SaveAsync(api, http, form["id"].ToString(), baby => features.AsEveryoneAsync(form["id"].ToString(), baby, form["seen"].ToString(), ct))).WithMetadata(Why);
    }

    private static NoFeatureAttribute Why => new("It's where they're turned on.");

    private static async Task<IResult> SaveAsync(FeedingClient api, HttpContext http, string feature, Func<int, Task<bool>> save)
    {
        if (!http.User.IsAdult() || http.User.IsAssistant()) throw new ApiForbiddenException();
        if (await api.WhoseAsync() is { } baby && await save(baby)) return Results.LocalRedirect(await api.ToAsync("/feeding/baby?done=feature") + "#features");
        // Its address says that it was refused, and which, as Foyer's own settings do: js/foyer.js then goes to why, and so does the browser without it.
        var row = Switches.All.Any(f => f.ForEach && f.Id == feature) ? RowOf(feature) : "";
        return Results.LocalRedirect(await api.ToAsync("/feeding/baby?done=feature-not&refused=" + row) + (row.Length > 0 ? $"#{row}-wrong" : "#features"));
    }

    /// <summary>What its row on the child's page is called by.</summary>
    public static string RowOf(string feature) => "on-" + feature[(FeedingModule.Id.Length + 1)..];
}
