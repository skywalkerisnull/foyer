using Feeding.Services.FeatureFlags;
using Foyer;
using Microsoft.Extensions.Configuration;

namespace Feeding.Module;

/// <summary>What the household lets Lumen do (Foyer's ADR-0008). Read each time, as a change holds from then.</summary>
public sealed class LumenSettings(IConfiguration configuration) : IChatbotCapabilities
{
    private const string Section = "Feeding:Lumen:";

    public static IReadOnlyList<Setting> All { get; } =
    [
        Setting.Flag("feeding.lumen", Section + "Enabled", "Lumen", "Answers questions about the baby's records. Asking sends the question and what it looks up, with the baby's age, weight, medicines and notes, to the company that runs the language model.", on: false),
        Setting.Flag("feeding.lumen.patterns", Section + "Patterns", "Lumen points out patterns", "Says what it notices, such as a long gap between feeds, without being asked.", on: true),
        Setting.Flag("feeding.lumen.foods", Section + "Foods", "Lumen suggests foods", "New foods and meals to try, as general guidance.", on: true),
        Setting.Flag("feeding.lumen.events", Section + "Events", "Lumen drafts events", "Firsts, falls and appointments. Nothing is saved until someone confirms it.", on: true),
        Setting.Flag("feeding.lumen.catalog", Section + "Catalog", "Lumen drafts foods and meals", "Nothing is saved until someone confirms it.", on: true),
        Setting.Flag("feeding.lumen.plan", Section + "Plan", "Lumen drafts the solids plan", "Nothing is saved until someone confirms it.", on: true),
    ];

    /// <summary>Why it can't be asked, or null when it can.</summary>
    public string? Off => !Is("Enabled", false) ? "Lumen is turned off. An adult can turn it on in Settings." : string.IsNullOrWhiteSpace(configuration["Lumen:LiteLlm:BaseUrl"]) ? "Lumen has no language model to ask yet." : null;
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
