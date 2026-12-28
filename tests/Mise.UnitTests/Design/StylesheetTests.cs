using System.Globalization;
using System.Text.RegularExpressions;

namespace Mise.UnitTests.Design;

/// <summary>
/// Guards on <c>assets/css/mise.css</c>, what Mise adds to the shell's <c>foyer.css</c>: raw colours live only in custom
/// properties (ARCH-071), every token pair meets WCAG contrast in both themes, everything stays inside a page of Mise's, and
/// the fixes from the design review are in place.
/// </summary>
public partial class StylesheetTests
{
    private const string StylesheetPath = "src/Modules/Mise/assets/css/mise.css";

    private const string ShellPath = "src/Foyer.Host/assets/css/foyer.css";

    private static string Css => StripComments(File.ReadAllText(RepoPaths.Of(StylesheetPath)));

    /// <summary>The shell's tokens with Mise's own over them, as they are in one theme.</summary>
    private static Dictionary<string, string> Tokens(string theme)
    {
        var all = Declarations(Block(StripComments(File.ReadAllText(RepoPaths.Of(ShellPath))), @"(?m)^:root\{"));
        foreach (var (name, value) in Declarations(Block(Css, @"(?m)^:scope \{"))) all[name] = value;
        return all.ToDictionary(t => t.Key, t => Resolve(t.Value));

        string Resolve(string value)
        {
            if (VarOf().Match(value) is { Success: true } var) return Resolve(all[var.Groups[1].Value]);
            if (LightDark().Match(value) is { Success: true } pair) value = pair.Groups[theme == "light" ? 1 : 2].Value.Trim();
            return ShortHex().IsMatch(value) ? "#" + string.Concat(value[1..].Select(c => $"{c}{c}")) : value;
        }
    }

    [Fact]
    public void Only_the_installed_app_leaves_room_for_the_home_indicator()
    {
        // In Safari the bottom inset can be its toolbar's height, which left a tall gap under the tab bar.
        var line = Assert.Single(Css.Split('\n'), l => l.Contains("env(safe-area-inset-bottom", StringComparison.Ordinal));
        Assert.StartsWith("@media (display-mode: standalone)", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Raw_colours_appear_only_in_mise_css_custom_properties()
    {
        var server = RepoPaths.Of("src/Modules/Mise");
        var files = Directory.EnumerateFiles(Path.Combine(server, "assets"), "*.css", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(server, "assets"), "*.js", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(f) != "htmx.min.js"))
            .Concat(Directory.EnumerateFiles(Path.Combine(server, "Web", "Components"), "*.razor", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(RepoPaths.Root, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(f => f != StylesheetPath)
            .ToList();

        var offenders = files
            .SelectMany(f => File.ReadLines(RepoPaths.Of(f)).Select((line, i) => (f, line, n: i + 1)))
            .Where(x => RawColour().IsMatch(x.line))
            .Select(x => $"{x.f}:{x.n}: {x.line.Trim()}")
            .ToList();
        Assert.Empty(offenders);

        // In mise.css a raw colour may only sit in the value of a custom property declaration.
        var outsideTokens = Regex.Split(Css, "[{};]")
            .Select(s => s.Trim())
            .Where(s => RawColour().IsMatch(s) && !CustomProperty().IsMatch(s))
            .ToList();
        Assert.Empty(outsideTokens);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Token_pairs_meet_contrast_in_both_themes(string theme)
    {
        var tokens = Tokens(theme);

        (string Fg, string Bg)[] pairs =
        [
            ("ink", "bg"), ("ink", "surface"), ("ink", "card"),
            ("muted", "bg"), ("muted", "surface"), ("muted", "raised"),
            ("btn-ink", "btn"), ("outline-ink", "outline"), ("outline", "bg"),
            ("block-ink", "rec"), ("block-ink", "left"), ("block-ink", "frz"), ("block-ink", "take"),
            ("on-p", "p1"), ("on-p", "p2"), ("on-p", "p3"), ("on-p", "p4"), ("on-p", "p5"),
            ("danger", "danger-bg"), ("success", "success-bg"), ("ink", "warn-bg"), ("bg", "danger"),
        ];

        var failures = pairs
            .Select(p => (p.Fg, p.Bg, Ratio: Contrast(tokens[p.Fg], tokens[p.Bg])))
            .Where(p => p.Ratio < 4.5)
            .Select(p => $"--{p.Fg} on --{p.Bg}: {p.Ratio:F2}")
            .ToList();
        Assert.Empty(failures);
    }

    [Fact]
    public void Every_rule_is_kept_to_mises_own_pages()
    {
        // Two parts on one page (Home's cards) must never dress each other: what's outside the scope names Mise itself.
        var css = Css;
        var start = css.IndexOf("@scope (.mise) {", StringComparison.Ordinal);
        Assert.True(start > 0);
        var depth = 0;
        var end = start;
        do
        {
            if (css[end] == '{') depth++;
            if (css[end] == '}') depth--;
            end++;
        } while (depth > 0 || end < start + 16);

        var outside = (css[..start] + css[end..]).Split('}').Select(r => r.Split('{')[0].Trim()).Where(r => r.Length > 0);
        Assert.All(outside, selector => Assert.Matches(@"\.mise|#oc-|#offline-cook|^@", selector));
    }

    [Fact]
    public void Review_fixes_are_in_the_stylesheet()
    {
        var css = Css;
        string[] selectors =
        [
            ":scope a:where(:not([class]))", ".sr-only", ".table", ".menu", ".menu__item",
            ".person-toggle", ".check-row", ".actionbar", ".chip--warn", ".chip--tap", ".row--dense", ".row__chev",
            ".btn--danger-secondary", ".input--sm", ".input-unit", ".card--add", ".live__dot", 
            ".only-phone", ".only-desktop",
        ];

        Assert.All(selectors, s => Assert.Contains(s, css, StringComparison.Ordinal));
        Assert.DoesNotContain(":scope a {", css, StringComparison.Ordinal);
    }

    [Fact]
    public void Pills_on_the_week_board_wrap_inside_their_card()
    {
        // "Cooked 4+ days earlier — freeze some portions" ran past Friday's card at 1440 px.
        var body = Block(Css, @"(?m)^\.board__card \.chip \{");
        Assert.Contains("white-space: normal", body, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_links_with_a_class_are_ink_not_the_browsers_blue()
    {
        Assert.Contains("color: var(--ink)", Block(Css, @"(?m)^:scope a\.text-link \{"), StringComparison.Ordinal);
    }

    [Fact]
    public void Ready_to_pick_shows_only_while_garden_is_chosen()
    {
        Assert.Contains("display: none", Block(Css, @"(?m)^\.pantry-add__season \{"), StringComparison.Ordinal);
        Assert.Contains("display: flex", Block(Css, @"(?m)^\.pantry-add:has\(select\[name=location\] option\[value=""3""\]:checked\) \.pantry-add__season \{"), StringComparison.Ordinal);
    }

    /// <summary>Purely visual classes from the old stylesheets: restyled pages use the UI components instead.</summary>
    private static readonly HashSet<string> LegacyClasses = new(StringComparer.Ordinal)
    {
        "button", "primary", "small", "danger", "link", "badge", "page-head", "panel", "card-link", "error", "success",
        "form-error", "visually-hidden", "hint",
    };

    [Fact]
    public void Text_inputs_are_at_least_16px_so_phones_do_not_zoom_on_focus()
    {
        // iOS Safari zooms into any focused input whose font is under 16px, and the page stays zoomed.
        var rule = Css[Css.IndexOf(".input, .select, .textarea {", StringComparison.Ordinal)..];
        rule = rule[..rule.IndexOf('}')];
        Assert.Contains("font-size: 16px", rule, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_mise_css_remains() =>
        Assert.Equal(["mise.css"], Directory.EnumerateFiles(RepoPaths.Of("src/Modules/Mise/assets/css")).Select(Path.GetFileName));

    [Fact]
    public void No_page_uses_legacy_classes()
    {
        var components = RepoPaths.Of("src/Modules/Mise/Web/Components");
        var files = Directory.EnumerateFiles(components, "*.razor", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(components, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(files);
        AssertNoLegacyClasses(files);
    }

    private static void AssertNoLegacyClasses(IEnumerable<string> files)
    {
        var offenders = new List<string>();
        foreach (var file in files)
        {
            var path = $"src/Modules/Mise/Web/Components/{file}";
            var text = File.ReadAllText(RepoPaths.Of(path));
            offenders.AddRange(LiteralClass().Matches(text)
                .SelectMany(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Where(LegacyClasses.Contains)
                .Distinct()
                .Select(c => $"{path}: class \"{c}\""));
            if (text.Contains("style=", StringComparison.Ordinal))
            {
                offenders.Add($"{path}: inline style=");
            }
        }

        Assert.Empty(offenders);
    }

    /// <summary>The body of the first rule whose opening (up to and including the brace) matches.</summary>
    private static string Block(string css, string opening)
    {
        var match = Regex.Match(css, opening);
        Assert.True(match.Success, $"No rule matching {opening} in {StylesheetPath}.");
        var start = match.Index + match.Length;
        var end = css.IndexOf('}', start);
        return css[start..end];
    }

    /// <summary>Custom property declarations in a rule body, as name (without dashes) → value.</summary>
    private static Dictionary<string, string> Declarations(string body) =>
        body.Split(';')
            .Select(d => d.Trim())
            .Where(d => d.StartsWith("--", StringComparison.Ordinal))
            .Select(d => d.Split(':', 2))
            .ToDictionary(p => p[0].Trim()[2..], p => p[1].Trim());

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        Assert.Matches("^#[0-9A-Fa-f]{6}$", hex);
        double Channel(int i)
        {
            var c = int.Parse(hex.AsSpan(1 + (i * 2), 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(0)) + (0.7152 * Channel(1)) + (0.0722 * Channel(2));
    }

    private static string StripComments(string css) => Comment().Replace(css, "");

    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\(")]
    private static partial Regex RawColour();

    [GeneratedRegex(@"^--[a-z0-9-]+\s*:")]
    private static partial Regex CustomProperty();

    [GeneratedRegex("class=\"([^\"@]*)\"")]
    private static partial Regex LiteralClass();

    [GeneratedRegex(@"^var\(--([a-z0-9-]+)\)$")]
    private static partial Regex VarOf();

    [GeneratedRegex(@"^light-dark\(((?:[^,()]|\([^)]*\))+),((?:[^,()]|\([^)]*\))+)\)$")]
    private static partial Regex LightDark();

    [GeneratedRegex("^#[0-9a-fA-F]{3}$")]
    private static partial Regex ShortHex();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    /// <summary>Cook mode is a class of the page's own main, the scope's root, which a rule inside the scope reaches only by :scope.</summary>
    [Fact]
    public void Cook_modes_own_rules_reach_the_page_itself()
    {
        var css = Css;
        Assert.DoesNotMatch(@"(?m)^\s*\.cook-mode\b", css);
        Assert.Contains(":is(:scope, *).cook-mode {", css);
    }
}
