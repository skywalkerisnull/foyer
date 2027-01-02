using Foyer.Host.Data;
using Foyer.Host.Files;
using Foyer.Host.Parts;
using Foyer.Host.TakingHome;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.ClosingHome;

/// <summary>Deletes a home's share of each part, where that part runs, as <see cref="PartCopies"/> reads it. A part does it only for a home that's marked, whoever asks.</summary>
internal sealed class PartDeletes(IHttpClientFactory clients, IServiceScopeFactory scopes, ModuleSet modules, FrontProof proof, OwnCall own)
{
    public const string Door = "/_part-deletes/";
    private const string Look = "/look", Go = "/go";

    /// <summary>Why a part's share can't be deleted; nothing when it can.</summary>
    public Task<IReadOnlyList<string>> LookAsync(string part, CancellationToken ct) => AskAsync<IReadOnlyList<string>>(part, Look, LookAsync, ct);

    /// <summary>Its files, then its rows.</summary>
    /// <returns>How many rows.</returns>
    public Task<long> DeleteAsync(string part, CancellationToken ct) => AskAsync(part, Go, DeleteAsync, ct);

    private async Task<T> AskAsync<T>(string part, string what, Func<IServiceProvider, string, CancellationToken, Task<T>> here, CancellationToken ct)
    {
        if (!modules.Remote.TryGetValue(part, out var address))
        {
            await using var scope = scopes.CreateAsyncScope();
            return await here(scope.ServiceProvider, part, ct);
        }

        var path = Door + part + what;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, path)) { Content = new ByteArrayContent([]) };
        request.Headers.Add(FrontProof.Header, proof.Make(path, []));
        request.Headers.Add(OwnCall.Header, own.Word());
        using var response = await clients.CreateClient(PartCopies.Client).SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new HttpRequestException("It said nothing.");
    }

    private static Task<IReadOnlyList<string>> LookAsync(IServiceProvider services, string part, CancellationToken ct) =>
        HomesRows.LookAsync(services.GetServices<PartTables>().Single(t => t.Schema == part).Open(services), part, ct);

    private static async Task<long> DeleteAsync(IServiceProvider services, string part, CancellationToken ct)
    {
        var home = CurrentHome.Id;
        if (!await services.GetRequiredService<HomeDbContext>().DeletedHomes.AnyAsync(d => d.Home == home, ct)) throw new InvalidOperationException("That home isn't marked as deleted.");
        // While the rows still say which there are. One that's gone already is no matter.
        foreach (var inUse in services.GetServices<IFilesInUse>().Where(f => f.Part == part))
        {
            var files = services.GetRequiredKeyedService<IFiles>(part);
            var names = (await inUse.NamesAsync(ct)).Concat(await inUse.Db.Set<FileToRemoveEntity>().Select(f => f.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            if (names.Count > 0 && !files.AreKept) throw new FilesAwayException("Files aren't kept here, and its records name some.");
            foreach (var name in names) await files.RemoveAsync(name, ct);
        }

        return await HomesRows.DeleteAsync(services.GetServices<PartTables>().Single(t => t.Schema == part).Open(services), part, ct);
    }

    /// <summary>In a part's own container. Without a proof there's no such address.</summary>
    public static void MapDoor(WebApplication app, ModuleSet modules)
    {
        if (modules.IsFront) return;
        foreach (var id in modules.Here.Select(m => m.Info.Id))
        {
            Map(Look, LookAsync);
            Map(Go, DeleteAsync);

            void Map<T>(string what, Func<IServiceProvider, string, CancellationToken, Task<T>> here) => app.MapPost(Door + id + what, async (HttpContext http, FrontProof proof) =>
                http.Request.Headers[FrontProof.Header] is [{ } header] && http.Request.ContentLength is not > 0 && proof.Take(header, http.Request.Path, []) ? Results.Json(await here(http.RequestServices, id, http.RequestAborted)) : Results.NotFound())
                .AllowAnonymous().DisableAntiforgery();
        }
    }
}
