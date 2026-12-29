using System.ComponentModel.DataAnnotations;

namespace Feeding.Models.Chat;

/// <summary>
/// A Lumen conversation. Shared across caregivers (no per-user filter); user
/// messages carry their own author for the log. Carries the source attribution
/// + context range it was opened with so the Lumen log can show them and resume
/// can restore them. Soft-deleted. See ADR-0003 and
/// docs/features/lumen-entry-points-and-handoffs.md.
/// </summary>
public class ChatConversation : IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }

    /// <summary>Auto-derived from the first user message (trimmed).</summary>
    [MaxLength(200)]
    public string Title { get; set; } = "New chat";

    /// <summary>Entra object id / name of the caregiver who started the chat.</summary>
    [MaxLength(200)]
    public string? CreatedByUserId { get; set; }

    [MaxLength(200)]
    public string? CreatedByName { get; set; }

    /// <summary>The LiteLLM model alias used for this conversation (e.g. "lumen-mock", "deepseek").</summary>
    [MaxLength(100)]
    public string? ModelAlias { get; set; }

    /// <summary>Human label for the source-attribution chip, e.g. "Sleep chart", "Timeline · 7D".</summary>
    [MaxLength(120)]
    public string? SourceLabel { get; set; }

    /// <summary>Which entry point opened the chat.</summary>
    public LumenSourceKind SourceKind { get; set; } = LumenSourceKind.General;

    /// <summary>The context range used (a ChartRange name, or a custom-window key). Null ⇒ server default.</summary>
    [MaxLength(60)]
    public string? RangeKey { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Pinned/favourited — surfaces in a "Pinned" group, ordered first.</summary>
    public bool IsPinned { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public List<ChatMessage> Messages { get; set; } = new();
}
