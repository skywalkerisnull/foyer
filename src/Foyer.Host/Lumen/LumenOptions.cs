using Foyer.Host.Parts;
using System.Security.Claims;

namespace Foyer.Host.Lumen;

/// <summary>
/// Where Lumen's answers come from: one LiteLLM gateway and the name of a model there (<c>Lumen:LiteLlm</c>), and who that sends things on to
/// (<c>Lumen:SentTo</c>). Whoever runs the container says all of it. Without any one of them there's no Lumen.
/// </summary>
internal sealed class LumenOptions
{
    public const string Section = "Lumen:LiteLlm", SentToKey = "Lumen:SentTo";

    /// <summary>"http://litellm:4000". The names are those Feeding's own Lumen has, so one gateway can serve both until that has moved in.</summary>
    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string DefaultModel { get; set; } = "";
    /// <summary>How long the gateway may say nothing before it's given up on.</summary>
    public int QuietSeconds { get; set; } = 90;

    public static LumenOptions Of(IConfiguration configuration) => configuration.GetSection(Section).Get<LumenOptions>() ?? new();

    public static bool IsSet(IConfiguration configuration) =>
        Of(configuration) is { DefaultModel.Length: > 0 } o && Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var at) && at.Scheme is "http" or "https" && !string.IsNullOrWhiteSpace(configuration[SentToKey]);

    /// <summary>
    /// The switch for all of it is on where there's a gateway and off where there isn't. The front says so in <c>home.settings</c>, as for any setting, which is
    /// how a part's own container knows whether its pages link to Lumen.
    /// </summary>
    public static void SetUsual(ConfigurationManager configuration)
    {
        if (!IsSet(configuration)) configuration.AddInMemoryCollection([new(LumenSettings.OnKey, "false")]);
        else ((IConfigurationBuilder)configuration).Sources.Insert(0, new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource { InitialData = [new(LumenSettings.OnKey, "true")] });
    }
}

/// <summary>What the household decides about it, on the settings page.</summary>
internal static class LumenSettings
{
    public const string OnKey = "Lumen:On", RoundsKey = "Lumen:Rounds", LengthKey = "Lumen:Length", DailyKey = "Lumen:AnswersADay";

    public static IReadOnlyList<Setting> Ours { get; } =
    [
        Setting.Flag("home.lumen", OnKey, "Lumen", "Off, it answers nobody, whatever is on in the parts. Conversations are kept.", on: false),
        Setting.Number("home.lumen_rounds", RoundsKey, "Lumen: looking things up", "How many times it may look things up for one answer.", 6, 1, 12),
        Setting.Number("home.lumen_length", LengthKey, "Lumen: longest answer", "In tokens, about four letters each. Models that think first use it for that too.", 8000, 500, 16000),
        Setting.Number("home.lumen_daily", DailyKey, "Lumen: answers a day", "For each person.", 30, 1, 500),
    ];

    /// <summary>A part's own switch. Not called "{part}.lumen": Feeding has one of those, for its own.</summary>
    public static Setting For(ModuleInfo part, string? sentTo) => Setting.Flag($"{part.Id}.lumen_looks", KeyOf(part.Id), "Lumen",
        $"Lets Lumen look things up in {part.Name} for whoever is asking, and suggest changes for them to press. What it's asked and what it looks up is sent to {(string.IsNullOrWhiteSpace(sentTo) ? "the model's provider" : sentTo.Trim())}.", on: false);

    public static string KeyOf(string part) => "Lumen:Parts:" + part;
    public static bool IsOne(Setting setting) => setting.Key.StartsWith("Lumen:", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Where Lumen may look for someone: the parts turned on for it that they can open. Asked again before everything it does.</summary>
internal sealed class LumenParts(ModuleSet modules, PartsStore parts, IConfiguration configuration)
{
    public bool On => configuration.GetValue<bool>(LumenSettings.OnKey);

    public async Task<IReadOnlyList<ModuleInfo>> ForAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var theirs = new List<ModuleInfo>();
        // An assistant from outside isn't given another to ask.
        if (!On || !user.IsMember() || user.IsAssistant()) return theirs;
        foreach (var part in modules.Known.Where(m => modules.WithLumen.Contains(m.Id) && configuration.GetValue<bool>(LumenSettings.KeyOf(m.Id))))
        {
            if (await parts.StateAsync(part.Id, user, ct: ct) != PartState.Hidden) theirs.Add(part);
        }

        return theirs;
    }
}
