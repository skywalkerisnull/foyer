using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Files;

/// <summary>
/// Where a home's files are in a store (ADR-0028): <c>homes/{home}/{part}/{name}</c>, put there by <see cref="PartFiles"/> and never by a part. Files there before they were named by home stay where they are,
/// at <c>{part}/{name}</c>, and are <see cref="FirstHome"/>'s.
/// </summary>
internal static class HomeFolders
{
    private const string Root = "homes";

    public static string Of(Guid home, string part) => $"{Root}/{home}/{part}";

    /// <summary>A name as it would be without its home: the part's id, then what its rows call it.</summary>
    public static string Without(string name) => name.Split('/', 3) is [Root, _, var rest] ? rest : name;
}

/// <summary>
/// The home there was when files began to be named by home. What's under a part's own name is its, and nobody else's, whichever homes come and go after: so it's written down, once, and never worked out from
/// which home is oldest.
/// </summary>
internal sealed class FirstHome
{
    private const string Mark = "files.first_home";
    private Guid? id;

    public FirstHome() { }

    internal FirstHome(Guid id) => this.id = id;

    public bool Is(Guid home) => home == (id ?? throw new InvalidOperationException("Foyer hasn't started yet: it isn't known whose the files from before are."));

    /// <summary>As a server starts. The first to start with this version writes down the home there is then.</summary>
    public async Task ReadAsync(HomeDbContext db, Guid only, CancellationToken ct)
    {
        // A test says which before it starts.
        if (id is not null) return;
        await db.InsertMissingAsync(new ServerMarkEntity { Id = Mark, Value = only.ToString() }, ct);
        id = Guid.Parse((await db.Set<ServerMarkEntity>().Where(m => m.Id == Mark).Select(m => m.Value).SingleAsync(ct))!);
    }
}
