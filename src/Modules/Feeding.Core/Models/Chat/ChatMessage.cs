using System.ComponentModel.DataAnnotations;
using NpgsqlTypes;

namespace Feeding.Models.Chat;

/// <summary>
/// A single message in a <see cref="ChatConversation"/>. Stores token usage and
/// tool-call records for replay/cost visibility. Soft-deleted. ADR-0003.
/// </summary>
public class ChatMessage
{
    public int Id { get; set; }

    public int ConversationId { get; set; }
    public ChatConversation? Conversation { get; set; }

    public ChatRole Role { get; set; }

    /// <summary>The text content (assistant/user/system) or a human summary for tool rows.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Caregiver name for user messages (attribution in the shared log).</summary>
    [MaxLength(200)]
    public string? AuthorName { get; set; }

    /// <summary>Raw assistant tool-call request(s), JSON (OpenAI tool_calls shape). Null if none.</summary>
    public string? ToolCallsJson { get; set; }

    /// <summary>For Role=Tool: the tool that produced this result.</summary>
    [MaxLength(100)]
    public string? ToolName { get; set; }

    /// <summary>For Role=Tool: the tool's JSON result that was fed back to the model.</summary>
    public string? ToolResultJson { get; set; }

    /// <summary>The tool_call id this tool result answers (OpenAI tool protocol). </summary>
    [MaxLength(100)]
    public string? ToolCallId { get; set; }

    /// <summary>
    /// For the final assistant reply: the model's working — pre-answer narration,
    /// tool-activity labels, and the reasoning block before <c>&lt;&lt;ANSWER&gt;&gt;</c> —
    /// as a JSON array of ordered steps. Shown in the collapsible "Worked through N
    /// steps" fold, so history/resumed chats can re-surface it (not just the answer).
    /// Null when there was no working. ADR-0003.
    /// </summary>
    public string? WorkingJson { get; set; }

    /// <summary>For a question: made by whoever asks, before sending, so that it's asked once. Null for anything today's app asked.</summary>
    public Guid? ClientId { get; set; }

    /// <summary>For a tool's draft: when and by whom it was confirmed, and what came of it. Written once.</summary>
    public DateTime? DraftConfirmedAt { get; set; }

    [MaxLength(200)]
    public string? DraftConfirmedBy { get; set; }
    public string? DraftOutcome { get; set; }

    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    /// <summary>
    /// Postgres full-text search vector generated over <see cref="Content"/>
    /// (GIN-indexed). Configured + populated only on Npgsql; ignored on the
    /// in-memory provider (tests/local). See FeedingContext.
    /// </summary>
    public NpgsqlTsVector SearchVector { get; set; } = null!;
}
