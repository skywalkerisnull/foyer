using System.Text.Json;
using Foyer.Host.About;

namespace Foyer.UnitTests;

public class AboutTests
{
    /// <summary>The list beside the program as it was built with these tests.</summary>
    private static string Beside()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        var root = here; while (!File.Exists(Path.Combine(root!.FullName, "Foyer.slnx"))) root = root.Parent;
        return Path.Combine(root.FullName, "src", "Foyer.Host", "bin", here.Parent!.Name, here.Name, "Foyer.Host.deps.json");
    }

    [Fact]
    public void Every_package_in_the_program_is_listed_with_what_its_for()
    {
        using var beside = JsonDocument.Parse(File.ReadAllBytes(Beside()));
        var there = beside.RootElement.GetProperty("libraries").EnumerateObject().Where(l => l.Value.GetProperty("type").GetString() == "package").Select(l => l.Name).ToHashSet();
        Assert.True(Libraries.Packages.Count > 40, $"{Libraries.Packages.Count} packages listed");
        Assert.All(Libraries.Packages, p => Assert.Contains($"{p.Name}/{p.Version}", there));
        // Only there to make the tables' steps, and not in what's run.
        string[] tools = ["Microsoft.EntityFrameworkCore.Design", "Microsoft.Extensions.DependencyModel", "Microsoft.CodeAnalysis", "Microsoft.Build", "Microsoft.NET.StringTools", "Microsoft.VisualStudio", "Humanizer", "Mono.TextTemplating", "System.CodeDom", "System.Composition", "Newtonsoft.Json"];
        Assert.DoesNotContain(there, t => !tools.Any(o => t.StartsWith(o, StringComparison.Ordinal)) && !Libraries.Packages.Any(p => $"{p.Name}/{p.Version}" == t));
        Assert.DoesNotContain(Libraries.Packages, p => Libraries.Of(p.Name) is null);
        Assert.All(Libraries.Reasons, l => Assert.Contains(Libraries.Packages, p => Libraries.Of(p.Name) == l));
    }

    [Fact]
    public void Every_licence_can_be_read_here_or_asks_for_nothing_but_credit()
    {
        Assert.All(Libraries.Texts, t => Assert.True(Libraries.Text(t).Length > 500));
        Assert.All(Libraries.Packages, p => Assert.Contains(p.Licence, Libraries.Texts));
        Assert.All(Libraries.Packages, p => Assert.NotEmpty(p.Holder));
        Assert.All(Libraries.Others, l => Assert.True(Libraries.Texts.Contains(l.Licence) || l.Licence is "0BSD" or "CC BY 4.0", l.Name));
    }

    [Theory]
    [InlineData("1.2.0+72585ad9", "1.2.0", "72585ad9")]
    [InlineData("1.2.0-beta.1+72585ad9", "1.2.0-beta.1", "72585ad9")]
    [InlineData("0.0.0-72585ad9", "", "72585ad9")]
    [InlineData("0.0.0-local", "", "")]
    [InlineData("0.0.0-local+72585ad9aabbccddeeff00112233445566778899", "", "72585ad9")]
    [InlineData("1.0.0+72585ad9aabbccddeeff00112233445566778899", "1.0.0", "72585ad9")]
    [InlineData(null, "", "")]
    public void What_is_running_is_said_plainly(string? said, string release, string from) => Assert.Equal((release, from), Libraries.Running(said));
}
