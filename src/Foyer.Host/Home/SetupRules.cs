using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Step = Foyer.Contracts.Home.V1.SetupStep;

namespace Foyer.Host.Home;

/// <summary>What Foyer itself knows of a home, as far as setting it up goes.</summary>
/// <param name="Apps">In plain words, those that are on.</param>
/// <param name="People">Everyone's name.</param>
/// <param name="Town">Empty when nobody has said where home is.</param>
/// <param name="Zone">"Perth".</param>
internal sealed record SetupFacts(IReadOnlyList<string> Apps, IReadOnlyList<string> People, string Town, string Zone);

/// <summary>What an adult said of a step.</summary>
internal sealed record SetupSaid(SetupState State, string By, DateTimeOffset At);

/// <summary>What's done in setup and what's next, worked out from what's there (ADR-0026).</summary>
internal static class SetupRules
{
    public const string Apps = "home.apps", People = "home.people", Place = "home.place";
    public const string Page = "/setup";

    /// <summary>
    /// The zone that's chosen as the page opens: the home's. Only a home nobody has said anything of, neither its town nor its zone, starts from the phone's, as the phone may be anywhere.
    /// </summary>
    public static string ZoneToShow(string home, bool zoneSaid, bool townSaid, string device) => !zoneSaid && !townSaid && Foyer.Setting.TimeZones.Contains(device) ? device : home;

    /// <summary>Whether the phone is somewhere with a clock of its own, and not only another name for the same one.</summary>
    public static bool IsAnother(string device, string shown) =>
        Foyer.Setting.TimeZones.Contains(device) && Zones.Find(device) is { } there && !(Zones.Find(shown) is { } here && there.HasSameRules(here));

    /// <summary>Whether a part's step has an id and a page of its own.</summary>
    public static bool IsPartsOwn(Foyer.SetupStep step, string part) => step.Id.Length <= 80 && step.Id.StartsWith(part + ".", StringComparison.Ordinal) && step.Path.StartsWith($"/{part}/", StringComparison.Ordinal);

    /// <summary>The part in plain words.</summary>
    public static PlainWords Plain(ModuleInfo part) => part.Plain ?? new(part.Name, part.About);

    public static GetSetupResponse Of(SetupFacts home, IReadOnlyList<FromPart<List<Foyer.SetupStep>>> parts, IReadOnlyDictionary<string, SetupSaid> said)
    {
        var answer = new GetSetupResponse { IsNew = said.Count == 0, UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) } };
        answer.Areas.Add(Own(Apps, "What you’ll use", said.ContainsKey(Apps) ? home.Apps.Count == 0 ? "No apps are on" : Sentence(home.Apps) : "Choose what you’d like from Foyer", said));
        answer.Areas.Add(Own(People, "Who lives here", home.People.Count > 0 ? Named(home.People) : "Who uses it, and who it’s about", said));
        answer.Areas.Add(Own(Place, "Your home", said.ContainsKey(Place) ? $"{(home.Town.Length > 0 ? home.Town : "No town yet")}, {home.Zone} time"
            : home.Town.Length > 0 ? $"{home.Town}, {home.Zone} time. Is that right?" : "Your town, and what time it is there", said));
        foreach (var (part, steps) in parts)
        {
            if (steps is not { Count: > 0 }) continue;
            var (plain, all) = (Plain(part), steps.Select(s => ToContract(s, said.GetValueOrDefault(s.Id))).ToList());
            var left = all.Where(IsLeft).ToList();
            var first = left.FirstOrDefault(s => s.Must.Length > 0) ?? left.FirstOrDefault();
            answer.Areas.Add(new SetupArea
            {
                Id = part.Id, Group = SetupGroup.Parts, Title = plain.Name, Name = part.Name, Path = (first ?? all[0]).Path, Steps = { all }, ToGo = left.Count,
                About = first is null ? plain.What : first.Must.Length > 0 ? first.Must : first.Title,
            });
        }

        var counted = answer.Areas.Where(a => a.Steps.Any(s => !s.IfYouLike)).ToList();
        answer.Total = counted.Count;
        answer.Done = counted.Count(a => a.ToGo == 0);
        answer.Next = counted.FirstOrDefault(a => a.ToGo > 0)?.Id ?? "";
        return answer;
    }

    /// <summary>Why this can't be said of it, or null when it can.</summary>
    public static string? Refuses(Step step, SetupState state) => state switch
    {
        SetupState.Done when !step.BySaying => "That's done once it's filled in.",
        SetupState.NotForUs when step.Must.Length > 0 || step.Id.StartsWith(ModuleSet.Home + ".", StringComparison.Ordinal) => "That one has to be answered.",
        SetupState.Unspecified or SetupState.Done or SetupState.NotForUs => null,
        _ => "Say that it's right, or that it isn't for you.",
    };

    public static Step ToContract(Foyer.SetupStep step, SetupSaid? said)
    {
        var skipped = said?.State == SetupState.NotForUs && step.Must is null;
        var state = step.Done || (step.BySaying && said?.State == SetupState.Done) ? SetupState.Done : skipped ? SetupState.NotForUs : SetupState.Unspecified;
        var answer = new Step { Id = step.Id, Title = step.Title, Detail = step.Detail, Path = step.Path, State = state, Must = state == SetupState.Done ? "" : step.Must ?? "", IfYouLike = step.IfYouLike, BySaying = step.BySaying };
        if (said is not null && state == said.State) (answer.SaidBy, answer.SaidAt) = (said.By, Timestamp.FromDateTimeOffset(said.At));
        return answer;
    }

    private static bool IsLeft(Step step) => step is { State: SetupState.Unspecified, IfYouLike: false };

    /// <summary>One of Foyer's own: one question, on one page, that's done once an adult has said so.</summary>
    private static SetupArea Own(string id, string title, string about, IReadOnlyDictionary<string, SetupSaid> said)
    {
        var step = ToContract(new(id, title, about, $"{Page}/{id[(ModuleSet.Home.Length + 1)..]}", BySaying: true), said.GetValueOrDefault(id));
        return new() { Id = id, Group = SetupGroup.Basics, Title = title, About = about, Path = step.Path, Steps = { step }, ToGo = IsLeft(step) ? 1 : 0 };
    }

    /// <summary>"Meals, money and garden".</summary>
    private static string Sentence(IReadOnlyList<string> words)
    {
        var all = Listed(words);
        return all[..1].ToUpperInvariant() + all[1..].ToLowerInvariant();
    }

    /// <summary>The first few, and how many more.</summary>
    private static string Named(IReadOnlyList<string> people) => people.Count <= 5 ? Listed(people) : $"{string.Join(", ", people.Take(4))} and {people.Count - 4} more";

    internal static string Listed(IReadOnlyList<string> words) => words.Count <= 1 ? string.Concat(words) : $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}";
}
