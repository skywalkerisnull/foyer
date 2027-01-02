using System.Globalization;
using System.Text;
using Foyer.Host.Data;
using Foyer.Host.Files;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.ClosingHome;

/// <summary>
/// Which homes are deleted, kept twice: in the database, and in a place outside it that whoever runs Foyer chooses and that no backup of the database has in it (ADR-0028, section 11). So a backup put back from before a
/// home was deleted is known to have one that's to go again. Nothing is ever taken out of either. Only ids and times are in them, as the names of small files: <c>{home}/20270102t030405z.txt</c>.
/// </summary>
internal sealed class DeletedMarks
{
    public const string Section = "Deleting", UsualFolder = "/var/lib/foyer/deleted", UsualBucket = "foyer-deleted";
    private const string At = "yyyyMMdd't'HHmmss'z'";
    private readonly FileStore? store;
    private readonly string? wrong;

    public DeletedMarks(IConfiguration configuration, IServiceProvider services)
    {
        var said = new ChosenStore.Said(configuration, Section, UsualFolder, UsualBucket);
        var kind = said.Read("Store") ?? VolumeStore.Name;
        var isNamed = said.Read("Store") is not null || said.Read("Folder") is not null;
        if (kind.Equals(DatabaseStore.Name, StringComparison.OrdinalIgnoreCase)) wrong = $"{said.Variable("Store")} can't be the database: this is for knowing what a backup of it doesn't.";
        else if (kind.Equals(VolumeStore.Name, StringComparison.OrdinalIgnoreCase) && !IsKept(said.Read("Folder") ?? UsualFolder)) wrong = isNamed ? $"The folder in {said.Variable("Folder")} isn't there, or goes with the container. It needs a volume of its own." : null;
        else if (ChosenStore.TryMake(said, kind, services, out var made, out var doubt)) store = made;
        else wrong = isNamed ? doubt : null;
    }

    /// <summary>Whether there's a place outside the database.</summary>
    public bool AreOutside => store is not null;

    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> OutsideAsync(CancellationToken ct)
    {
        // Named, and no use: to go on would be to show a home that may be deleted.
        if (wrong is not null) throw new InvalidOperationException($"Foyer can't tell which homes are deleted. {wrong} docs/getting-started.md says how to choose where that's kept.");
        Dictionary<Guid, DateTimeOffset> marks = [];
        if (store is null) return marks;
        await store.CheckAsync(ct);
        await foreach (var file in store.ListAsync(null, ct)) if (Read(file.Name) is { } mark) marks[mark.Home] = marks.TryGetValue(mark.Home, out var before) && before < mark.At ? before : mark.At;
        return marks;
    }

    public async Task AddOutsideAsync(Guid home, DateTimeOffset at, CancellationToken ct)
    {
        if (store is null) return;
        using var words = new MemoryStream(Encoding.UTF8.GetBytes(at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));
        await store.PutAsync(NameOf(home, at), words, "text/plain", ct);
    }

    /// <summary>Each place is told what only the other knew.</summary>
    /// <returns>Every home that's deleted.</returns>
    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> UniteAsync(HomeDbContext db, CancellationToken ct)
    {
        var (outside, inside) = (await OutsideAsync(ct), await db.DeletedHomes.AsNoTracking().ToDictionaryAsync(d => d.Home, d => d.At, ct));
        await db.InsertAllMissingAsync(outside.Where(o => !inside.ContainsKey(o.Key)).Select(o => new DeletedHomeEntity { Home = o.Key, At = o.Value }), ct);
        foreach (var (home, at) in inside.Where(i => !outside.ContainsKey(i.Key))) await AddOutsideAsync(home, at, ct);
        return outside.Concat(inside.Where(i => !outside.ContainsKey(i.Key))).ToDictionary();
    }

    internal static string NameOf(Guid home, DateTimeOffset at) => $"{home:D}/{at.UtcDateTime.ToString(At, CultureInfo.InvariantCulture)}.txt";

    internal static (Guid Home, DateTimeOffset At)? Read(string name) =>
        name.Split('/') is [{ } home, { } file] && Guid.TryParseExact(home, "D", out var id) && file.EndsWith(".txt", StringComparison.Ordinal)
        && DateTimeOffset.TryParseExact(file[..^4], At, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? (id, at) : null;

    /// <summary>In a container, a folder that nothing was put at is the container's own, and is empty again with the next version.</summary>
    private static bool IsKept(string folder) => Directory.Exists(folder)
        && (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true" || IsOnItsOwn(folder, DriveInfo.GetDrives().Select(d => d.Name)));

    /// <param name="mounts">Where anything was put: "/", "/var/lib/foyer/keys".</param>
    internal static bool IsOnItsOwn(string folder, IEnumerable<string> mounts) =>
        mounts.Any(m => m != "/" && (Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + "/").StartsWith(Path.TrimEndingDirectorySeparator(m) + "/", StringComparison.Ordinal));
}
