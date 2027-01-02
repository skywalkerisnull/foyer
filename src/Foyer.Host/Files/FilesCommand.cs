using System.Security.Cryptography;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Files;

/// <summary>
/// <c>files copy --from volume --to s3</c>: everything in one store copied to another, both told of by the same variables Foyer reads. It deletes nothing, and what's there already and the same is left, so it can be run again
/// after stopping half way and once more just before the change. <c>files claim</c>: says that the files in the store in use are this Foyer's (<see cref="StoreMark"/>).
/// </summary>
internal static class FilesCommand
{
    private const string How = "To copy every file from one store to another: files copy --from <store> --to <store>, each of them volume, s3, azure or database.\nTo say that the files in the store in use are this Foyer's own: files claim";

    public static async Task<int> RunAsync(string[] args, TextWriter say, CancellationToken ct = default)
    {
        var (from, to) = args switch { ["copy", "--from", var f, "--to", var t] => (f, t), ["copy", "--to", var t, "--from", var f] => (f, t), _ => ("", "") };
        var claim = args is ["claim"];
        if (!claim && (from.Length == 0 || to.Length == 0))
        {
            await say.WriteLineAsync(How);
            return 2;
        }

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        // Its answer is what it says. A library's own log might repeat an address.
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(_ => Pipeline.DataSource(builder.Configuration));
        builder.Services.AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema);
        using var host = builder.Build();
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        // Files in the database are a home's, as its other rows are.
        using var home = await OneAsync(host.Services, ct) is { } one ? CurrentHome.Be(one) : CurrentHome.None();
        return claim ? await ClaimAsync(configuration, host.Services, say, ct) : await CopyAsync(from, to, configuration, host.Services, say, ct);
    }

    internal static async Task<int> ClaimAsync(IConfiguration configuration, IServiceProvider services, TextWriter say, CancellationToken ct)
    {
        var chosen = new ChosenStore(configuration, services, Microsoft.Extensions.Logging.Abstractions.NullLogger<ChosenStore>.Instance);
        if (chosen.Store is not { } store)
        {
            await say.WriteLineAsync($"{chosen.Doubt} Nothing was changed.");
            return 2;
        }

        if (await MarkAsync(services, say, ct) is not { } mine) return 1;
        try
        {
            await store.CheckAsync(ct);
            var was = await StoreMark.ReadAsync(store, ct);
            if (was == mine)
            {
                await say.WriteLineAsync($"The store {store.Kind} is this Foyer's already. Nothing was changed.");
                return 0;
            }

            var files = 0;
            await foreach (var file in store.ListAsync(null, ct)) files += file.Name == StoreMark.Name ? 0 : 1;
            await StoreMark.WriteAsync(store, mine, ct);
            await say.WriteLineAsync($"The store {store.Kind}, with {files} files, is this Foyer's now. {(was is null ? "" : "It was another's, which adds nothing to it from now on. ")}Files that nothing here names are removed once they've been left for as long as removed photos are kept, usually 30 days.");
            return 0;
        }
        catch (FilesAwayException e)
        {
            await say.WriteLineAsync($"{e.Message} Nothing was changed.");
            return 1;
        }
    }

    /// <summary>The home there is. Null when the database can't say, which is told of when it's asked for the mark.</summary>
    private static async Task<Guid?> OneAsync(IServiceProvider services, CancellationToken ct)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<HomeDbContext>().Households.OrderBy(h => h.CreatedAt).ThenBy(h => h.Id).Select(h => (Guid?)h.Id).FirstOrDefaultAsync(ct);
        }
        catch (Exception e) when (e is System.Data.Common.DbException or ArgumentException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>This home's own mark. Null, and said, when the database can't give it.</summary>
    private static async Task<string?> MarkAsync(IServiceProvider services, TextWriter say, CancellationToken ct)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            return await StoreMark.OfHomeAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), ct);
        }
        catch (Exception e) when (e is System.Data.Common.DbException or ArgumentException or TimeoutException)
        {
            await say.WriteLineAsync("The database didn't answer, or this version of Foyer hasn't been started on it yet. Nothing was changed.");
            return null;
        }
    }

    internal static async Task<int> CopyAsync(string from, string to, IConfiguration configuration, IServiceProvider services, TextWriter say, CancellationToken ct)
    {
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            await say.WriteLineAsync("Those are the same store. Nothing was copied.");
            return 2;
        }

        List<FileStore> both = [];
        foreach (var kind in (string[])[from, to])
        {
            if (!ChosenStore.TryMake(kind, configuration, services, out var store, out var doubt))
            {
                await say.WriteLineAsync($"{doubt} Nothing was copied.");
                return 2;
            }

            both.Add(store);
        }

        if (await MarkAsync(services, say, ct) is not { } mine) return 1;
        var (copied, already, bytes) = (0, 0, 0L);
        try
        {
            await both[0].CheckAsync(ct);
            await both[1].CheckAsync(ct);
            Dictionary<string, long> there = [];
            await foreach (var file in both[1].ListAsync(null, ct)) if (file.Name != StoreMark.Name) there[file.Name] = file.Size;
            // Listed whole first: a page of a list can't be asked for long after the one before it.
            List<StoredFile> all = [];
            await foreach (var file in both[0].ListAsync(null, ct)) if (file.Name != StoreMark.Name) all.Add(file);

            // Never in among another's: whoever has that store would remove them, or this Foyer would remove theirs.
            var mark = await StoreMark.ReadAsync(both[1], ct);
            if (mark is null ? there.Keys.Except(all.Select(f => f.Name)).Any() : mark != mine)
            {
                await say.WriteLineAsync($"{both[1].Kind} holds {(mark is null ? $"files that aren't in {both[0].Kind}" : "another Foyer's files")}. Give this Foyer a bucket or folder of its own there. Nothing was copied.");
                return 2;
            }

            // Marked before the first file, so that it's this Foyer's however far this gets.
            if (mark is null) await StoreMark.WriteAsync(both[1], mine, ct);
            await say.WriteLineAsync($"{all.Count} files in {both[0].Kind}.");
            foreach (var file in all)
            {
                await using var content = FileStore.Spool();
                string type;
                await using (var found = await both[0].OpenAsync(file.Name, ct))
                {
                    // Removed since.
                    if (found is null) continue;
                    type = found.Type;
                    await found.Content.CopyToAsync(content, ct);
                }

                content.Position = 0;
                var (size, sum) = (content.Length, await SHA256.HashDataAsync(content, ct));
                if (there.TryGetValue(file.Name, out var has) && has == size && await IsAsync(both[1], file.Name, type, size, sum, ct))
                {
                    already++;
                    continue;
                }

                content.Position = 0;
                await both[1].PutAsync(file.Name, content, type, ct);
                if (!await IsAsync(both[1], file.Name, type, size, sum, ct))
                {
                    await say.WriteLineAsync($"{file.Name} isn't the same in {both[1].Kind} as it is in {both[0].Kind}. {copied} files were copied before it. Nothing was deleted: run this again.");
                    return 1;
                }

                (copied, bytes) = (copied + 1, bytes + size);
                if (copied % 100 == 0) await say.WriteLineAsync($"{copied} copied so far.");
            }
        }
        catch (FilesAwayException e)
        {
            await say.WriteLineAsync($"{e.Message} {copied} files were copied before that. Nothing was deleted: run this again.");
            return 1;
        }
        catch (Exception e) when (e is IOException or System.Net.Http.HttpRequestException or Npgsql.NpgsqlException)
        {
            // In the middle of reading one.
            await say.WriteLineAsync($"It stopped in the middle of a file ({e.GetType().Name}). {copied} files were copied before that. Nothing was deleted: run this again.");
            return 1;
        }

        await say.WriteLineAsync($"{copied} files copied to {both[1].Kind}, {bytes / 1048576.0:0.0} MB, each checked. {already} were there already. Nothing was deleted from {both[0].Kind}.");
        await say.WriteLineAsync($"Now set FOYER_FILES_STORE={both[1].Kind} and start Foyer again.");
        return 0;
    }

    private static async Task<bool> IsAsync(FileStore store, string name, string type, long size, byte[] sum, CancellationToken ct)
    {
        await using var found = await store.OpenAsync(name, ct);
        if (found is null || found.Size != size || found.Type != type) return false;
        return (await SHA256.HashDataAsync(found.Content, ct)).AsSpan().SequenceEqual(sum);
    }
}
