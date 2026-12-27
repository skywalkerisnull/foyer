namespace Feeding.Services.FeatureFlags;

/// <summary>
/// Canonical feature-flag keys. All of them — including the master
/// <see cref="ChatbotEnabled"/> — are governed by Microsoft.FeatureManagement via
/// the DB-backed provider, so they can be toggled live from the admin UI with no
/// restart (config supplies the shipped default; a DB override wins). ADR-0005.
/// </summary>
public static class FeatureFlagKeys
{
    /// <summary>Master switch — turns the whole assistant on/off.</summary>
    public const string ChatbotEnabled = "Chatbot.Enabled";

    public const string ChatbotChat = "Chatbot.Chat";
    public const string ChatbotExplain = "Chatbot.Explain";
    public const string ChatbotProactiveFlags = "Chatbot.ProactiveFlags";

    /// <summary>Lets Lumen propose creating catalog entries (ingredients/foods/meals) for confirmation. ADR-0008.</summary>
    public const string ChatbotCreateCatalog = "Chatbot.CreateCatalog";

    /// <summary>Lets Lumen propose logging a generic event for confirmation. ADR-0008.</summary>
    public const string ChatbotCreateEvents = "Chatbot.CreateEvents";

    /// <summary>Lets Lumen recommend new foods / meal ideas (incl. not-yet-introduced allergen groups). ADR-0009.</summary>
    public const string ChatbotSuggest = "Chatbot.Suggest";

    /// <summary>Lets Lumen propose creating/editing the 14-day meal plan for confirmation. ADR-0008/0009.</summary>
    public const string ChatbotCreatePlan = "Chatbot.CreatePlan";

    /// <summary>AppSettings row-key prefix for persisted runtime overrides.</summary>
    public const string OverrideKeyPrefix = "FeatureFlag:";
}
