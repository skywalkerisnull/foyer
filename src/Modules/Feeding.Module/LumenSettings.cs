using Feeding.Services.FeatureFlags;
using Microsoft.Extensions.Configuration;

namespace Feeding.Module;

/// <summary>
/// What the Lumen Feeding had of its own may do: nothing. Foyer's answers here now (FeedingLumen.cs, Foyer's ADR-0022). It knows nothing of the switch over all AI models, nor of who the household has agreed may receive its records, so it
/// doesn't start whatever is set, and has no switches. What was said before can still be read.
/// </summary>
/// <param name="starts">Only its own tests say so.</param>
public sealed class LumenSettings(IConfiguration configuration, bool starts = false) : IChatbotCapabilities
{
    private const string Section = "Feeding:Lumen:";

    /// <summary>Why it can't be asked, or null when it can.</summary>
    public string? Off => !starts || !Is("Enabled", false) ? "This is what was asked before. Lumen is Foyer's now: the button at the top asks it about these records." : string.IsNullOrWhiteSpace(configuration["Lumen:LiteLlm:BaseUrl"]) ? "Lumen has no language model to ask yet." : null;
    public bool On => Off is null;
    /// <summary>It answers as well without it. A name someone typed in a note still goes with the note.</summary>
    public bool NamesTheBaby => false;
    public bool Events => On && Is("Events", true);
    public bool Food => On && (Is("Foods", true) || Is("Catalog", true));

    private bool Is(string flag, bool usual) => bool.TryParse(configuration[Section + flag], out var on) ? on : usual;

    Task<bool> IChatbotCapabilities.IsEnabledAsync() => Task.FromResult(On);
    Task<bool> IChatbotCapabilities.CanViewLogsAsync() => Task.FromResult(true);
    Task<bool> IChatbotCapabilities.CanChatAsync() => Task.FromResult(On);
    Task<bool> IChatbotCapabilities.CanExplainAsync() => Task.FromResult(false);
    Task<bool> IChatbotCapabilities.CanProactiveFlagsAsync() => Task.FromResult(On && Is("Patterns", true));
    Task<bool> IChatbotCapabilities.CanCreateCatalogAsync() => Task.FromResult(On && Is("Catalog", true));
    Task<bool> IChatbotCapabilities.CanCreateEventsAsync() => Task.FromResult(Events);
    Task<bool> IChatbotCapabilities.CanSuggestAsync() => Task.FromResult(On && Is("Foods", true));
    Task<bool> IChatbotCapabilities.CanCreatePlanAsync() => Task.FromResult(On && Is("Plan", true));
    Task<string?> IChatbotCapabilities.GetDisabledReasonAsync() => Task.FromResult(Off);
}
