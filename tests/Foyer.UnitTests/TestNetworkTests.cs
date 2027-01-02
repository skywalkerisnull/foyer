using System.Text.RegularExpressions;

namespace Foyer.UnitTests;

/// <summary>Every container an integration suite starts is on the network FOYER_TEST_NETWORK names (tests/Support/TestNetwork.cs). One that's forgotten would be on Docker's usual one, and nobody would notice.</summary>
public sealed partial class TestNetworkTests
{
    [Fact]
    public void Every_container_of_an_integration_suite_goes_by_it()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "Foyer.slnx"))) at = at.Parent ?? throw new InvalidOperationException("Not in the repository.");
        var tests = Path.Combine(at.FullName, "tests");
        // The browser suites have their own way.
        var files = Directory.EnumerateFiles(tests, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(tests, f).Replace('\\', '/'))
            .Where(f => !f.Split('/').Any(d => d is "obj" or "bin" or "Browser" || d.EndsWith("UnitTests", StringComparison.Ordinal) || d.EndsWith("EndToEndTests", StringComparison.Ordinal)))
            .ToDictionary(f => f, f => File.ReadAllText(Path.Combine(tests, f)));
        var made = files.Sum(f => Made().Count(f.Value));
        Assert.True(made >= 10, $"Only {made} containers were found: they're made some other way now.");
        var forgotten = files.Where(f => Made().Count(f.Value) != Said().Count(f.Value)).Select(f => f.Key);
        Assert.Empty(forgotten);
    }

    [GeneratedRegex(@"new (PostgreSql|Container)Builder\(")]
    private static partial Regex Made();
    [GeneratedRegex(@"\.OnTestNetwork\(\)\.Build\(\)")]
    private static partial Regex Said();
}
