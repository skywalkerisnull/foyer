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

/// <summary>What's so for the one who's asking.</summary>
/// <param name="HasPhone">Something of theirs is told things.</param>
/// <param name="Without">The other adults who sign in and have nothing that is.</param>
/// <param name="Look">"12 hour clock, light or dark as the phone is".</param>
/// <param name="Runs">They run Foyer.</param>
/// <param name="AskAgain">How long a word about backups holds.</param>
internal sealed record SetupMine(bool HasPhone, IReadOnlyList<string> Without, string Look, bool Runs, DateTimeOffset Now, TimeSpan AskAgain);

/// <summary>What an adult said of a step.</summary>
internal sealed record SetupSaid(SetupState State, string By, DateTimeOffset At);

/// <summary>A part that's on and isn't open to the one asking, as it opens only to those let in.</summary>
/// <param name="MayEnter">They may let themselves in.</param>
/// <param name="Path">Where that's done, or is said.</param>
internal sealed record SetupClosed(ModuleInfo Part, bool NobodyIn, bool MayEnter, string Path);

/// <summary>What's done in setup and what's next, worked out from what's there (ADR-0026).</summary>
internal static class SetupRules
{
    /// <summary>Kept by the migration alone, of a home that was in use before there was setup. Nobody is asked it.</summary>
    public const string Before = "home.before";
    public const string Apps = "home.apps", People = "home.people", Place = "home.place", Phone = "home.phone", Look = "home.look", Backups = "home.backups", Services = "home.services";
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

    public static GetSetupResponse Of(SetupFacts home, IReadOnlyList<FromPart<List<Foyer.SetupStep>>> parts, IReadOnlyDictionary<string, SetupSaid> said, SetupMine? mine = null, IReadOnlyList<SetupClosed>? closed = null)
    {
        var answer = new GetSetupResponse { IsNew = said.Count == 0, WasInUse = said.ContainsKey(Before), UnavailableParts = { parts.Where(p => p.Answer is null).Select(p => p.Part.Id) } };
        answer.Areas.Add(Own(Apps, "What you’ll use", said.ContainsKey(Apps) ? home.Apps.Count == 0 ? "No apps are on" : Sentence(home.Apps) : "Choose what you’d like from Foyer", said));
        answer.Areas.Add(Own(People, "Who lives here", home.People.Count > 0 ? Named(home.People) : "Who uses it, and who it’s about", said));
        answer.Areas.Add(Own(Place, "Your home", said.ContainsKey(Place) ? $"{(home.Town.Length > 0 ? home.Town : "No town yet")}, {home.Zone} time"
            : home.Town.Length > 0 ? $"{home.Town}, {home.Zone} time. Is that right?" : "Your town, and what time it is there", said));
        foreach (var (part, steps) in parts)
        {
            if (steps is not { Count: > 0 }) continue;
            // An app with something in it from before setup came has been used as it is: that's the word that would be asked for.
            var used = answer.WasInUse && steps.Any(s => s.Done);
            var (plain, all) = (Plain(part), steps.Select(s => ToContract(used && s.BySaying && s.Must is null ? s with { Done = true } : s, said.GetValueOrDefault(s.Id))).ToList());
            var left = all.Where(IsLeft).ToList();
            var first = left.FirstOrDefault(s => s.Must.Length > 0) ?? left.FirstOrDefault();
            answer.Areas.Add(new SetupArea
            {
                Id = part.Id, Group = SetupGroup.Parts, Title = plain.Name, Name = part.Name, Path = steps.DistinctBy(s => s.Path).Count() == 1 ? all[0].Path : PartPage(part.Id), Steps = { all }, ToGo = left.Count,
                About = first is null ? plain.What : first.Must.Length > 0 ? first.Must : first.Title,
            });
        }

        foreach (var (part, nobody, may, path) in closed ?? [])
        {
            var area = Area(SetupGroup.Parts, new(part.Id + ".closed", Plain(part).Name, nobody ? may ? "Nobody can open it yet. You can let yourself in" : "Nobody can open it yet. Whoever runs Foyer chooses who’s let in first" : "Ask someone who’s in to let you in", path, IfYouLike: !(nobody && may)), said);
            (area.Id, area.Name) = (part.Id, part.Name);
            answer.Areas.Add(area);
        }

        if (mine is not null)
        {
            var phone = mine.HasPhone ? mine.Without.Count == 0 ? "You’ll be told what you’ve chosen" : $"You’ll be told. {Listed(mine.Without)} {(mine.Without.Count == 1 ? "has" : "have")} no phone here yet" : "Until it’s set up, nothing can reach your phone";
            answer.Areas.Add(Area(SetupGroup.You, new(Phone, "This phone", phone, "/setup/phone", Done: mine.HasPhone), said));
            answer.Areas.Add(Area(SetupGroup.You, new(Look, "How it looks", mine.Look, "/setup/look", IfYouLike: true), said));
            if (mine.Runs)
            {
                // A word that has worn out is none.
                var kept = said.GetValueOrDefault(Backups) is { } word && word.At > mine.Now - mine.AskAgain ? word : null;
                answer.Areas.Add(Area(SetupGroup.Running, new(Backups, "Backups", kept is null ? "Nobody has said there are any" : $"{(kept.By.Length > 0 ? kept.By : "Somebody")} says there are some", "/setup/backups", Must: said.ContainsKey(Backups) ? "It’s a while since anyone said there are any" : "Without one, a lost disk loses everything", BySaying: true),
                    kept is null ? new Dictionary<string, SetupSaid>() : said));
                answer.Areas.Add(Area(SetupGroup.Running, new(Services, "Extras", "Google Calendar, Lumen’s models, the nursery camera, the weather station and Coles", RunningLook.ServicesAt, IfYouLike: true), said));
            }
        }

        var counted = answer.Areas.Where(a => a.Steps.Any(s => !s.IfYouLike)).ToList();
        answer.Total = counted.Count;
        answer.Done = counted.Count(a => a.ToGo == 0);
        answer.Next = counted.FirstOrDefault(a => a.ToGo > 0)?.Id ?? "";
        return answer;
    }

    /// <summary>Foyer's own list of what a part asks, for one that asks on several of its pages.</summary>
    public static string PartPage(string part) => $"{Page}/part/{part}";

    /// <summary>Where an answer goes back to: setup, or the setup page of the part whose step it is (its own, "/mise/setup", or Foyer's list of its steps), and nowhere else.</summary>
    public static string BackTo(string? back, string step) => step.IndexOf('.') is var dot and > 0 && step[..dot] is var part && (back == $"/{part}{Page}" || back == PartPage(part)) ? back : Page;

    /// <summary>Who people sign in with, as it's known: by name where Foyer knows the address, or the address.</summary>
    public static string ProviderName(string? authority) => !Uri.TryCreate(authority, UriKind.Absolute, out var at) ? "your sign-in provider"
        : Is(at, "microsoftonline.com") || Is(at, "microsoftonline.us") || Is(at, "ciamlogin.com") ? "Microsoft Entra"
        : Is(at, "accounts.google.com") ? "Google" : Is(at, "okta.com") ? "Okta" : Is(at, "auth0.com") ? "Auth0" : at.Host;

    private static bool Is(Uri at, string host) => at.Host == host || at.Host.EndsWith("." + host, StringComparison.Ordinal);

    /// <summary>Why this can't be said of it, or null when it can.</summary>
    public static string? Refuses(Step step, SetupState state) => state switch
    {
        SetupState.Done when !step.BySaying => "That's done once it's filled in.",
        SetupState.NotForUs when step.Must.Length > 0 || (step.Id != Phone && step.Id.StartsWith(ModuleSet.Home + ".", StringComparison.Ordinal)) => "That one has to be answered.",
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

    /// <summary>One of Foyer's basics: one question, on one page, that's done once an adult has said so.</summary>
    private static SetupArea Own(string id, string title, string about, IReadOnlyDictionary<string, SetupSaid> said) =>
        Area(SetupGroup.Basics, new(id, title, about, $"{Page}/{id[(ModuleSet.Home.Length + 1)..]}", BySaying: true), said);

    /// <summary>An area of one step.</summary>
    private static SetupArea Area(SetupGroup group, Foyer.SetupStep only, IReadOnlyDictionary<string, SetupSaid> said)
    {
        var step = ToContract(only, said.GetValueOrDefault(only.Id));
        return new() { Id = only.Id, Group = group, Title = only.Title, About = step.Must.Length > 0 ? step.Must : only.Detail, Path = only.Path, Steps = { step }, ToGo = IsLeft(step) ? 1 : 0 };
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
