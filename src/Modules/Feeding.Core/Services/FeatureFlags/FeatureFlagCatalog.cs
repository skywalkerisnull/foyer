namespace Feeding.Services.FeatureFlags;

/// <summary>Describes a runtime feature flag for display + default resolution.</summary>
public sealed record FeatureFlagInfo(string Key, string Title, string Description, bool Default);

/// <summary>
/// The set of runtime flags the app knows about. Drives the admin toggle UI and
/// the custom <c>IFeatureDefinitionProvider</c>'s enumeration. Adding a flag here
/// (plus a default in the <c>FeatureManagement</c> config section) is all that's
/// needed for it to appear in the admin screen and be evaluable.
/// </summary>
public static class FeatureFlagCatalog
{
    /// <summary>The master switch — rendered as its own toggle, above the granular levers.</summary>
    public static readonly FeatureFlagInfo Master = new(
        FeatureFlagKeys.ChatbotEnabled,
        "Lumen assistant",
        "Master switch for the whole assistant. Off = the assistant is completely hidden.",
        false);

    public static readonly IReadOnlyList<FeatureFlagInfo> RuntimeFlags = new List<FeatureFlagInfo>
    {
        new(FeatureFlagKeys.ChatbotChat, "Chat & tool-calling",
            "Send / continue messages, run read-only data tools, and call the LLM. Off = read-only history only.",
            false),
        new(FeatureFlagKeys.ChatbotExplain, "Chart \"Explain\"",
            "On-demand plain-language summaries of charts.",
            false),
        new(FeatureFlagKeys.ChatbotProactiveFlags, "Proactive flags",
            "Let the assistant surface descriptive patterns in-chat.",
            false),
        new(FeatureFlagKeys.ChatbotCreateCatalog, "Create catalog (propose)",
            "Let Lumen propose new ingredients, foods and meals — you review + confirm before anything is saved.",
            false),
        new(FeatureFlagKeys.ChatbotCreateEvents, "Log events (propose)",
            "Let Lumen propose logging a milestone/injury/medical event/note — you review + confirm before it's saved.",
            false),
        new(FeatureFlagKeys.ChatbotSuggest, "Food recommendations",
            "Let Lumen recommend new foods / meal ideas (incl. allergen groups not yet introduced), as general guidance.",
            false),
        new(FeatureFlagKeys.ChatbotCreatePlan, "Meal planning (propose)",
            "Let Lumen propose creating/editing the 14-day meal plan — you review + confirm before it's saved.",
            false),
    };

    public static FeatureFlagInfo? Find(string key) =>
        RuntimeFlags.FirstOrDefault(f => f.Key == key);
}
