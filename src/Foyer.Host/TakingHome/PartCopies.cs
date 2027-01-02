using Foyer.Host.Data;
using Foyer.Host.Files;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Http.Features;

namespace Foyer.Host.TakingHome;

/// <summary>
/// Each part's share of a home's copy, as a zip of its own. Only the container a part runs in knows its tables and has its files, so the front asks it, at an address only the front can use, as
/// <see cref="PartsAboutPeople"/> does. It isn't as the person asking: what they may open was seen to when they asked.
/// </summary>
internal sealed class PartCopies(IHttpClientFactory clients, IServiceScopeFactory scopes, ModuleSet modules, FrontProof proof, OwnCall own)
{
    public const string Client = "part-copies";
    public const string Door = "/_part-copies/";

    /// <param name="part">A part's id, or <see cref="ModuleSet.Home"/>.</param>
    /// <returns>From its start. It's gone when it's closed.</returns>
    public async Task<FileStream> OfAsync(string part, CancellationToken ct)
    {
        var copy = FileStore.Spool();
        try
        {
            if (modules.Remote.TryGetValue(part, out var address))
            {
                var path = Door + part;
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, path)) { Content = new ByteArrayContent([]) };
                request.Headers.Add(FrontProof.Header, proof.Make(path, []));
                request.Headers.Add(OwnCall.Header, own.Word());
                using var response = await clients.CreateClient(Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync(ct);
                await body.CopyToAsync(copy, ct);
            }
            else
            {
                await using var scope = scopes.CreateAsyncScope();
                await WriteAsync(scope.ServiceProvider, part, copy, ct);
            }

            copy.Position = 0;
            return copy;
        }
        catch
        {
            await copy.DisposeAsync();
            throw;
        }
    }

    private static async Task WriteAsync(IServiceProvider services, string part, Stream into, CancellationToken ct)
    {
        var tables = services.GetServices<PartTables>().Single(t => t.Schema == part);
        var leaves = part == ModuleSet.Home ? HomesKeptBack.All : services.GetRequiredService<ModuleSet>().Here.Single(m => m.Info.Id == part).KeptBack;
        var files = services.GetServices<IFilesInUse>().Where(f => f.Part == part).Select(f => (services.GetRequiredKeyedService<IFiles>(part), f)).ToList();
        await HomesTables.WriteAsync(part, tables.Schema, tables.Open(services), leaves, files, into, ct);
    }

    /// <summary>In a part's own container. Without a proof there's no such address.</summary>
    public static void MapDoor(WebApplication app, ModuleSet modules)
    {
        if (modules.IsFront) return;
        foreach (var id in modules.Here.Select(m => m.Info.Id))
        {
            app.MapPost(Door + id, async (HttpContext http, FrontProof proof) =>
            {
                if (http.Request.Headers[FrontProof.Header] is not [{ } header] || http.Request.ContentLength is > 0 || !proof.Take(header, http.Request.Path, [])) return Results.NotFound();
                // It's read by the front, and written to its disk, so it's never kept in memory here.
                http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                return Results.Stream(async into => await WriteAsync(http.RequestServices, id, into, http.RequestAborted), "application/zip");
            }).AllowAnonymous().DisableAntiforgery();
        }
    }
}
