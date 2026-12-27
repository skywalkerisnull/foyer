using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Feeding.Services.Lumen;

/// <summary>
/// Renders an assistant reply's Markdown to HTML. The model has read the family's notes, so what it writes may not
/// run or fetch anything: raw HTML is escaped, a picture becomes its words, and only https, http, mailto and tel links
/// that name their site stay links.
/// Single newlines become &lt;br&gt; so chat replies read naturally.
/// </summary>
public static class LumenMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UseSoftlineBreakAsHardlineBreak()
        .UsePipeTables()       // GFM tables: | a | b |
        .UseAutoLinks()        // bare URLs → links
        .UseTaskLists()        // - [ ] / - [x]
        .UseEmphasisExtras()   // ~~strikethrough~~ etc.
        .Build();

    public static string ToHtml(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return string.Empty;
        var document = Markdown.Parse(markdown, Pipeline);
        // The innermost first, so that a link around a picture is seen with the picture's words in it.
        foreach (var link in document.Descendants<LinkInline>().Reverse().ToList())
        {
            if (link.IsImage || !Allowed(link.GetDynamicUrl?.Invoke() ?? link.Url)) link.ReplaceBy(new ContainerInline());
        }

        foreach (var link in document.Descendants<AutolinkInline>().ToList())
        {
            if (!link.IsEmail && !Allowed(link.Url)) link.ReplaceBy(new LiteralInline(link.Url));
        }

        // The page has headings of its own, above these.
        foreach (var heading in document.Descendants<HeadingBlock>()) heading.Level = Math.Min(6, heading.Level + 2);
        return document.ToHtml(Pipeline);
    }

    private static bool Allowed(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var to) && to.Scheme is "https" or "http" or "mailto" or "tel" && url!.StartsWith(to.Scheme + ":", StringComparison.OrdinalIgnoreCase);
}
