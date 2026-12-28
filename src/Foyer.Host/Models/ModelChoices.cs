using System.Security.Cryptography;
using System.Text;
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
    private const int Most = 200;

    /// <summary>One that doesn't say who receives it isn't offered. Nor is one said to be two companies': nobody could tell which is so.</summary>
    public static IReadOnlyList<Model> Offered(IConfiguration configuration) =>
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
/// What adults have chosen and agreed to, as rows of <c>home.settings</c>: which model each use, part and the home goes by, and for each use who may receive what it sends.
/// Every container has them, a few seconds old at most (<see cref="Home.HouseholdSettings"/>); only the front knows the models.
/// </summary>
internal sealed class ModelChoices(ModuleSet modules, IConfiguration configuration)
{
    public const string Home = ModuleSet.Home;
    private const string Choice = "home.model:", Agreement = "home.agreed:";
    private volatile IReadOnlyDictionary<string, string> kept = new Dictionary<string, string>();

    public static bool IsOne(string row) => row.StartsWith(Choice, StringComparison.Ordinal) || row.StartsWith(Agreement, StringComparison.Ordinal);

    public void TakeUp(IReadOnlyDictionary<string, string> rows) => kept = rows;

    /// <summary>The row of a choice: of a use, a part or the home.</summary>
    public static string RowOf(string of) => Choice + of;
    public static string RowOf(string use, string sentTo) => $"{Agreement}{use}:{KeyOf(sentTo)}";

    /// <summary>Who receives it, for where the words themselves are too long or nobody's business.</summary>
    public static string KeyOf(string sentTo) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sentTo)))[..12];

    public IReadOnlyList<Model> Offered => ModelList.Offered(configuration);

    /// <summary>What was chosen for just this, if anything was.</summary>
    public string? ChosenFor(string of) => kept.GetValueOrDefault(RowOf(of)) is { Length: > 0 } alias ? alias : null;

    /// <summary>The use's own, else its part's, else the home's. The first there is, whether or not it can answer.</summary>
    public Answerer For(ModelUse use) => Of(ChosenFor(use.Id) ?? ChosenFor(ModuleSet.PartOf(use)) ?? HomeAlias);

    /// <summary>For a conversation, by the part it was begun in; null for Home.</summary>
    public Answerer ForTalk(string? part) => part is not null && modules.ChatOf(part) is { } chat ? For(chat) : Of(HomeAlias);

    private string? HomeAlias => ChosenFor(Home) ?? (LumenOptions.Of(configuration).DefaultModel.Trim() is { Length: > 0 } usual ? usual : null);

    private Answerer Of(string? alias) => new(alias, alias is null ? null : Offered.FirstOrDefault(m => m.Alias == alias));

    /// <summary>Whether an adult agreed to this use sending things to just this recipient, by the same words.</summary>
    public bool Agreed(string use, string sentTo) => kept.TryGetValue(RowOf(use, sentTo), out var to) && to == sentTo;

    /// <summary>Everyone they've agreed to for it.</summary>
    public IReadOnlyList<string> AgreedFor(string use) => [.. kept.Where(k => k.Key.StartsWith($"{Agreement}{use}:", StringComparison.Ordinal)).Select(k => k.Value).Order(StringComparer.Ordinal)];
}
