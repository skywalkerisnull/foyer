using System.Text.RegularExpressions;

namespace Foyer.UnitTests;

/// <summary>What a browser keeps is kept by home (docs/design/homes-apart/switching.md): scripts ask js/offline.js for a place to keep it, which puts the home in its name.</summary>
public sealed partial class KeptByHomeTests
{
    /// <summary>These see to it themselves.</summary>
    private static readonly string[] Themselves = ["Foyer.Host/assets/js/offline.js", "Foyer.Host/assets/js/sw.js"];

    [Fact]
    public void No_other_script_keeps_anything_or_opens_a_live_connection_without_its_home()
    {
        var src = Path.Combine(Root(), "src");
        var wrong = Directory.EnumerateFiles(src, "*.js", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .Where(f => !f.Split('/').Any(d => d is "obj" or "bin") && !f.EndsWith(".min.js", StringComparison.Ordinal) && !Themselves.Contains(f))
            .SelectMany(f => File.ReadLines(Path.Combine(src, f)).Select((line, i) => (f, line, i)).Where(l => !l.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Raw().IsMatch(l.line))).Select(l => $"{l.f}:{l.i + 1}").ToList();
        Assert.True(wrong.Count == 0, "Use foyer.store, foyer.session, foyer.pages() and foyer.at(url), or self.asks(url) in a worker:\n" + string.Join('\n', wrong));
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Foyer.slnx"))) at = at.Parent;
        return at.FullName;
    }

    [GeneratedRegex(@"\b(localStorage|sessionStorage|indexedDB)\s*[.\[]|\bcaches\.(open|match|keys)|withUrl\((?!foyer\.at\()")]
    private static partial Regex Raw();
}
