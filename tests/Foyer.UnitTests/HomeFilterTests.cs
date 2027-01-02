using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Foyer.UnitTests;

/// <summary>What a part asks is narrowed to the home it's asked for (<see cref="HomesApart"/>), and nothing takes that off without a reason here.</summary>
public sealed partial class HomeFilterTests
{
    /// <summary>Files that leave the home's filter out, and why each may.</summary>
    private static readonly Dictionary<string, string> May = new()
    {
        ["Foyer.Shared/Data/HomesApart.cs"] = "says how it's done",
    };

    [Fact]
    public void Nothing_leaves_the_homes_filter_out()
    {
        var src = Path.Combine(Root(), "src");
        var does = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/')).Where(f => !f.Split('/').Any(d => d is "obj" or "bin") && Takes(File.ReadAllText(Path.Combine(src, f)))).ToList();
        Assert.Empty(does.Except(May.Keys));
        Assert.Empty(May.Keys.Except(does));
    }

    /// <summary>One that names other filters leaves the home's on. One that names none takes them all.</summary>
    [Theory]
    [InlineData("db.Foods.IgnoreQueryFilters()", true)]
    [InlineData("db.Foods.IgnoreQueryFilters( )", true)]
    [InlineData("db.Foods.IgnoreQueryFilters([HomesApart.Filter])", true)]
    [InlineData("db.Foods.IgnoreQueryFilters([Deleted, \"home\"])", true)]
    [InlineData("db.Foods.IgnoreQueryFilters([Deleted])", false)]
    [InlineData("db.Foods.Where(f => f.Id == id)", false)]
    public void One_that_names_none_takes_them_all(string code, bool takes) => Assert.Equal(takes, Takes(code));

    private static bool Takes(string code) => Ignores().Matches(code).Any(m => m.Groups[1].Value.Trim().Length == 0 || m.Groups[1].Value.Contains("HomesApart.Filter", StringComparison.Ordinal) || m.Groups[1].Value.Contains("\"home\"", StringComparison.Ordinal)) || code.Contains("string Filter = \"home\"", StringComparison.Ordinal);

    private sealed class Thing
    {
        public Guid Id { get; set; }
    }

    [Fact]
    public void A_filter_with_no_name_is_refused_rather_than_lost()
    {
        using var db = new DbContext(new DbContextOptionsBuilder().UseNpgsql("Host=nowhere").Options);
        var model = new ModelBuilder();
        model.Entity<Thing>().ToTable("things").HasQueryFilter(t => t.Id != Guid.Empty);
        Assert.Contains("give it one", Assert.Throws<InvalidOperationException>(() => model.KeepHomesApart(db)).Message, StringComparison.Ordinal);
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Foyer.slnx"))) at = at.Parent;
        return at.FullName;
    }

    [GeneratedRegex(@"\.IgnoreQueryFilters(?:<\w+>)?\(([^)]*)\)")]
    private static partial Regex Ignores();
}
