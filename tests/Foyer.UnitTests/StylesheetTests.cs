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
        above app av bar bars beside bin bins bins-line box btn btns chk clear col dinner dots draft empty field fig goes gone grow head hero htmx-request i ib js lead li link look
        menu more n narrow note notice part pick pop quick row said searchbox sh skip sprite stands-in sw sw2 tab tabs themes tile tools two unseen way-back who words wrap wrong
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

    /// <summary>
    /// Inside a scope a rule means what's under its root, and never the root itself: only <c>:scope</c> does. So one that names something of the root's own,
    /// such as another class on the page's main, does nothing and nobody is told. Cook mode lost its layout to that.
    /// </summary>
    [Fact]
    public void No_rule_in_a_scope_names_what_only_its_root_has()
    {
        var pages = Files("*.razor", "*.html", "*.js").Select(File.ReadAllText).SelectMany(t => Regex.Matches(t, @"<([a-z]+)\b[^>]*>").Select(m => (Tag: m.Groups[1].Value, Text: m.Value))).ToList();
        var lost = new List<string>();
        var scopes = 0;
        foreach (var file in Files("*.css"))
        {
            foreach (var (root, rules) in Scopes(Regex.Replace(File.ReadAllText(file), @"/\*.*?\*/", "", RegexOptions.Singleline)))
            {
                scopes++;
                lost.AddRange(Lost(rules, Own(root, pages)).Select(s => $"{Path.GetFileName(file)}, {root}: {s}"));
            }
        }

        Assert.True(scopes > 10);
        Assert.Empty(lost);
        Assert.Contains(".cook-mode", Own(".mise", pages));
    }

    [Theory]
    [InlineData(".cook-mode{margin:0}.a{margin:0}", ".cook-mode")]
    [InlineData("@media print{.a,.cook-mode .b{margin:0}}", ".cook-mode .b")]
    [InlineData(":where(:scope,*).cook-mode .b{margin:0}:scope:not(.cook-mode){margin:0}", "")]
    [InlineData("main>.a{margin:0}.cook-mode-x{margin:0}.main{margin:0}", "main>.a")]
    public void A_rule_that_means_the_root_is_found(string rules, string lost) => Assert.Equal(lost, string.Join('|', Lost(rules, ["main", "#main", ".cook-mode"])));

    private static IEnumerable<string> Lost(string rules, IReadOnlyCollection<string> own) =>
        Reaching(rules).Where(s => !s.Contains(":scope", StringComparison.Ordinal) && !s.Contains('&') && own.Any(o => Regex.IsMatch(s, $@"(?<![\w.#-]){Regex.Escape(o)}(?![\w-])" + (o[0] is '.' or '#' ? $@"|(?<=[\w\])]){Regex.Escape(o)}(?![\w-])" : ""))));

    /// <summary>What the elements a scope starts at are called: their tag, id and classes. A part's own name is on its pages' main (<c>MainLayout</c>).</summary>
    private static IReadOnlyCollection<string> Own(string root, IEnumerable<(string Tag, string Text)> pages)
    {
        if (root == ":root") return ["html", ":root"];
        var name = Regex.Match(root, @"[.#][\w-]+$").Value;
        var found = pages.Where(e => Of(e.Text).Contains(name)).SelectMany(e => Of(e.Text).Append(e.Tag)).Append(name);
        return found.Concat(root[0] == '.' ? ["main", "#main"] : []).Where(o => o is not "div").ToHashSet();

        static IEnumerable<string> Of(string tag) =>
            Regex.Matches(tag, @"\b(class|id)=""([^""]*)""").SelectMany(m => Regex.Matches(m.Groups[2].Value, @"(?<=^|\s)[a-z][\w-]*(?=\s|$)").Select(w => (m.Groups[1].Value == "id" ? "#" : ".") + w.Value));
    }

    private static IEnumerable<(string Root, string Rules)> Scopes(string css)
    {
        foreach (Match m in Regex.Matches(css, @"@scope \((:root|[^{]*?[.#][\w-]+)\)[^{]*\{"))
        {
            var end = m.Index + m.Length;
            for (var depth = 1; depth > 0; end++) depth += css[end] switch { '{' => 1, '}' => -1, _ => 0 };
            yield return (m.Groups[1].Value, css[(m.Index + m.Length)..(end - 1)]);
        }
    }

    /// <summary>A label is bold, which a whole line with a switch isn't: only its title is. And a page's cards stand apart from each other and from the words above them.</summary>
    [Fact]
    public void A_line_with_a_switch_is_bold_in_its_title_alone_and_the_choices_are_spaced()
    {
        string Rule(string selector) => string.Concat(Regex.Matches(Css, $@"(?<=^|[}}\n]){Regex.Escape(selector)}\{{([^}}]*)\}}").Select(m => m.Groups[1].Value + ";"));
        Assert.Contains("font-weight:640", Rule("label,legend"), StringComparison.Ordinal);
        Assert.Contains("font-weight:400", Rule("label.li"), StringComparison.Ordinal);
        Assert.Matches("display:grid;gap:[1-9]", Rule("#notification-choices"));
    }

    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));

    private static IEnumerable<string> Files(params string[] kinds) =>
        kinds.SelectMany(k => Directory.EnumerateFiles(Path.Combine(Root, "src"), k, SearchOption.AllDirectories)).Where(f => !Regex.IsMatch(f, @"[/\\](obj|bin)[/\\]"));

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

    /// <summary>One that isn't there is drawn as nothing, and nobody is told.</summary>
    [Fact]
    public void Every_picture_a_page_names_is_there()
    {
        var there = Regex.Matches(File.ReadAllText(Path.Combine(Root, "src", "Foyer.Host", "Components", "IconSprite.razor")), "<symbol id=\"i-([a-z-]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        var named = Directory.EnumerateFiles(Path.Combine(Root, "src", "Foyer.Host", "Components"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "<Icon Name=\"([a-z-]+)\"").Select(m => $"{Path.GetFileName(f)}: {m.Groups[1].Value}")).ToList();
        Assert.True(named.Count > 50 && there.Count > 30);
        Assert.DoesNotContain(named, n => !there.Contains(n.Split(": ")[1]));
    }
}
