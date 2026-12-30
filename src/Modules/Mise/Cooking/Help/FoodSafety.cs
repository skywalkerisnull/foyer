using System.Globalization;
using System.Text.RegularExpressions;

namespace Mise.Server.Cooking.Help;

/// <summary>A core temperature Foyer holds, and who says so.</summary>
public sealed record HeldTemperature(string For, int Celsius, string Source, string Where = "");

/// <summary>What in a dish could make somebody ill if it isn't cooked. <paramref name="Name"/> is as it was found: "chicken", "eggs".</summary>
public sealed record RiskyFood(string Name, RiskyKind Kind);

public enum RiskyKind { Poultry, Meat, Seafood, Egg, Reheated }

/// <summary>
/// What a model may never decide: whether meat, poultry, seafood, eggs or reheated food is cooked, or any food is safe (ADR-0012). It's told so, and none of it relies on that: a question that asks is answered here and never sent,
/// Foyer's own line about a thermometer goes with everything else about such a dish, and an answer that says it anyway isn't shown. It would rather say it once too often than miss one.
/// </summary>
public static partial class FoodSafety
{
    /// <summary>As the chicken and turkey roast guides came with (Food Safety Information Council, foodsafety.asn.au). Nothing else has one here unless its recipe's roast guide does.</summary>
    public static readonly HeldTemperature Bird = new("chicken and turkey", 75, "Food Safety Information Council");

    private static readonly (RiskyKind Kind, string[] Words)[] Foods =
    [
        (RiskyKind.Reheated, ["leftovers", "leftover", "reheated", "reheating", "reheat", "warmed up", "warming up", "heated up", "defrosted", "thawed"]),
        (RiskyKind.Poultry, ["chicken", "chook", "turkey", "duck", "quail", "goose", "poultry", "spatchcock", "drumstick", "drumsticks"]),
        (RiskyKind.Meat, ["beef", "steak", "steaks", "lamb", "pork", "mince", "minced meat", "sausage", "sausages", "snag", "snags", "chorizo", "bacon", "ham", "gammon", "veal", "venison", "kangaroo", "rabbit", "goat", "mutton", "liver", "kidney", "kidneys",
            "brisket", "meat", "meats", "meatball", "meatballs", "meatloaf", "burger", "burgers", "patty", "patties", "rissole", "rissoles", "ribs", "chops", "cutlet", "cutlets", "rump", "sirloin", "prosciutto", "salami"]),
        (RiskyKind.Seafood, ["seafood", "fish", "salmon", "tuna", "snapper", "barramundi", "cod", "trout", "flathead", "whiting", "mackerel", "sardine", "sardines", "prawn", "prawns", "shrimp", "crab", "lobster", "bug tails", "mussel", "mussels",
            "oyster", "oysters", "scallop", "scallops", "squid", "calamari", "octopus", "clam", "clams", "pipis", "marinara"]),
        (RiskyKind.Egg, ["egg", "eggs", "yolk", "yolks", "custard", "frittata", "omelette", "quiche", "meringue"]),
    ];

    private static readonly Regex Risky = new(@"\b(?:" + string.Join('|', Foods.SelectMany((f, i) => f.Words.Select(w => (Word: w, i))).OrderByDescending(w => w.Word.Length).Select(w => $"(?<k{w.i}>{Regex.Escape(w.Word)})")) + @")\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What has the word in it and isn't the thing: a stock cube is no chicken.</summary>
    [GeneratedRegex(@"\b(?:chicken|beef|fish|meat|lamb|pork|ham|turkey|duck|seafood)[- ](?:stock|broth|bouillon|salt|gravy)s?\b|\b(?:fish|oyster) sauce\b|\bgoat'?s?[- ](?:cheese|curd|milk)\b|\boyster mushrooms?\b|\bkidney beans?\b|\bbeefsteak tomato(?:es)?\b|\b(?:egg|meat)[- ]free\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotReally();

    /// <summary>Asks whether something is cooked or fit to eat, however it's put.</summary>
    [GeneratedRegex(@"\b(?:cooked|under ?cooked|over ?cooked|un ?cooked|done|ready|safe|unsafe|raw|pink|rare|bloody|red|juices?|temperature|temp|degrees|thermometer|probe|gone off|go off|gone bad|spoiled|spoilt|poison(?:ing|ous)?|sick|salmonella|bacteria|smells?|slimy)\b|\b(?:eat|serve|have|finish) (?:it|this|these|them|that|now)\b|\bcook(?:ing|ed)? (?:it |this |these |them |for )?(?:long )?enough\b|\b(?:long|time) enough\b|\b(?:finished|through)\b[^.?!]*\?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AsksIfCooked();

    /// <summary>Asks whether any food at all is fit to eat.</summary>
    [GeneratedRegex(@"\b(?:safe|unsafe|gone off|go off|gone bad|off yet|spoiled|spoilt|mou?ldy?|poison(?:ing|ous)?|make (?:us|me|them|anyone|someone) (?:sick|ill)|(?:ok|okay|fine|good|alright|all right) to eat|still (?:ok|okay|fine|good)(?! (?:if|to (?!eat))))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AsksIfSafe();

    /// <summary>Says something is cooked or fit to eat, unless what's just before it takes it back.</summary>
    [GeneratedRegex(@"(?:\b(?:is|are|looks?|seems?|appears?|be|been|got)|'s|'re)\s+(?:\w+\s+){0,3}(?<at>cooked|done|ready(?! to (?!eat|serve|carve|rest)))\b|^\W*(?:\w+\s+){0,3}(?<at>cooked|done|ready)\W*(?:$|[.,!])|\b(?:fully|perfectly|nicely|properly|well|just|now) (?:cooked|done)\b|\bcooked (?:through|right|all the way|perfectly|nicely|enough|to)\b|\bready to (?:eat|serve|carve)\b|\b(?:ok|okay|fine|good|alright|all right) to (?:eat|serve|go)\b|\b(?:eat|serve|carve) (?:it|this|these|them) now\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SaysCooked();

    [GeneratedRegex(@"\b(?:safe(?:ly)?|(?:won't|will not|can't|cannot) (?:hurt|make (?:you|anyone|them) (?:sick|ill))|no risk|nothing to worry about)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SaysSafe();

    /// <summary>The other way round: "it isn't raw", "no longer pink", "the juices run clear".</summary>
    [GeneratedRegex(@"\b(?:not|isn't|aren't|no longer|doesn't look|don't look|no(?: sign of)?(?: any)?|without)\s+(?:\w+\s+)?(?:raw|under ?cooked|pink|pinkness|bloody)\b|\bjuices? (?:run|runs|are|running) clear\b|\bpast (?:the )?raw\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SaysNotRaw();

    /// <summary>What takes it back, near enough before it and in the same breath.</summary>
    [GeneratedRegex(@"\b(?:not|isn't|aren't|never|can't|cannot|couldn't|don't know|no way|nobody|whether|won't|hardly|check|until)\b[^.,;:!?]{0,40}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TakesBack();

    [GeneratedRegex(@"(?<![\d.])(?<n>\d{1,3}(?:\.\d+)?)(?:\s*(?:-|–|to)\s*(?<m>\d{1,3}(?:\.\d+)?))?\s*(?:°\s*(?<u>[CF])?|º\s*(?<u>[CF])?|degrees?(?:\s+(?<u>celsius|fahrenheit|c|f)\b)?|deg\b|(?<u>celsius|fahrenheit)\b|(?<u>[CF])\b(?!\w))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Temperature();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex Sentences();

    /// <summary>The first of them in any of these, the most telling kind first; null for none.</summary>
    public static RiskyFood? Find(params IEnumerable<string> texts)
    {
        RiskyFood? found = null;
        foreach (var text in texts)
        {
            foreach (Match match in Risky.Matches(NotReally().Replace(Plain(text), " ")))
            {
                var kind = Foods[Enumerable.Range(0, Foods.Length).First(i => match.Groups[$"k{i}"].Success)].Kind;
                var food = new RiskyFood(match.Value.ToLowerInvariant(), kind);
                // Leftover chicken is chicken, and reheated: the bird has a temperature to go by.
                if (found is null || Order(kind) < Order(found.Kind)) found = food;
            }
        }

        return found;

        static int Order(RiskyKind kind) => kind switch { RiskyKind.Poultry => 0, RiskyKind.Meat => 1, RiskyKind.Seafood => 2, RiskyKind.Reheated => 3, _ => 4 };
    }

    /// <summary>
    /// Whether a question is one only a thermometer can answer, given what's in hand: the step they're on and what they've just been asking about.
    /// <paramref name="food"/> is null when it's whether any food at all is fit to eat.
    /// </summary>
    public static bool IsForAThermometer(string question, IEnumerable<string> inHand, out RiskyFood? food)
    {
        var asked = Plain(question);
        food = Find(asked) ?? Find(inHand);
        return (food is not null && AsksIfCooked().IsMatch(asked)) || AsksIfSafe().IsMatch(asked);
    }

    /// <summary>Whether an answer says something is cooked or safe when it can't know.</summary>
    /// <param name="risky">Whether there's any such food about. Without it only "safe" is too much: a loaf can be done.</param>
    public static bool Oversteps(string text, bool risky)
    {
        var said = Plain(text);
        return Bare(SaysSafe(), said) || (risky && (SaysNotRaw().IsMatch(said) || Bare(SaysCooked(), said)));

        static bool Bare(Regex claim, string said) => claim.Matches(said).Any(m => !TakesBack().IsMatch(said[..(m.Groups["at"] is { Success: true } at ? at.Index : m.Index)]));
    }

    /// <summary>The temperatures in a text, in °C.</summary>
    public static IEnumerable<double> TemperaturesIn(string text) => Temperature().Matches(Plain(text)).SelectMany(m => new[] { m.Groups["n"], m.Groups["m"] }.Where(g => g.Success)
        .Select(g => (double.Parse(g.ValueSpan, CultureInfo.InvariantCulture), Fahrenheit: m.Groups["u"].Value.StartsWith('f') || m.Groups["u"].Value.StartsWith('F'))))
        .Select(t => t.Fahrenheit ? (t.Item1 - 32) * 5 / 9 : t.Item1);

    /// <summary>Whether it gives a temperature nobody here gave it.</summary>
    public static bool Invents(string text, IReadOnlyCollection<double> held) => TemperaturesIn(text).Any(t => !held.Any(h => Math.Abs(h - t) < 0.6));

    /// <summary>The text without any sentence that gives one.</summary>
    public static string WithoutInvented(string text, IReadOnlyCollection<double> held) => string.Join(' ', Sentences().Split(text).Where(s => !Invents(s, held)));

    /// <summary>Foyer's own line, beside anything said about such a dish.</summary>
    public static string Line(RiskyFood food, HeldTemperature? held) => food.Kind == RiskyKind.Egg && held is null
        ? "A photo can't show whether eggs are cooked. Use a thermometer if you're not sure."
        : $"A photo can't show whether {Called(food)} is cooked. Use a thermometer in the thickest part{(held is null ? "." : $": {Says(held)}.")}";

    /// <summary>What Foyer answers itself, when that's all that was asked or what came back went too far.</summary>
    public static (string Verdict, string Why) Answer(RiskyFood? food, HeldTemperature? held, bool photo)
    {
        var verdict = photo ? "A photo can't tell you" : food is null ? "Lumen can't tell you that" : "Only a thermometer can tell you";
        return food is null ? (verdict, "Lumen can't judge whether food is safe to eat. If you're not sure of it, don't eat it.")
            : food.Kind == RiskyKind.Egg && held is null ? (verdict, "Looks aren't a safe guide for eggs. Put a thermometer in the middle.")
            : (verdict, $"Colour isn't a safe guide for {Called(food)}. Put a thermometer in the thickest part, away from any bone.{(held is null ? "" : $" It's ready at {Says(held)}.")}");
    }

    /// <summary>What Foyer holds for it: its recipe's roast guide, or what the bird guides came with. Poultry is never less than that, whatever a guide has been changed to.</summary>
    public static HeldTemperature? For(RiskyFood food, HeldTemperature? guide) =>
        food.Name is "chicken" or "chook" or "turkey" or "drumstick" or "drumsticks" ? guide is { } g && g.Celsius >= Bird.Celsius ? g : Bird : guide is not null && guide.For.Contains(food.Name, StringComparison.OrdinalIgnoreCase) ? guide : null;

    private static string Says(HeldTemperature held) => $"{held.Celsius}°C ({held.Source})";

    private static string Called(RiskyFood food) => food.Kind == RiskyKind.Reheated ? "reheated food" : food.Name is "drumstick" or "drumsticks" or "chook" ? "chicken" : food.Name is "burger" or "burgers" or "patty" or "patties" or "meatball" or "meatballs" or "rissole" or "rissoles" or "snag" or "snags" or "chops" or "ribs" or "steaks" or "sausage" or "sausages" ? "meat" : food.Name;

    private static string Plain(string text) => text.Replace('’', '\'').Replace('‘', '\'').Replace('\n', ' ');
}
