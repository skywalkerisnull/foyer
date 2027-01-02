using System.Text.RegularExpressions;

namespace Foyer.UnitTests;

/// <summary>The parts speak to the database through EF Core (ADR-0021). What SQL there is, is here with its reason.</summary>
public sealed partial class RawSqlTests
{
    private static readonly Dictionary<string, string> Kept = new()
    {
        ["Foyer.Host/ClosingHome/HomesRows.cs"] = "deletes a home's rows from every table there is, by the database's own list, in the order its keys allow",
        ["Foyer.Host/Infrastructure/BeforeReplaced.cs"] = "a schema's comment is PostgreSQL's own, and no table's",
        ["Foyer.Host/TakingHome/HomesTables.cs"] = "writes out every table a home has, whatever it is, as it's read",
        ["Foyer.Shared/Data/SaysTheHome.cs"] = "says the home in front of every question",
        ["Foyer.Shared/Data/TurnTaking.cs"] = "turns, whole tables and waits are PostgreSQL's",
        ["Foyer.Shared/Data/Upserts.cs"] = "what the parts use in place of their own",
        ["Foyer.Shared/ModuleDatabase.cs"] = "schemas and the migrations' turn come before any model",
        ["Modules/Feeding.Core/Services/ChangeSignal.cs"] = "LISTEN and NOTIFY, on a connection kept open to hear them",
        ["Modules/Feeding.Module/Api/Kept.cs"] = "how much room the tables take is known only to PostgreSQL",
        ["Modules/Prospera/Data/HouseholdVersion.cs"] = "triggers, and which database this is",
        ["Modules/Prospera/Data/ProsperaDatabase.cs"] = "an extension comes before the model that needs it",
        ["Modules/Prospera/StartAgain/KeptCopies.cs"] = "copies whole tables, whatever they are, to a schema of their own",
        ["Modules/Prospera/Transactions/StraightThrough.cs"] = "a window over the rows takes 0.05 s for 60,000 payments; as LINQ it was over a minute",
        ["Modules/Prospera/Transactions/TransferCandidates.cs"] = "a window over the rows takes 0.1 s for 60,000 payments; as LINQ it was 1 to 40 s",
    };

    [Fact]
    public void A_part_has_no_sql_of_its_own()
    {
        var src = Path.Combine(Root(), "src");
        var with = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .Where(f => !f.Split('/').Any(d => d is "obj" or "bin" or "Migrations") && Sql().IsMatch(File.ReadAllText(Path.Combine(src, f)))).Order(StringComparer.Ordinal).ToList();
        Assert.Empty(with.Except(Kept.Keys));
        // One that has none now comes off the list.
        Assert.Empty(Kept.Keys.Except(with));
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Foyer.slnx"))) at = at.Parent;
        return at.FullName;
    }

    [GeneratedRegex(@"\.(SqlQuery|FromSql|ExecuteSql)\w*[(<]|\bNpgsqlCommand\b|\.CreateCommand\(\S|\.CommandOfItsOwn\(")]
    private static partial Regex Sql();
}
