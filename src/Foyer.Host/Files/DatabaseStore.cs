using System.Runtime.CompilerServices;
using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Files;

/// <summary>Foyer's own database, for whoever wants one thing to back up. A table by itself, that nothing else ever reads or joins to. A file is held in memory whole on its way in and out.</summary>
internal sealed class DatabaseStore(IServiceScopeFactory scopes, TimeProvider clock) : FileStore
{
    public const string Name = "database";

    public override string Kind => Name;

    protected override Task KeepAsync(string name, Stream content, string type, CancellationToken ct) => AskAsync(async db =>
    {
        var bytes = new byte[content.Length - content.Position];
        await content.ReadExactlyAsync(bytes, ct);
        return await db.UpsertAsync(new FileEntity { Name = name, Type = type, Size = bytes.Length, Bytes = bytes, KeptAt = clock.GetUtcNow() }, ct);
    });

    protected override Task<KeptFile?> ReadAsync(string name, CancellationToken ct) => AskAsync(async db =>
        await db.Files.Where(f => f.Name == name).Select(f => new { f.Type, f.Bytes }).FirstOrDefaultAsync(ct) is { } found ? new KeptFile(new MemoryStream(found.Bytes, writable: false), found.Type, found.Bytes.Length) : null);

    protected override Task DropAsync(string name, CancellationToken ct) => AskAsync(db => db.Files.Where(f => f.Name == name).ExecuteDeleteAsync(ct));

    protected override async IAsyncEnumerable<StoredFile> AllAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var file in await AskAsync(db => db.Files.Where(f => f.Name.StartsWith(prefix)).OrderBy(f => f.Name).Select(f => new StoredFile(f.Name, f.Size)).ToListAsync(ct))) yield return file;
    }

    protected override Task ReadyAsync(CancellationToken ct) => AskAsync(db => db.Files.Select(f => f.Name).FirstOrDefaultAsync(ct));

    private async Task<T> AskAsync<T>(Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }
}
