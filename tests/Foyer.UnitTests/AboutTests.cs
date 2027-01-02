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
        // One that .NET itself brings, as new as Foyer asks for, is left to it: which ones those are goes by the .NET it was built with.
        var brought = Directory.GetFiles(Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Http.HttpContext).Assembly.Location)!, "*.dll").Select(Path.GetFileNameWithoutExtension).ToHashSet();
        Assert.All(Libraries.Packages.Where(p => !brought.Contains(p.Name)), p => Assert.Contains($"{p.Name}/{p.Version}", there));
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
    [InlineData("0.1.170+72585ad9.20270101T0715Z", "0.1.170", "72585ad9", "2027-01-01T07:15:00Z")]
    [InlineData("0.1.170+72585ad9", "0.1.170", "72585ad9", null)]
    [InlineData("local", "", "", null)]
    [InlineData("local+72585ad9aabbccddeeff00112233445566778899", "", "72585ad9", null)]
    [InlineData("1.0.0+72585ad9aabbccddeeff00112233445566778899", "1.0.0", "72585ad9", null)]
    [InlineData("0.1.170+72585ad9.20271301T0715Z", "0.1.170", "72585ad9", null)]
    [InlineData(null, "", "", null)]
    public void What_is_running_is_said_plainly(string? said, string number, string from, string? at) =>
        Assert.Equal(new Build(number, from, at is null ? null : DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture)), Libraries.Running(said));
}
