using System.Text;
using System.Text.RegularExpressions;

namespace Foyer.UnitTests;

/// <summary>The front page and the guide: what they point at is there, and the pictures are small and say nothing of where they were made.</summary>
public class FrontPageTests
{
    private static readonly string Root = Find();
    private static readonly string Pictures = Path.Combine(Root, "docs", "screenshots");

    [Theory, InlineData("README.md"), InlineData("docs/getting-started.md")]
    public void Every_file_it_points_at_is_there(string page)
    {
        var file = Path.Combine(Root, page);
        var links = Regex.Matches(File.ReadAllText(file), @"\]\((?!https?:|#)([^)#\s]+)[^)]*\)").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(links);
        Assert.All(links, l => Assert.True(Path.Exists(Path.Combine(Path.GetDirectoryName(file)!, l)), l));
    }

    [Fact]
    public void Every_heading_the_guide_points_at_is_there()
    {
        var text = File.ReadAllText(Path.Combine(Root, "docs/getting-started.md"));
        var headings = Regex.Matches(text, "^#+ (.+)$", RegexOptions.Multiline).Select(m => Regex.Replace(m.Groups[1].Value.ToLowerInvariant(), "[^a-z0-9 -]", "").Replace(' ', '-')).ToHashSet();
        Assert.All(Regex.Matches(text, @"\]\(#([^)]+)\)").Select(m => m.Groups[1].Value), a => Assert.Contains(a, headings));
    }

    [Fact]
    public void Every_picture_is_shown_and_says_what_it_is()
    {
        var shown = Regex.Matches(File.ReadAllText(Path.Combine(Root, "README.md")), @"!\[([^\]]+)\]\(docs/screenshots/([^)]+)\)").Select(m => m.Groups[2].Value).ToList();
        Assert.Equal(Directory.EnumerateFiles(Pictures).Select(Path.GetFileName).Order(StringComparer.Ordinal), shown.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_picture_is_small_and_has_nothing_written_in_it()
    {
        foreach (var file in Directory.EnumerateFiles(Pictures))
        {
            var bytes = File.ReadAllBytes(file);
            Assert.True(bytes.Length < 250 * 1024, $"{file} is {bytes.Length / 1024} KB.");
            Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.DoesNotContain(Chunks(bytes), c => c is "EXIF" or "XMP " or "ICCP");
        }
    }

    private static IEnumerable<string> Chunks(byte[] webp)
    {
        for (var at = 12; at + 8 <= webp.Length;)
        {
            yield return Encoding.ASCII.GetString(webp, at, 4);
            var size = BitConverter.ToInt32(webp, at + 4);
            at += 8 + size + size % 2;
        }
    }

    private static string Find()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "Foyer.slnx"))) at = at.Parent!;
        return at.FullName;
    }
}
