using Feeding.Models.Chat;

namespace Feeding.Services.Lumen;

/// <summary>
/// Scoped (per-circuit) coordinator that lets any entry point — the FAB, inline
/// buttons, the "Summarise" pill, or the Lumen log — open the single shared
/// <c>LumenChatHost</c> with a context. The host subscribes to <see cref="OnChanged"/>.
/// Carries the handoff context (ADR / lumen-entry-points-and-handoffs.md): inline
/// opens pre-fill a prompt but never auto-send.
/// </summary>
public sealed class LumenUiState
{
    public bool IsOpen { get; private set; }
    public LumenSourceKind Kind { get; private set; } = LumenSourceKind.General;
    public string? SourceLabel { get; private set; }
    public string? RangeKey { get; private set; }
    public string? PrefillPrompt { get; private set; }
    public int? ResumeConversationId { get; private set; }

    /// <summary>Increments on every open so the host re-initialises even if already open.</summary>
    public int OpenToken { get; private set; }

    public event Func<Task>? OnChanged;

    public Task OpenEmptyAsync() => SetAsync(LumenSourceKind.General, null, null, null, null);

    public Task OpenScopedAsync(LumenSourceKind kind, string? sourceLabel, string? rangeKey, string? prefillPrompt)
        => SetAsync(kind, sourceLabel, rangeKey, prefillPrompt, null);

    public Task ResumeAsync(int conversationId)
        => SetAsync(LumenSourceKind.General, null, null, null, conversationId);

    public async Task CloseAsync()
    {
        IsOpen = false;
        await NotifyAsync();
    }

    private async Task SetAsync(LumenSourceKind kind, string? label, string? range, string? prefill, int? resumeId)
    {
        Kind = kind;
        SourceLabel = label;
        RangeKey = range;
        PrefillPrompt = prefill;
        ResumeConversationId = resumeId;
        IsOpen = true;
        OpenToken++;
        await NotifyAsync();
    }

    private async Task NotifyAsync()
    {
        if (OnChanged is not null) await OnChanged.Invoke();
    }
}
