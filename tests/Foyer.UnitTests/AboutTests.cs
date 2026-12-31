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
    public void Every_package_in_the_program_is_on_the_page()
    {
        // Only there to make the tables' steps, and not in what's run.
        string[] tools = ["Microsoft.EntityFrameworkCore.Design", "Microsoft.CodeAnalysis", "Microsoft.Build", "Microsoft.NET.StringTools", "Microsoft.VisualStudio", "Humanizer", "Mono.TextTemplating", "System.CodeDom", "System.Composition", "Newtonsoft.Json"];
        var packages = Libraries.Read(Beside()).Keys.Where(p => !tools.Any(t => p.StartsWith(t, StringComparison.Ordinal))).ToList();
        Assert.True(packages.Count > 40, $"{packages.Count} packages read");
        Assert.DoesNotContain(packages, p => Libraries.Of(p) is null);
        Assert.All(Libraries.Server, l => Assert.Contains(packages, p => Libraries.Of(p) == l));
    }

    [Fact]
    public void Every_licence_can_be_read_here_or_asks_for_nothing_but_credit()
    {
        Assert.All(Libraries.Texts, t => Assert.True(Libraries.Text(t).Length > 500));
        Assert.All(Libraries.Server.Concat(Libraries.Pages), l => Assert.True(Libraries.Texts.Contains(l.Licence) || l.Licence is "0BSD" or "CC BY 4.0", l.Name));
        Assert.All(Libraries.Server.Concat(Libraries.Pages), l => Assert.StartsWith("https://", l.Address, StringComparison.Ordinal));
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
