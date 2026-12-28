using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Foyer.Host.Parts;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Foyer.Host.Lumen;

/// <summary>
/// An answer as a page shows it. A model wrote it, after reading things other people wrote, so it can neither run nor fetch anything: HTML is shown as it's
/// typed, a picture becomes its words, and a link is one only when it goes to a page of Foyer's.
/// </summary>
internal static partial class LumenText
{
    private static readonly string[] Pages = ["calendar", "attention", "search", "people", "notifications", "settings", "time-zone", "connections", "assistants"];
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().UseSoftlineBreakAsHardlineBreak().UsePipeTables().Build();

    public static string ToHtml(string text, ModuleSet modules)
    {
        try
        {
            return Shown(text, modules);
        }
#pragma warning disable CA1031 // Whatever a model wrote, the page has to open: one nested too deep is refused by the parser.
        catch (Exception)
#pragma warning restore CA1031
        {
            return $"<p>{System.Net.WebUtility.HtmlEncode(text)}</p>";
        }
    }

    /// <summary>
    /// Text that is what it looks like, and that the database can hold: no NUL or other control character but a tab and a new line, nothing that makes what follows read in the other
    /// direction, and no half of a character.
    /// </summary>
    public static string Clean(string text) => string.Concat(text.EnumerateRunes().Where(r => r.Value is '\n' or '\r' or '\t' || !(Rune.IsControl(r) || r.Value is (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069))));

    /// <summary>At most so many letters, never part of a character, however many it's made of.</summary>
    public static string Cut(string text, int most)
    {
        if (text.Length <= most) return text;
        var length = 0;
        while (StringInfo.GetNextTextElementLength(text, length) is var next && length + next <= most) length += next;
        // One made of more than there's room for.
        if (length == 0) length = char.IsHighSurrogate(text[most - 1]) ? most - 1 : most;
        return text[..length];
    }

    private static string Shown(string text, ModuleSet modules)
    {
        var document = Markdown.Parse(text, Pipeline);
        // The innermost first, so a link around a picture is seen with the picture's words in it.
        foreach (var link in document.Descendants<LinkInline>().Reverse().ToList())
        {
            if (link.IsImage || !IsOurs(link.GetDynamicUrl?.Invoke() ?? link.Url, modules)) link.ReplaceBy(new ContainerInline());
        }

        foreach (var link in document.Descendants<AutolinkInline>().ToList()) link.ReplaceBy(new LiteralInline(link.Url));
        // The page has headings of its own, above these.
        foreach (var heading in document.Descendants<HeadingBlock>()) heading.Level = Math.Min(6, heading.Level + 2);
        return document.ToHtml(Pipeline);
    }

    /// <summary>A page of a part's or the shell's: not the API, a file, another site, or anything a browser might read as one.</summary>
    internal static bool IsOurs(string? url, ModuleSet modules)
    {
        if (url is null || !Plain().IsMatch(url)) return false;
        var pieces = url.Split('?', '#')[0].Split('/');
        // A browser takes these out, and where it then goes isn't what was looked at here.
        if (Climbs().IsMatch(url.Split('?', '#')[0])) return false;
        return url == "/" || Pages.Contains(pieces[1]) || (modules.Known.Any(m => m.Id == pieces[1]) && (pieces.Length < 3 || (pieces[2] is not ("v1" or "hubs" or "offline") && !pieces[2].StartsWith('_'))));
    }

    [GeneratedRegex(@"/(?:\.|%2e){1,2}(?:/|\z)|%2f|%5c|%25", RegexOptions.IgnoreCase)]
    private static partial Regex Climbs();
    [GeneratedRegex(@"^/(?:[A-Za-z0-9][A-Za-z0-9\-_./=&?%#:,+~]*)?\z")]
    private static partial Regex Plain();
}
