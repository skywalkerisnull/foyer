using System.Text;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Files;

/// <summary>Whose the files in a store are, as far as this Foyer can tell.</summary>
internal enum Whose
{
    /// <summary>Its own: files may be put there, and those no row names removed.</summary>
    Ours,

    /// <summary>There are files, no mark, and none that this database names.</summary>
    Unknown,

    /// <summary>Another Foyer has marked it.</summary>
    Anothers,
}

/// <summary>
/// The mark that says whose a store is (ADR-0024): a small file holding an id this home's database made once. A second Foyer, or one on a new database, given the same store would take every file there for one that nothing names.
/// So in a store that isn't its own it puts nothing, as the owner would remove it, and removes nothing. A database brought back from a backup has the id in it, and knows its store again.
/// </summary>
internal sealed class StoreMark(ChosenStore chosen, IServiceScopeFactory scopes, Homes homes, TimeProvider clock)
{
    /// <summary>A part's files are all in folders of their own, so none can be called this.</summary>
    public const string Name = "foyer-mark.txt";

    /// <summary>How long a search that found nothing of ours is believed: it reads the whole list.</summary>
    private static readonly TimeSpan Searched = TimeSpan.FromHours(6);

    private volatile bool ours;
    private DateTimeOffset? searched;

    /// <summary>Whether it may be written to, by what was last found.</summary>
    public async Task<bool> IsOursAsync(CancellationToken ct) => ours || await LookAsync(ct) == Whose.Ours;

    /// <summary>Reads the mark. When there's none, a store with nothing in it is marked as ours, and so is one with a file this database names: it has just been copied to, or was filled before there were marks.</summary>
    public async Task<Whose> LookAsync(CancellationToken ct)
    {
        var store = chosen.Store ?? throw new InvalidOperationException("There's no store to look at.");
        var found = await FindAsync(store, ct);
        ours = found == Whose.Ours;
        return found;
    }

    private async Task<Whose> FindAsync(FileStore store, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var mine = await OfHomeAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), ct);
        if (await ReadAsync(store, ct) is { } mark) return mark == mine ? Whose.Ours : Whose.Anothers;
        if (searched is { } at && clock.GetUtcNow() - at < Searched) return Whose.Unknown;

        var named = await NamedAsync(ct);
        var (any, known) = (false, false);
        await foreach (var file in store.ListAsync(null, ct))
        {
            if (file.Name == Name) continue;
            any = true;
            if (known = named.Contains(HomeFolders.Without(file.Name))) break;
        }

        if (any && !known)
        {
            searched = clock.GetUtcNow();
            return Whose.Unknown;
        }

        await WriteAsync(store, mine, ct);
        // Another may have found it empty at the same moment. Whichever wrote last has it.
        return await ReadAsync(store, ct) == mine ? Whose.Ours : Whose.Anothers;
    }

    /// <summary>Every file that a row of any home names, with its part before it. Each home is asked by itself: one that was left out would have its files taken for nobody's, and removed.</summary>
    public async Task<HashSet<string>> NamedAsync(CancellationToken ct)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var home in homes.All)
        {
            using var here = CurrentHome.Be(home);
            await using var scope = scopes.CreateAsyncScope();
            foreach (var part in scope.ServiceProvider.GetServices<IFilesInUse>()) named.UnionWith((await part.NamesAsync(ct)).Select(n => $"{part.Part}/{n}"));
        }

        return named;
    }

    /// <summary>This home's own, made the first time it's asked for.</summary>
    public static async Task<string> OfHomeAsync(HomeDbContext db, CancellationToken ct)
    {
        if (await db.FilesMark.Select(m => (Guid?)m.Mark).SingleOrDefaultAsync(ct) is not { } mark)
        {
            await db.InsertMissingAsync(new FilesMarkEntity { Id = FilesMarkEntity.Only, Mark = Guid.NewGuid() }, ct);
            mark = await db.FilesMark.Select(m => m.Mark).SingleAsync(ct);
        }

        return mark.ToString();
    }

    /// <summary>What a store is marked with; null when it isn't. Anything else in that file is somebody else's mark.</summary>
    public static async Task<string?> ReadAsync(FileStore store, CancellationToken ct)
    {
        await using var file = await store.OpenAsync(Name, ct);
        if (file is null) return null;
        using var said = new StreamReader(file.Content, Encoding.UTF8);
        var words = new char[100];
        return new string(words, 0, await said.ReadBlockAsync(words, ct)).Trim();
    }

    public static Task WriteAsync(FileStore store, string mark, CancellationToken ct) => store.PutAsync(Name, new MemoryStream(Encoding.UTF8.GetBytes(mark)), "text/plain", ct);

    /// <summary>For whoever runs Foyer. What to do about it is said beside this.</summary>
    public static string Words(Whose whose, string store) => whose switch
    {
        Whose.Anothers => $"The store \u201c{store}\u201d holds another Foyer\u2019s files, so this one adds nothing to it and removes nothing.",
        Whose.Unknown => $"The store \u201c{store}\u201d holds files from before that this Foyer doesn\u2019t know, so it adds nothing and removes nothing.",
        _ => "",
    };
}
