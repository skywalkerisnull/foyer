using System.Text.RegularExpressions;

namespace Foyer.UnitTests;

/// <summary>Every question goes through the one pool and a context that says the home (ADR-0028, section 4). What opens a connection in another way is here with its reason.</summary>
public sealed partial class OneWayToTheDatabaseTests
{
    private static readonly Dictionary<string, string> Opens = new()
    {
        ["Foyer.Shared/ModuleDatabase.cs"] = "the one pool, and what's outside it: the owner's, for migrations",
        ["Foyer.Host/Infrastructure/DatabaseCommand.cs"] = "turns the policies off, as the owner",
        ["Foyer.Shared/ContainersSignal.cs"] = "listens for as long as Foyer runs, with no home",
        ["Modules/Prospera/Data/ProsperaDatabase.cs"] = "an extension, as the owner",
    };

    /// <summary>A context's own connection: a command made on it by hand says nothing, unless CommandOfItsOwn made it.</summary>
    private static readonly Dictionary<string, string> Reaches = new()
    {
        ["Foyer.Shared/Data/SaysTheHome.cs"] = "what says it",
        ["Foyer.Shared/Data/Upserts.cs"] = "for the types of its values alone: the command itself is never sent",
        ["Foyer.Shared/ModuleDatabase.cs"] = "the owner's, which turns the policies on",
        ["Modules/Feeding.Module/Api/Turns.cs"] = "handed on to other contexts of the same part, which each say it",
    };

    /// <summary>Files kept in the database are the installation's, as another store's are: no filter and no policy is on them, and only a file's name says whose it is (<c>PartFiles</c>).</summary>
    private static readonly Dictionary<string, string> ReadsFiles = new()
    {
        ["Foyer.Host/Data/FileEntities.cs"] = "what a row is",
        ["Foyer.Host/Data/HomeDbContext.cs"] = "where it's kept",
        ["Foyer.Host/Files/DatabaseStore.cs"] = "the store",
    };

    [Fact]
    public void Only_the_store_reads_files_kept_in_the_database() => Same(ReadsFiles.Keys, KeptFiles());

    [Fact]
    public void Nothing_else_opens_a_connection() => Same(Opens.Keys, Opening());

    [Fact]
    public void Nothing_else_takes_a_contexts_connection() => Same(Reaches.Keys, Reaching());

    private static void Same(IEnumerable<string> listed, Regex what)
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Foyer.slnx"))) at = at.Parent;
        var src = Path.Combine(at.FullName, "src");
        Assert.Equal(listed.Order(StringComparer.Ordinal), Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .Where(f => !f.Split('/').Any(d => d is "obj" or "bin" or "Migrations") && what.IsMatch(File.ReadAllText(Path.Combine(src, f)))).Order(StringComparer.Ordinal));
    }

    [GeneratedRegex(@"OpenConnection(Async)?\(|\.OutsideThePool\(|\.AsOwner\(|NpgsqlDataSourceBuilder|NpgsqlDataSource\.Create|new NpgsqlConnection\(|\.UseNpgsql\((?!n =>|\)|""Host=unused"")")]
    private static partial Regex Opening();

    [GeneratedRegex(@"\bFileEntity\b|\b(home|db|context)\.Files\b")]
    private static partial Regex KeptFiles();

    [GeneratedRegex(@"\.GetDbConnection\(")]
    private static partial Regex Reaching();
}
