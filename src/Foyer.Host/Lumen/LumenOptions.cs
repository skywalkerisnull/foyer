using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using System.Security.Claims;

namespace Foyer.Host.Lumen;

/// <summary>
/// Where every model's answers come from: one LiteLLM gateway (<c>Lumen:LiteLlm</c>). The model there that's the home's default, and who that sends things on to (<c>Lumen:SentTo</c>),
/// were here before there was a list (<see cref="ModelList"/>) and still work without it. Whoever runs the container says all of it. Without a gateway, or a model that says who receives things, there's no Lumen.
/// </summary>
internal sealed class LumenOptions
{
    public const string Section = "Lumen:LiteLlm", SentToKey = "Lumen:SentTo";

    /// <summary>"http://litellm:4000". The names are those Feeding's own Lumen has, so one gateway can serve both until that has moved in.</summary>
    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string DefaultModel { get; set; } = "";
    /// <remarks>The address and the key go together, and what's laid over the configuration can change between the reading of one and the other, so it's read until it says the same twice.</remarks>
    public static LumenOptions Of(IConfiguration configuration)
    {
        var one = Read(configuration);
        for (var tries = 0; tries < 5; tries++)
        {
            var two = Read(configuration);
            if ((one.BaseUrl, one.ApiKey) == (two.BaseUrl, two.ApiKey)) return two;
            one = two;
        }

        return one;
    }

    private static LumenOptions Read(IConfiguration configuration) => configuration.GetSection(Section).Get<LumenOptions>() ?? new();

    /// <summary>There's a gateway, and at least one model that says who receives what it's sent.</summary>
    public static bool IsSet(IConfiguration configuration) => Uri.TryCreate(Of(configuration).BaseUrl, UriKind.Absolute, out var at) && at.Scheme is "http" or "https" && ModelList.Offered(configuration).Count > 0;

    private const string QuietKey = Section + ":QuietSeconds";

    /// <summary>What the files say of it by its old name, brought inside what it may be now. Null when they say nothing that can be read.</summary>
    private static int? Quiet(IConfiguration configuration) =>
        int.TryParse(configuration[QuietKey], System.Globalization.CultureInfo.InvariantCulture, out var said) ? Math.Clamp(said, ServerSettings.ModelQuiet.Least, ServerSettings.ModelQuiet.Most) : null;

    /// <summary>What to say in the log when that isn't used as it's written.</summary>
    public static string? QuietInDoubt(IConfiguration configuration) =>
        configuration[QuietKey] is not { } said || Quiet(configuration) is { } used && used.ToString(System.Globalization.CultureInfo.InvariantCulture) == said.Trim() ? null
        : $"{QuietKey} has to be from {ServerSettings.ModelQuiet.Least} to {ServerSettings.ModelQuiet.Most} seconds, so it's taken as {Quiet(configuration) ?? ServerSettings.ModelQuiet.Of(ServerSettings.ModelQuiet.Usual).TotalSeconds}.";

    /// <summary>
    /// The switch for all of it is on where there's a gateway and off where there isn't. The front says so in <c>home.settings</c>, as for any setting, which is
    /// how a part's own container knows whether its pages link to Lumen.
    /// </summary>
    public static void SetUsual(ConfigurationManager configuration)
    {
        // How long it may say nothing was said with the gateway's address before it was a setting (ServerSettings.ModelQuiet), and still can be.
        if (Quiet(configuration) is { } quiet)
            ((IConfigurationBuilder)configuration).Sources.Insert(0, new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource { InitialData = [new(ServerSettings.ModelQuiet.Key!, quiet.ToString(System.Globalization.CultureInfo.InvariantCulture))] });
        if (!IsSet(configuration)) configuration.AddInMemoryCollection([new(LumenSettings.OnKey, "false")]);
        else ((IConfigurationBuilder)configuration).Sources.Insert(0, new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource { InitialData = [new(LumenSettings.OnKey, "true")] });
    }
}

/// <summary>What the household decides about it, on the settings page.</summary>
internal static class LumenSettings
{
    public const string OnKey = "Lumen:On";

    /// <summary>How long a change it suggests can still be pressed.</summary>
    public static Setting<TimeSpan> DraftLife { get; } =
        Setting.Duration("home.lumen_draft_life", "Lumen:DraftLife", "Lumen: how long a suggestion holds", "After that it can't be pressed, and Lumen is asked again.", TimeSpan.FromDays(1), TimeSpan.FromHours(1), TimeSpan.FromDays(7)) with { Group = "Lumen" };

    public const string Forever = "forever";

    /// <summary>
    /// Days since a conversation was last asked something. What it deletes can't be had back, so it's only ever by what an adult here chose, never shorter than that (<see cref="LumenKeeping"/>), and
    /// what's there already goes only once they've been told how many, and a week later. Whoever's they are is told under the bell.
    /// </summary>
    public static Setting<string> TalksKept { get; } =
        Setting.Choice("home.lumen_talks_kept", null, "Lumen: conversations kept", "How long after the last question. Then they're deleted, everyone's, but none until a week after this is changed. Each person can delete their own at any time.", Forever,
            [(Forever, "Until they're deleted"), ("730", "2 years"), ("365", "A year"), ("180", "6 months"), ("90", "3 months"), ("30", "30 days")]) with { Takes = Takes.NextRound, Group = "Lumen", AsksFirst = true };

    public static Setting<bool> On { get; } = Setting.Flag("home.lumen", OnKey, "AI, for every app", "Off, nothing is sent to any model, whatever is on in the apps, and Lumen answers nobody. Conversations are kept.", on: false) with { Group = "Lumen" };
    public static Setting<int> Rounds { get; } = Setting.Number("home.lumen_rounds", "Lumen:Rounds", "Lumen: looking things up", "How many times it may look things up for one answer.", 6, 1, 12) with { Measure = "times", Highest = SettingLevel.Platform, Group = "Lumen" };
    public static Setting<int> Length { get; } = Setting.Number("home.lumen_length", "Lumen:Length", "Lumen: longest answer", "In tokens, about four letters each. Models that think first use it for that too.", 8000, 500, 16000) with { Measure = "tokens", Highest = SettingLevel.Platform, Group = "Lumen" };
    public static Setting<int> Daily { get; } = Setting.Number("home.lumen_daily", "Lumen:AnswersADay", "Lumen: questions a day", "For each person. One that was sent and not answered counts too.", 30, 1, 500) with { Measure = "a day", Highest = SettingLevel.Platform, Group = "Lumen" };

    public static IReadOnlyList<Setting> Ours { get; } =
    [
        DraftLife,
        TalksKept,
        On,
        Rounds,
        Length,
        Daily,
    ];

    /// <summary>How often one of a part's other uses may be asked for, by everyone together.</summary>
    public static Setting<int> ADayOf(ModelUse use) => Setting.Number(use.Id + "_daily", "Lumen:UsesADay:" + use.Id, use.Title + ": times a day", "How often it may ask a model, answered or not. Then not until tomorrow.", use.ADay, 0, 500) with { Measure = "a day", Highest = SettingLevel.Platform, NoneIsOff = true };

    public static bool IsOne(Setting setting) => setting.Id == TalksKept.Id || setting.Key?.StartsWith("Lumen:", StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>Where Lumen may look for someone: the parts that may send to whoever would receive it, that they can open. Asked again before everything it does.</summary>
internal sealed class LumenParts(ModuleSet modules, PartsStore parts, ModelChoices choices, ISettings settings) : ILumenThere
{
    public bool On => settings.Get(LumenSettings.On);

    /// <summary>Them, with what they may do in every part. Foyer's gate only adds that to a request for a part's own address, which a question to Lumen isn't.</summary>
    public async Task<ClaimsPrincipal> WithRightsAsync(ClaimsPrincipal user, CancellationToken ct) => new([.. user.Identities, new Allowed(await parts.PermissionsAsync(user, ct))]);

    /// <param name="sentTo">Who receives this conversation. Null for the parts there are whoever that is.</param>
    public async Task<IReadOnlyList<ModuleInfo>> ForAsync(ClaimsPrincipal user, string? sentTo, CancellationToken ct) =>
        [.. (await TheirsAsync(user, ct)).Where(p => sentTo is null || choices.Agreed(modules.ChatOf(p.Id)!, sentTo))];

    public async Task<bool> ShowsAsync(string part, ClaimsPrincipal user, CancellationToken ct = default) =>
        On && user.IsMember() && !user.IsAssistant() && modules.ChatOf(part) is not null && (user.IsAdult() || choices.AgreedFor(part).Count > 0)
        && await parts.StateAsync(part, user, ct: ct) != PartState.Hidden && await MayAskAsync(modules.Known.First(m => m.Id == part), user, ct);

    /// <summary>How it is in the part a question is asked from, and who receives that. Null from Home, or from a part they can't open: that there's such a part isn't said.</summary>
    public async Task<(ModuleInfo Part, LumenHereState State, string SentTo)?> HereAsync(ClaimsPrincipal user, string part, CancellationToken ct)
    {
        if (!On || !user.IsMember() || user.IsAssistant() || modules.Known.FirstOrDefault(m => m.Id == part) is not { } here || await parts.StateAsync(part, user, ct: ct) == PartState.Hidden) return null;
        if (modules.ChatOf(part) is not { } chat) return (here, LumenHereState.Nothing, "");
        if (!await MayAskAsync(here, user, ct)) return (here, LumenHereState.NotAllowed, "");
        if (choices.For(chat).Model?.SentTo is not { } to) return (here, LumenHereState.NoModel, "");
        return (here, choices.Agreed(chat, to) ? LumenHereState.On : LumenHereState.Off, to);
    }

    /// <summary>A part may have a permission of its own for it.</summary>
    private async Task<bool> MayAskAsync(ModuleInfo part, ClaimsPrincipal user, CancellationToken ct) =>
        part.Id + ".lumen" is var asks && part.Permissions?.Any(p => p.Id == asks) != true || (await parts.PermissionsAsync(part.Id, user, ct)).Contains(asks);

    /// <summary>Those that are on for them, but only for others to receive.</summary>
    public async Task<IReadOnlyList<(ModuleInfo Part, IReadOnlyList<string> Only)>> LeftOutAsync(ClaimsPrincipal user, string sentTo, CancellationToken ct) =>
        [.. (await TheirsAsync(user, ct)).Select(p => (p, Only: choices.AgreedFor(p.Id))).Where(p => !p.Only.Contains(sentTo, StringComparer.Ordinal))];

    private async Task<IReadOnlyList<ModuleInfo>> TheirsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var theirs = new List<ModuleInfo>();
        // An assistant from outside isn't given another to ask.
        if (!On || !user.IsMember() || user.IsAssistant()) return theirs;
        foreach (var part in modules.Known.Where(m => modules.ChatOf(m.Id) is not null && choices.AgreedFor(m.Id).Count > 0))
        {
            if (await parts.StateAsync(part.Id, user, ct: ct) == PartState.Hidden) continue;
            if (await MayAskAsync(part, user, ct)) theirs.Add(part);
        }

        return theirs;
    }
}
