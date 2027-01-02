using System.Security.Cryptography;
using System.Text;
using Foyer.Host.Home;
using Foyer.Host.Lumen;
using Foyer.Host.Parts;

namespace Foyer.Host.Models;

/// <summary>One an adult may choose.</summary>
/// <param name="Alias">Its name at LiteLLM.</param>
/// <param name="SentTo">Who receives what's sent: "Anthropic, in the United States".</param>
internal sealed record Model(string Alias, string Title, string SentTo);

/// <summary>The models whoever runs the container lists (<c>Lumen:Models:0:Alias</c>, <c>Title</c> and <c>SentTo</c>), with the one <see cref="LumenOptions"/> has always named.</summary>
internal static class ModelList
{
    public const string Section = "Lumen:Models";
    internal const int Most = 200;

    /// <summary>One that doesn't say who receives it isn't offered. Nor is one said to be two companies': nobody could tell which is so.</summary>
    public static IReadOnlyList<Model> Offered(IConfiguration configuration)
    {
        // One without a title goes by the company: "DeepSeek" of "DeepSeek, in China". Not where another would be called the same.
        var all = Sure(configuration);
        string Called(Model m) => m.Title == m.Alias && m.SentTo.Split(',')[0].Trim() is { Length: > 0 } company ? company : m.Title;
        return [.. all.Select(m => all.Count(o => string.Equals(Called(o), Called(m), StringComparison.OrdinalIgnoreCase)) == 1 ? m with { Title = Called(m) } : m)];
    }

    private static List<Model> Sure(IConfiguration configuration) =>
        [.. Listed(configuration).GroupBy(m => m.Alias, StringComparer.Ordinal).Where(g => !IsTwo(g)).Select(g => g.First()).Where(m => m.SentTo.Length > 0 && !m.SentTo.Any(char.IsControl) && m.SentTo.Length <= Most)];

    /// <summary>The aliases said to be two companies', for the log: they're missing from Settings, and nothing else says why.</summary>
    public static IReadOnlyList<(string Alias, string Where)> InDoubt(IConfiguration configuration) => [.. Listed(configuration).GroupBy(m => m.Alias, StringComparer.Ordinal).Where(IsTwo)
        .Select(g => (g.Key, IsTwo(Lines(configuration).Where(m => m.Alias == g.Key)) ? Section : $"{Section} and {LumenOptions.SentToKey}"))];

    private static bool IsTwo(IEnumerable<Model> same) => same.Select(m => m.SentTo).Distinct(StringComparer.Ordinal).Count() > 1;

    /// <summary>The home's usual one is always among them when <c>Lumen:SentTo</c> says who receives it, whatever the list says of it: a line left behind there would pass the new company off as the old.</summary>
    private static List<Model> Listed(IConfiguration configuration)
    {
        var listed = Lines(configuration);
        var usual = Of(LumenOptions.Of(configuration).DefaultModel, null, configuration[LumenOptions.SentToKey]);
        if (usual.SentTo.Length > 0)
        {
            // After its own entry, which has its title.
            if (listed.Any(m => m.Alias == usual.Alias)) listed.Add(usual);
            else listed.Insert(0, usual);
        }

        return [.. listed.Where(m => m.Alias.Length > 0)];
    }

    private static List<Model> Lines(IConfiguration configuration) => [.. configuration.GetSection(Section).GetChildren().Select(m => Of(m["Alias"], m["Title"], m["SentTo"])).Where(m => m.SentTo.Length > 0)];

    private static Model Of(string? alias, string? title, string? sentTo)
    {
        return new(Said(alias), Said(title) is { Length: > 0 } t ? t : Said(alias), sentTo?.Trim() ?? "");
        static string Said(string? text) => text?.Trim() is { Length: <= Most } said && !said.Any(char.IsControl) ? said : "";
    }
}

/// <summary>Which model answers, by its alias, and the model when it's one that's offered. Without it nothing is asked, and nothing else is tried.</summary>
internal sealed record Answerer(string? Alias, Model? Model);

/// <summary>
/// What adults have chosen and agreed to, as rows of <c>home.settings</c>: which model each use, part and the home goes by, and who each part may send things to.
/// Each home's are with what it has chosen of its settings. Every container has them, a few seconds old at most (<see cref="Home.HouseholdSettings"/>); only the front knows the models.
/// </summary>
internal sealed class ModelChoices(ModuleSet modules, IConfiguration configuration, SettingsReader settings)
{
    public const string Home = ModuleSet.Home;
    internal const string Choice = "home.model:", Agreement = "home.agreed:";
    private IReadOnlyDictionary<string, string> Kept => settings.Known.Models;

    public static bool IsOne(string row) => row.StartsWith(Choice, StringComparison.Ordinal) || IsAgreement(row);

    public void TakeUp(IReadOnlyDictionary<string, string> rows) => TakeUp(settings.Mine, rows);
    public static void TakeUp(HomesSettings mine, IReadOnlyDictionary<string, string> rows) => mine.Models = rows;

    /// <summary>Lets go of whatever <paramref name="rows"/> doesn't say the same, and takes up nothing new.</summary>
    public static void Narrow(HomesSettings mine, IReadOnlyDictionary<string, string> rows) => mine.Models = mine.Models.Where(k => rows.TryGetValue(k.Key, out var now) && now == k.Value).ToDictionary(k => k.Key, k => k.Value, StringComparer.Ordinal);

    /// <summary>The row of a choice: of a use, a part or the home.</summary>
    public static string RowOf(string of) => Choice + of;
    public static string RowOf(string part, string sentTo) => AgreementsOf(part) + KeyOf(sentTo);

    /// <summary>What the rows of a part's agreements begin with.</summary>
    public static string AgreementsOf(string part) => $"{Agreement}{part}:";
    public static bool IsAgreement(string row) => row.StartsWith(Agreement, StringComparison.Ordinal);

    /// <summary>Who receives it, for where the words themselves are too long or nobody's business.</summary>
    public static string KeyOf(string sentTo) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sentTo)))[..12];

    public IReadOnlyList<Model> Offered => ModelList.Offered(configuration);

    /// <summary>What was chosen for just this, if anything was.</summary>
    public string? ChosenFor(string of) => Kept.GetValueOrDefault(RowOf(of)) is { Length: > 0 } alias ? alias : null;

    /// <summary>The use's own, else its part's, else the home's. The first there is, whether or not it can answer.</summary>
    public Answerer For(ModelUse use) => Of(ChosenFor(use.Id) ?? ChosenFor(ModuleSet.PartOf(use)) ?? HomeAlias);

    /// <summary>For a conversation, by the part it was begun in; null for Home.</summary>
    public Answerer ForTalk(string? part) => part is not null && modules.ChatOf(part) is { } chat ? For(chat) : Of(HomeAlias);

    private string? HomeAlias => ChosenFor(Home) ?? (LumenOptions.Of(configuration).DefaultModel.Trim() is { Length: > 0 } usual ? usual : null);

    private Answerer Of(string? alias) => new(alias, alias is null ? null : Offered.FirstOrDefault(m => m.Alias == alias));

    /// <summary>What's kept of a yes: who it's to, by the same words, and on the next line what the part used models for then, with a star after what runs by itself.</summary>
    public static string Yes(string sentTo, IEnumerable<ModelUse> named) => $"{sentTo}\n{string.Join(' ', named.Select(Named))}";
    private static string Named(ModelUse use) => use.Background ? use.Id + "*" : use.Id;

    private string[]? YesTo(string part, string sentTo) => Kept.GetValueOrDefault(RowOf(part, sentTo))?.Split('\n') is [var to, var named] && to == sentTo ? named.Split(' ') : null;

    /// <summary>Whether an adult agreed to its part sending things to just this recipient. That covers all of the part, but for what runs by itself and wasn't named then: nobody would be there to see it start.</summary>
    public bool Agreed(ModelUse use, string sentTo) => YesTo(ModuleSet.PartOf(use), sentTo) is { } named && (!use.Background || named.Contains(Named(use)));

    /// <summary>What the part uses models for that wasn't named when it was agreed to.</summary>
    public IReadOnlyList<ModelUse> AddedSince(string part, string sentTo) =>
        YesTo(part, sentTo) is { } named ? [.. modules.ModelUses.Where(u => ModuleSet.PartOf(u) == part && !named.Contains(Named(u)) && (u.Background || !named.Contains(u.Id + "*")))] : [];

    /// <summary>Everyone the part may send to.</summary>
    public IReadOnlyList<string> AgreedFor(string part) => [.. Kept.Where(k => k.Key.StartsWith($"{Agreement}{part}:", StringComparison.Ordinal)).Select(k => k.Value.Split('\n')[0]).Order(StringComparer.Ordinal)];
}
