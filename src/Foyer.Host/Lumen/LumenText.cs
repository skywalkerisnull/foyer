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
        return url == "/" || Pages.Contains(pieces[1]) || (modules.Known.Any(m => m.Id == pieces[1]) && (pieces.Length < 3 || (pieces[2] is not ("v1" or "hubs" or "offline") && !pieces[2].StartsWith('_'))));
    }

    [GeneratedRegex(@"^/(?:[A-Za-z0-9][A-Za-z0-9\-_./=&?%#:,+~]*)?\z")]
    private static partial Regex Plain();
}
