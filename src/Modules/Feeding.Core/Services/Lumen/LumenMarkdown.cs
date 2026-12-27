using Markdig;

namespace Feeding.Services.Lumen;

/// <summary>
/// Renders an assistant reply's Markdown to HTML for the chat bubble. Raw HTML in
/// the model output is escaped (<c>DisableHtml</c>) as an XSS guard — only the
/// Markdown-derived tags (p / ul / li / strong / em / code / a / h*) are emitted.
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
        => string.IsNullOrEmpty(markdown) ? string.Empty : Markdown.ToHtml(markdown, Pipeline);
}
