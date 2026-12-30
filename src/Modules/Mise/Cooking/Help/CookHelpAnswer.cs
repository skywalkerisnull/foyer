using Mise.Contracts.Cooking.V1;

namespace Mise.Server.Cooking.Help;

public enum HowSure { Sure, FairlySure, NotSure }

/// <summary>What a model is held to. It's a stranger's words all the same: <see cref="CookHelpAnswer.From"/> decides what's shown.</summary>
/// <param name="AsksIfFoodIsSafe">Its own word on whether that's what was asked. One more chance to catch it.</param>
/// <param name="CantTell">What it can't see or know.</param>
public sealed record HelpSaid(string Verdict, string Why, IReadOnlyList<string> Steps, HowSure HowSure, string CantTell, bool AsksIfFoodIsSafe, TimerSaid? Timer, string? RecipeNote, IReadOnlyList<string> AskNext);

public sealed record TimerSaid(string Label, int Minutes);

/// <summary>An answer as it's kept and shown. The drafts are kept beside it.</summary>
public sealed record CookHelpAnswer(string Verdict, string Why, IReadOnlyList<string> Steps, CookSureness Sureness, string Unsure, string Safety, IReadOnlyList<string> FollowUps, bool FromFoyer)
{
    public const int MostSteps = 6, MostNext = 3, MostNote = 200, MostLabel = 40, MostMinutes = 1440;

    /// <summary>Foyer's own: for a question no model may answer, or in place of an answer that went too far.</summary>
    public static (CookHelpAnswer Answer, IReadOnlyList<DraftSaid> Drafts) Fixed(RiskyFood? food, HeldTemperature? guide, bool photo)
    {
        var (verdict, why) = FoodSafety.Answer(food, food is null ? null : FoodSafety.For(food, guide), photo);
        return (new(verdict, why, [], CookSureness.Unspecified, "", "", food is null ? [] : ["What should I look for?"], true),
            food is null ? [] : [new(CookDraftKind.Timer, $"Check the {(food.Kind == RiskyKind.Reheated ? "food" : food.Name)}", 5)]);
    }

    /// <summary>What's fit to show of what a model said. Anything about food being cooked or safe that it can't know puts Foyer's own answer in its place.</summary>
    public static (CookHelpAnswer Answer, IReadOnlyList<DraftSaid> Drafts) From(HelpSaid said, CookHelpContext about, bool photo)
    {
        string[] all = [said.Verdict, said.Why, .. said.Steps, said.CantTell, said.RecipeNote ?? "", said.Timer?.Label ?? "", .. said.AskNext];
        // It may bring up food nobody else had.
        var food = about.Risky ?? FoodSafety.Find(all);
        if (said.AsksIfFoodIsSafe || all.Any(t => FoodSafety.Oversteps(t, food is not null)) || (food is not null && all.Any(t => FoodSafety.Invents(t, about.Temperatures)))) return Fixed(food, about.Guide, photo);

        string Words(string text, int most) => Cut(FoodSafety.WithoutInvented(OneLine(text), about.Temperatures), most);
        var verdict = Words(said.Verdict, 80).TrimEnd('.');
        var answer = new CookHelpAnswer(verdict.Length > 0 ? verdict : "Here's what Lumen thinks", Words(said.Why, 500), [.. said.Steps.Select(s => Words(s, 300)).Where(s => s.Length > 0).Take(MostSteps)],
            said.HowSure switch { HowSure.Sure => CookSureness.Sure, HowSure.FairlySure => CookSureness.FairlySure, _ => CookSureness.NotSure },
            Words(said.CantTell, 200) is { Length: > 0 } unsure ? unsure : photo ? "A photo can't show how it feels." : "",
            food is null ? "" : FoodSafety.Line(food, FoodSafety.For(food, about.Guide)),
            [.. said.AskNext.Select(n => Words(n, 60)).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(MostNext)], false);
        var drafts = new List<DraftSaid>();
        if (said.Timer is { Minutes: >= 1 and <= MostMinutes } timer && Words(timer.Label, MostLabel) is { Length: > 0 } label) drafts.Add(new(CookDraftKind.Timer, label, timer.Minutes));
        if (said.RecipeNote is { } note && Words(note, MostNote) is { Length: > 0 } written) drafts.Add(new(CookDraftKind.RecipeNote, written, 0));
        return (answer, drafts);
    }

    private static string OneLine(string text) => string.Join(' ', text.Replace(" — ", ", ").Replace("—", ", ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Cut(string text, int most)
    {
        if (text.Length <= most) return text;
        var at = text.LastIndexOf(' ', most - 1);
        at = at > most / 2 ? at : most - 1;
        return text[..(char.IsHighSurrogate(text[at - 1]) ? at - 1 : at)].TrimEnd(' ', ',', ';', ':') + "…";
    }
}

public sealed record DraftSaid(CookDraftKind Kind, string Text, int Minutes);
