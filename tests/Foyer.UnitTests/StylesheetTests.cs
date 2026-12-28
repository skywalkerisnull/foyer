using System.Text.RegularExpressions;

namespace Foyer.UnitTests;

/// <summary>
/// foyer.css is on every part's pages but those that bring their own look, so a plain name in it reaches them all. What's for Foyer's own
/// pages goes under its page's class, as the calendar's is under #cal and Settings' under .settings-page.
/// </summary>
public class StylesheetTests
{
    // What a part may count on, and the shell round every page.
    private const string Kit = """
        above app av bar bars beside box btn btns chk clear col dinner dots draft empty field fig goes gone grow head hero htmx-request i ib js lead li link look
        menu more n narrow note notice part pick pop quick row said searchbox sh skip sprite stands-in sw sw2 tab tabs themes tile tools two unseen who words wrap wrong
        """;

    // Foyer's own from before this was watched, which no part has another use for. Nothing joins these: a new one goes under its page's class.
    private const string Older = "access ask asked cal choices each find install-steps lasts lumen md push-device said-by setting sure";

    [Fact]
    public void Only_the_shared_kits_names_reach_into_a_part()
    {
        var known = $"{Kit} {Older}".Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        var bare = Reaching(Css).Select(s => (Selector: s, Name: Regex.Match(First(s), @"\.([\w-]+)").Groups[1].Value)).Where(s => s.Name.Length > 0).ToList();
        Assert.Empty(bare.Where(s => !known.Contains(s.Name)).Select(s => s.Selector));
        Assert.Empty(known.Except(bare.Select(s => s.Name)));
        // A heading is spaced by the page it's on, whatever it comes after.
        Assert.DoesNotContain(Reaching(Css), s => Regex.IsMatch(s, @"[+~]\s*h[1-6]$"));
    }

    [Theory]
    [InlineData(".steps{margin:0}", ".steps")]
    [InlineData("@container app (min-width:1px){.a,.b>.c{margin:0}}", ".a|.b>.c")]
    [InlineData("@scope (:root) to (main[data-own]>*){h2+h3{margin:0}}", "h2+h3")]
    [InlineData("@media print{@scope (main:not([data-own]) .settings-page){.steps{margin:0}}}", "")]
    [InlineData("@font-face{src:url(a)}.d:is(.e,.f) .g{margin:0}", ".d:is(.e,.f) .g")]
    public void What_reaches_a_part_is_found(string css, string reaching) => Assert.Equal(reaching, string.Join('|', Reaching(css)));

    private static string Css => Regex.Replace(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Foyer.Host/assets/css/foyer.css")), @"/\*.*?\*/", "", RegexOptions.Singleline);

    /// <summary>The first thing a selector names, without what's in brackets.</summary>
    private static string First(string selector)
    {
        while (Regex.Replace(selector, @"\([^()]*\)", "") is var less && less != selector) selector = less;
        return Regex.Split(selector, @"[\s>+~]")[0];
    }

    /// <summary>Every selector that isn't kept to one of Foyer's own pages.</summary>
    private static IEnumerable<string> Reaching(string css)
    {
        for (var at = 0; css.IndexOf('{', at) is var open and >= 0;)
        {
            var end = open + 1;
            for (var depth = 1; depth > 0; end++) depth += css[end] switch { '{' => 1, '}' => -1, _ => 0 };
            var (name, inside) = (css[at..open].Trim(), css[(open + 1)..(end - 1)]);
            at = end;
            if (name.StartsWith("@scope (main:not([data-own]) ", StringComparison.Ordinal)) continue;
            if (Regex.IsMatch(name, "^@(scope|media|container|supports|layer)")) foreach (var s in Reaching(inside)) yield return s;
            else if (!name.StartsWith('@')) foreach (var s in Regex.Split(name, @",(?![^(]*\))")) yield return s.Trim();
        }
    }
}
