using Microsoft.FeatureManagement;

namespace Feeding.Services.FeatureFlags;

/// <summary>
/// Scoped implementation of <see cref="IChatbotCapabilities"/>. Every flag —
/// including the master <c>Chatbot.Enabled</c> — is read through
/// <see cref="IFeatureManager"/> (backed by the DB-aware provider), so toggles
/// take effect live with no restart. The granular levers are ANDed with the master.
/// </summary>
public sealed class ChatbotCapabilities : IChatbotCapabilities
{
    private readonly IFeatureManager _features;

    public ChatbotCapabilities(IFeatureManager features) => _features = features;

    public Task<bool> IsEnabledAsync() => _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled);

    public Task<bool> CanViewLogsAsync() => IsEnabledAsync();

    public async Task<bool> CanChatAsync()
        => await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotChat);

    public async Task<bool> CanExplainAsync()
        => await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotExplain);

    public async Task<bool> CanProactiveFlagsAsync()
        => await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotProactiveFlags);

    // Write capabilities require the master + chat + the specific create flag (ADR-0008).
    public async Task<bool> CanCreateCatalogAsync()
        => await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotChat)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotCreateCatalog);

    public async Task<bool> CanCreateEventsAsync()
        => await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotChat)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotCreateEvents);

    public async Task<bool> CanSuggestAsync()
        => await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotChat)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotSuggest);

    public async Task<bool> CanCreatePlanAsync()
        => await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotChat)
        && await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotCreatePlan);

    public async Task<string?> GetDisabledReasonAsync()
    {
        if (!await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotEnabled))
        {
            return "The assistant is turned off.";
        }
        if (!await _features.IsEnabledAsync(FeatureFlagKeys.ChatbotChat))
        {
            return "Chat is paused — viewing history only.";
        }
        return null;
    }
}
