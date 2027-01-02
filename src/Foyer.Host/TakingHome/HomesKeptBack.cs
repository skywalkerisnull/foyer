namespace Foyer.Host.TakingHome;

/// <summary>What of Foyer's own tables isn't in a home's copy. A part says the same of its own (<see cref="IModule.KeptBack"/>).</summary>
internal static class HomesKeptBack
{
    private const string Running = "How this Foyer is run, and nothing of the home’s.";

    public static readonly IReadOnlyList<KeptBack> All =
    [
        new("sign_ins", KeptBack.SignIn),
        new("people", KeptBack.SignIn, "subject"),
        new("people", "Where someone’s own phone last was.", "device_zone"),
        new("merges", KeptBack.SignIn, "by_subject", "by_issuer", "by_object_id"),
        new("connections", "A key to somebody’s account. Connect it again from the new place.", "secret", "account"),
        new("push_devices", "An address and a key that messages can be sent to a phone with."),
        new("calendars", "Whoever has a calendar’s address can often read it, and what it’s called is its owner’s own. What they share of it is here.", "address", "source_id", "name"),
        new("lumen_conversations", KeptBack.Own),
        new("lumen_messages", KeptBack.Own),
        new("lumen_drafts", KeptBack.Own),
        new("lumen_use", KeptBack.Own),
        new("assistant_grants", KeptBack.Own),
        new("assistant_asks", KeptBack.Own),
        new("assistant_acts", KeptBack.Own),
        new("notification_choices", KeptBack.Own),
        new("notifications_sent", KeptBack.Own),
        new("notices", KeptBack.Own),
        new("heard_back", KeptBack.Own),
        new("cleared_attention", KeptBack.Own),
        new("setup_own_steps", KeptBack.Own),
        new("setting_values", "What one person chose is their own, and what’s set for the whole server isn’t the home’s.") { Where = NotTheHomes },
        new("setting_changes", "What one person chose is their own, and what’s set for the whole server isn’t the home’s.") { Where = NotTheHomes },
        new("settings", "From before there were levels of settings. What’s chosen is in setting_values."),
        new("settings_version", Running),
        new("parts", Running, "is_installed", "features", "files", "instance", "seen_at", "started_at"),
        new("sent_changes", KeptBack.Sent),
        new("exports", "The copies themselves."),
    ];

    /// <summary>Not <see cref="Home.From.Household"/>, nor one of what a part looks after.</summary>
    private const string NotTheHomes = "level NOT IN (4, 5)";
}
