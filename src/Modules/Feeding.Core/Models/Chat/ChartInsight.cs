using System.ComponentModel.DataAnnotations;

namespace Feeding.Models.Chat;

/// <summary>
/// Cached on-demand "Explain this chart" summary, keyed by chart + range so a
/// repeat view is instant and free. Gated by Chatbot.Explain. See ADR-0003 and
/// docs/features/chatbot-chart-explain.md.
/// </summary>
public class ChartInsight : IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }

    /// <summary>Stable identifier for the chart (e.g. "sleep", "intake").</summary>
    [MaxLength(100)]
    public string ChartKey { get; set; } = string.Empty;

    /// <summary>The range the summary covers (ChartRange name; custom ranges include from/to).</summary>
    [MaxLength(100)]
    public string RangeKey { get; set; } = string.Empty;

    public string Summary { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? ModelAlias { get; set; }

    public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;
}
