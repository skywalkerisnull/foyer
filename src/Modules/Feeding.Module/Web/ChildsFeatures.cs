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
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    // As proto/foyer/home/v1 has them.
    private sealed record Listed(List<One>? Features);
    private sealed record One(string Id, bool On, List<Theirs>? Subjects);
    private sealed record Theirs(string Id, bool On);

    /// <summary>Each that's on for the household, and whether it is for this child.</summary>
    /// <param name="Each">Empty when there's nobody to tell the child from: Foyer's settings have all there is to choose.</param>
    public sealed record Found(IReadOnlyList<(Feature Of, bool On)> Each, IReadOnlyList<Feature> OffForAll);

    /// <summary>Null when Foyer doesn't answer.</summary>
    public async Task<Found?> ReadAsync(int baby, CancellationToken ct)
    {
        try
        {
            using var answer = await http.GetAsync("v1/features?part=" + FeedingModule.Id, ct);
            if (!answer.IsSuccessStatusCode || (await answer.Content.ReadFromJsonAsync<Listed>(ct))?.Features is not { } all) return null;
            var known = all.Join(Switches.All.Where(f => f.ForEach), a => a.Id, f => f.Id, (a, f) => (Now: a, Of: f)).ToList();
            var id = FeedingChildren.IdOf(baby);
            return new([.. known.Where(k => k.Now.On).Select(k => (k.Of, k.Now.Subjects?.FirstOrDefault(s => s.Id == id))).Where(k => k.Item2 is not null).Select(k => (k.Of, k.Item2!.On))], [.. known.Where(k => !k.Now.On).Select(k => k.Of)]);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Foyer didn't say which features are on.");
            return null;
        }
    }

    /// <summary>For this child alone. False when it wasn't changed.</summary>
    public async Task<bool> TurnAsync(string feature, int baby, bool on, CancellationToken ct)
    {
        // One of these, and always whose: without a child it would be the whole household's.
        if (!Switches.All.Any(f => f.ForEach && f.Id == feature)) return false;
        try
        {
            using var answer = await http.PutAsJsonAsync("v1/features/" + feature, new { subject = FeedingChildren.IdOf(baby), on }, ct);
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
    public const string At = "/feeding/baby/features";

    public static void MapChildsFeatures(this IEndpointRouteBuilder routes) =>
        routes.MapPost("/baby/features", async ([FromForm] IFormCollection form, FeedingClient api, ChildsFeatures features, HttpContext http, CancellationToken ct) =>
        {
            if (!http.User.IsAdult() || http.User.IsAssistant()) throw new ApiForbiddenException();
            // The switch comes after a hidden "false", which is all there is when it's off.
            var done = await api.WhoseAsync() is { } baby && await features.TurnAsync(form["id"].ToString(), baby, form["on"].LastOrDefault() == "true", ct);
            return Results.LocalRedirect(await api.ToAsync($"/feeding/baby?done={(done ? "feature" : "feature-not")}") + "#features");
        }).WithMetadata(new NoFeatureAttribute("It's where they're turned on."));
}
