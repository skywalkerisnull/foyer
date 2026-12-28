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

    /// <summary>One that doesn't say who receives it isn't offered. Nor is one listed twice for two of them: nobody could tell which is so.</summary>
    public static IReadOnlyList<Model> Offered(IConfiguration configuration)
    {
        var listed = configuration.GetSection(Section).GetChildren().Select(m => Of(m["Alias"], m["Title"], m["SentTo"])).ToList();
        if (LumenOptions.Of(configuration).DefaultModel.Trim() is { Length: > 0 } usual && listed.All(m => m.Alias != usual)) listed.Insert(0, Of(usual, null, configuration[LumenOptions.SentToKey]));
        return [.. listed.Where(m => m.Alias.Length > 0 && m.SentTo.Length > 0).GroupBy(m => m.Alias, StringComparer.Ordinal).Where(g => g.Select(m => m.SentTo).Distinct(StringComparer.Ordinal).Count() == 1).Select(g => g.First())];

        static Model Of(string? alias, string? title, string? sentTo) => new(Said(alias), Said(title) is { Length: > 0 } t ? t : Said(alias), Said(sentTo));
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
