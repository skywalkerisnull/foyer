namespace Feeding.Services.FeatureFlags;

/// <summary>
/// Semantic capability surface the UI (and the chatbot) binds to instead of raw
/// flag names. All flags — including the master — are now DB-backed runtime flags
/// (ADR-0005), so these are async reads.
///
/// NOTE: the MVC <c>&lt;feature&gt;</c> tag helper / <c>[FeatureGate]</c> do not work
/// inside Blazor components — components consume this service.
/// </summary>
public interface IChatbotCapabilities
{
    /// <summary>Master switch — the whole assistant on/off.</summary>
    Task<bool> IsEnabledAsync();

    /// <summary>History/logs readable whenever the master is on (incl. logs-only).</summary>
    Task<bool> CanViewLogsAsync();

    /// <summary>Whether the language model is told the baby's name, or only "the baby".</summary>
    bool NamesTheBaby => true;

    Task<bool> CanChatAsync();
    Task<bool> CanExplainAsync();
    Task<bool> CanProactiveFlagsAsync();

    /// <summary>Lumen may propose creating catalog entries (ingredients/foods/meals). ADR-0008.</summary>
    Task<bool> CanCreateCatalogAsync();

    /// <summary>Lumen may propose logging a generic event. ADR-0008.</summary>
    Task<bool> CanCreateEventsAsync();

    /// <summary>Lumen may recommend new foods / meal ideas (general guidance). ADR-0009.</summary>
    Task<bool> CanSuggestAsync();

    /// <summary>Lumen may propose creating/editing the 14-day meal plan. ADR-0008/0009.</summary>
    Task<bool> CanCreatePlanAsync();

    /// <summary>A human-readable reason chat is unavailable, or <c>null</c> when fully live.</summary>
    Task<string?> GetDisabledReasonAsync();
}
