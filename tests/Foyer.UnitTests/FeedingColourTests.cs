using System.Globalization;
using System.Text.RegularExpressions;
using Feeding.Module;
using Feeding.Module.Web;

namespace Foyer.UnitTests;

/// <summary>A colour for each child: given out without asking, readable, apart from each other and from the warnings, by sums on what feeding.css says.</summary>
public sealed class FeedingColourTests
{
    private static readonly string Css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Modules/Feeding.Module/assets/feeding.css"));

    private const int Light = 0, Dark = 1;
    private static readonly string[] Ground = ["#efeae0", "#0e1115"], Surface = ["#faf6ec", "#181c23"], Ink = ["#1a1612", "#eceef2"], Soft = ["#5f5546", "#a3aab6"], On = ["#ffffff", "#101318"];
    // Amber, red, Foyer's bad and warn; then Lumen's violet.
    private static readonly string[][] Warnings = [["#744000", "#8e2e2e", "#a8261b", "#6f5200"], ["#ffb770", "#ff8080", "#ff9c8f", "#f0cb5c"]];
    private static readonly string[] Lumen = ["#6d3fd1", "#9b75ff"];

    private static string Of(string colour, int mode)
    {
        var found = Regex.Matches(Css, $@"data-colour={colour}\]\)?\{{--kid:light-dark\((#\w{{6}}),(#\w{{6}})\)\}}").Select(m => m.Groups[mode + 1].Value).Distinct().ToList();
        // The page's and the heading's are one and the same.
        return Assert.Single(found);
    }

    [Theory, InlineData(Light), InlineData(Dark)]
    public void Words_are_readable_on_every_wash_and_button_and_warnings_still_stand_out(int mode)
    {
        foreach (var (id, _) in ChildColours.All)
        {
            var kid = Rgb(Of(id, mode));
            var (page, bar, card) = (Mix(kid, Rgb(Ground[mode]), .12), Mix(kid, Rgb(Ground[mode]), .22), Mix(kid, Rgb(Surface[mode]), .04));
            var band = Mix(kid, Rgb(Surface[mode]), .22);
            (string What, double[] On, string Text)[] said = [("button", kid, On[mode]), ("bar", bar, Ink[mode]), ("band", band, Ink[mode]), ("soft on the page", page, Soft[mode]), ("soft on a card", card, Soft[mode]),
                .. Warnings[mode].SelectMany(w => new[] { ("warning on the page", page, w), ("warning on a card", card, w) })];
            foreach (var (what, on, text) in said) Assert.True(Contrast(Rgb(text), on) >= 4.5, $"{id}: {text} {what} is {Contrast(Rgb(text), on):0.00}");
        }
    }

    [Theory, InlineData(Light), InlineData(Dark)]
    public void Any_two_can_be_told_apart_with_the_common_kinds_of_colour_blindness_too(int mode)
    {
        var all = ChildColours.All.Select(c => (c.Id, Rgb: Rgb(Of(c.Id, mode)))).ToList();
        foreach (var (a, i) in all.Select((c, i) => (c, i)))
        {
            foreach (var b in all.Skip(i + 1))
            {
                // As seen by most, then without red, without green and without blue. By most, lightness alone counts for less.
                var apart = Seen.Select((m, n) => Distance(Lab(a.Rgb, m), Lab(b.Rgb, m)) / (n == 0 ? 1.6 : 1)).Min();
                Assert.True(apart >= 7.5, $"{a.Id} and {b.Id}: {apart:0.0}");
            }

            // And none reads as amber, red or Lumen.
            foreach (var other in (string[])[.. Warnings[mode], Lumen[mode]]) Assert.True(Distance(Lab(a.Rgb, Seen[0]), Lab(Rgb(other), Seen[0])) >= 7.5, $"{a.Id} and {other}");
        }
    }

    /// <summary>The late time is amber or red on Foyer's own surfaces too, where no child's tint is: the Home card.</summary>
    [Theory, InlineData(Light), InlineData(Dark)]
    public void The_time_since_a_feed_is_readable_late_and_the_band_rules_colour_it(int mode)
    {
        foreach (var band in (string[])["amber", "red"])
        {
            Assert.Matches($@"\.long\[data-band={band}\][^{{}}]*\{{color:var\(--{band}\)", Css);
            var colour = Regex.Match(Css, $@"--{band}:light-dark\((#\w{{6}}),(#\w{{6}})\)").Groups[mode + 1].Value;
            foreach (var on in (string[])[Surface[mode], Ground[mode]]) Assert.True(Contrast(Rgb(colour), Rgb(on)) >= 4.5, $"{band} on {on}");
        }
    }

    [Theory, InlineData(Light), InlineData(Dark)]
    public void Log_stands_out_from_every_bar_and_its_plus_from_it(int mode)
    {
        double[] Named(string name) => Rgb(Regex.Match(Css, $@"--{name}:light-dark\((#\w{{6}}),(#\w{{6}})\)").Groups[mode + 1].Value);
        var tile = Named("log");
        Assert.True(Contrast(Named("on-log"), tile) >= 4.5);
        foreach (var bar in ChildColours.All.Select(c => (c.Id, Mix(Rgb(Of(c.Id, mode)), Rgb(Ground[mode]), .22))).Append(("nobody's", Rgb(Ground[mode]))))
            Assert.True(Contrast(tile, bar.Item2) >= 4.5, $"{bar.Item1}: {Contrast(tile, bar.Item2):0.00}");
    }

    [Fact]
    public void Each_child_is_given_the_first_nobody_else_has_and_keeps_what_was_chosen()
    {
        var given = ChildColours.Of([(3, null), (1, null), (2, "blue"), (4, "none such")]);
        Assert.Equal(("pink", "blue", "green", "plum"), (given[1], given[2], given[3], given[4]));
        Assert.Equal("blue", ChildColours.Next(ChildColours.All.Select(c => c.Id)));
    }

    [Theory, InlineData("/feeding/timeline/feed/5", "/feeding/timeline"), InlineData("/feeding/lumen/7", "/feeding/lumen"), InlineData("/feeding/lumen/new", null), InlineData("/feeding/charts/growth", null)]
    public void A_page_about_one_record_goes_to_its_list_for_another_child(string path, string? list)
    {
        var page = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        page.Request.Path = path;
        Assert.Equal(list, SamePage.ListFor(page.Request));
    }

    private static readonly double[][] Seen =
    [
        [1, 0, 0, 0, 1, 0, 0, 0, 1],
        [.152286, 1.052583, -.204868, .114503, .786281, .099216, -.003882, -.048116, 1.051998],
        [.367322, .860646, -.227968, .280085, .672501, .047413, -.011820, .042940, .968881],
        [1.255528, -.076749, -.178779, -.078411, .930809, .147602, .004733, .691367, .303900],
    ];

    private static double[] Rgb(string hex) => [.. Enumerable.Range(0, 3).Select(i => int.Parse(hex.AsSpan(1 + i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0)];
    private static double[] Mix(double[] a, double[] b, double of) => [.. a.Select((v, i) => v * of + b[i] * (1 - of))];
    private static double Linear(double c) => c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
    private static double Luminance(double[] c) => .2126 * Linear(c[0]) + .7152 * Linear(c[1]) + .0722 * Linear(c[2]);
    private static double Contrast(double[] a, double[] b) => (Math.Max(Luminance(a), Luminance(b)) + .05) / (Math.Min(Luminance(a), Luminance(b)) + .05);
    private static double Distance(double[] a, double[] b) => Math.Sqrt(a.Select((v, i) => (v - b[i]) * (v - b[i])).Sum());

    /// <summary>Oklab, of what's seen.</summary>
    private static double[] Lab(double[] c, double[] m)
    {
        var v = c.Select(Linear).ToArray();
        var rgb = Enumerable.Range(0, 3).Select(i => Math.Clamp(m[i * 3] * v[0] + m[i * 3 + 1] * v[1] + m[i * 3 + 2] * v[2], 0, 1)).ToArray();
        var l = Math.Cbrt(.4122214708 * rgb[0] + .5363325363 * rgb[1] + .0514459929 * rgb[2]);
        var mid = Math.Cbrt(.2119034982 * rgb[0] + .6806995451 * rgb[1] + .1073969566 * rgb[2]);
        var s = Math.Cbrt(.0883024619 * rgb[0] + .2817188376 * rgb[1] + .6299787005 * rgb[2]);
        return [100 * (.2104542553 * l + .7936177850 * mid - .0040720468 * s), 100 * (1.9779984951 * l - 2.4285922050 * mid + .4505937099 * s), 100 * (.0259040371 * l + .7827717662 * mid - .8086757660 * s)];
    }
}
