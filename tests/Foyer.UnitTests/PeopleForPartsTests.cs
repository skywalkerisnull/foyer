using System.Text.RegularExpressions;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.UnitTests;

/// <summary><see cref="IPeople"/> is the only way a part reads the people of the household (ADR-0014).</summary>
public partial class PeopleForPartsTests
{
    private static readonly HomePerson Sam = new(new Guid("019b0000-0000-7000-8000-000000000001"), "Sam", 1, PersonKind.Adult, null, true);
    private static readonly HomePerson Robin = new(new Guid("019b0000-0000-7000-8000-000000000002"), "Robin", 2, PersonKind.Child, 2020, false);

    public static TheoryData<string, HomePerson> Changes => new()
    {
        { "name", Robin with { Name = "Robyn" } }, { "colour", Robin with { Colour = 3 } }, { "kind", Robin with { Kind = PersonKind.Adult } },
        { "birth year", Robin with { BirthYear = 2021 } }, { "no birth year", Robin with { BirthYear = null } }, { "a sign-in", Robin with { SignsIn = true } }, { "another", Robin with { Id = Guid.NewGuid() } },
    };

    [Fact]
    public void The_version_is_the_same_while_nothing_changes() => Assert.Equal(People.VersionOf([Sam, Robin]), People.VersionOf([Sam with { }, Robin with { }]));

    [Theory, MemberData(nameof(Changes))]
    public void The_version_moves_when_any_of_it_does(string what, HomePerson changed) =>
        Assert.True(People.VersionOf([Sam, Robin]) != People.VersionOf([Sam, changed]), what);

    [Fact]
    public void The_version_moves_when_someone_comes_or_goes()
    {
        Assert.NotEqual(People.VersionOf([Sam, Robin]), People.VersionOf([Sam]));
        // Where one name ends and the next thing begins isn't lost.
        Assert.NotEqual(People.VersionOf([Sam with { Name = "Sam1" }]), People.VersionOf([Sam with { Name = "Sam", Colour = 11 }]));
    }

    [Fact]
    public void No_part_reads_the_people_itself()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Foyer.slnx"))) root = root.Parent;
        var modules = Path.Combine(root.FullName, "src", "Modules");
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(modules, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{separator}obj{separator}") && !f.Contains($"{separator}Migrations{separator}")).ToList();
        Assert.True(files.Count > 100, "The parts' files weren't found.");
        var offenders = files.SelectMany(f => File.ReadLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && ReadsPeople().IsMatch(l)).Select(l => $"{Path.GetRelativePath(modules, f)}: {l.Trim()}"));
        Assert.Empty(offenders);
    }

    /// <summary>A row may point at a person: that's a foreign key, which needs the id, and the home that every row has, and nothing else.</summary>
    [Fact]
    public void Potagers_model_has_a_persons_id_and_home_and_no_more()
    {
        using var db = new Potager.Data.PotagerDbContext(new DbContextOptionsBuilder<Potager.Data.PotagerDbContext>().UseNpgsql("Host=nowhere").Options);
        var person = Assert.Single(db.Model.GetEntityTypes(), e => e.GetSchema() == "home" && e.ClrType != typeof(TakenBackEntity));
        Assert.Equal(["Id", "HouseholdId"], person.GetProperties().Select(p => p.Name));
    }

    [GeneratedRegex("""\bhome\.(people|memberships|sign_ins|households)\b""")]
    private static partial Regex ReadsPeople();
}
