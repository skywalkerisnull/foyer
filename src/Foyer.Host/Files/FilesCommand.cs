using System.Security.Cryptography;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;

namespace Foyer.Host.Files;

/// <summary>
/// <c>files copy --from volume --to s3</c>: everything in one store copied to another, both told of by the same variables Foyer reads. It deletes nothing, and what's there already and the same is left, so it can be run again
/// after stopping half way and once more just before the change.
/// </summary>
internal static class FilesCommand
{
    private const string How = "To copy every file from one store to another: files copy --from <store> --to <store>, each of them volume, s3, azure or database.";

    public static async Task<int> RunAsync(string[] args, TextWriter say, CancellationToken ct = default)
    {
        var (from, to) = args switch { ["copy", "--from", var f, "--to", var t] => (f, t), ["copy", "--to", var t, "--from", var f] => (f, t), _ => ("", "") };
        if (from.Length == 0 || to.Length == 0)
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
        return await CopyAsync(from, to, host.Services.GetRequiredService<IConfiguration>(), host.Services, say, ct);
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

        var (copied, already, bytes) = (0, 0, 0L);
        try
        {
            await both[0].CheckAsync(ct);
            await both[1].CheckAsync(ct);
            Dictionary<string, long> there = [];
            await foreach (var file in both[1].ListAsync(null, ct)) there[file.Name] = file.Size;
            // Listed whole first: a page of a list can't be asked for long after the one before it.
            List<StoredFile> all = [];
            await foreach (var file in both[0].ListAsync(null, ct)) all.Add(file);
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
