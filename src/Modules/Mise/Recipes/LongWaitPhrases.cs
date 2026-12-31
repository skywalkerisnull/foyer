using System.Globalization;
using System.Text.RegularExpressions;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;

namespace Mise.Server.Recipes;

/// <summary>
/// Finds a long wait said in a step's own words ("refrigerate for 48 hours", "prove in the fridge for 3 to 5 days", "marinate overnight"). A step can mean
/// something else by it (what's left keeps for 3 days, a slow cooker's 8 hours), so it's only ever offered in the editor: a person takes it up. Pure.
/// </summary>
public static partial class LongWaitPhrases
{
    /// <summary>Shorter than this and a timer does.</summary>
    private const int Least = 8 * 60;

    /// <summary>The long wait the step seems to describe; null when it says none.</summary>
    public static StepTiming? In(string text)
    {
        // "Freeze for 24 hours" is a wait; "freeze what's left" and "freezes well for 3 days" are keeping.
        var freezing = Freezing().IsMatch(text);
        if (!freezing && !Waiting().IsMatch(text) || Cooking().IsMatch(text) || (!freezing && Keeping().IsMatch(text))) return null;
        int shortest, longest;
        if (Length().Match(text) is { Success: true } m)
        {
            var unit = m.Groups["unit"].Value.StartsWith("d", StringComparison.OrdinalIgnoreCase) ? 1440 : 60;
            var from = Number(m.Groups["from"].Value);
            var fromUnit = m.Groups["first"] is { Success: true } first ? first.Value.StartsWith("d", StringComparison.OrdinalIgnoreCase) ? 1440 : 60 : unit;
            shortest = (int)Math.Round(from * (m.Groups["to"].Success ? fromUnit : unit));
            longest = m.Groups["to"].Success ? (int)Math.Round(Number(m.Groups["to"].Value) * unit) : shortest;
            // "At least 4 hours, or overnight."
            if (Overnight().IsMatch(text)) longest = Math.Max(longest, 12 * 60);
            if (longest < shortest) (shortest, longest) = (longest, shortest);
        }
        else if (Overnight().IsMatch(text)) (shortest, longest) = (Least, 12 * 60);
        else return null;

        if (longest < Least || shortest < LongWait.Least || longest > LongWait.Most) return null;
        var step = shortest % 1440 == 0 && longest % 1440 == 0 ? 1440 : 60;
        return new StepTiming
        {
            Kind = StepTimingKind.LongWait, ShortestMinutes = shortest, LongestMinutes = longest,
            WaitMinutes = Math.Min(longest, (int)Math.Ceiling((shortest + longest) / 2.0 / step) * step),
            WaitPlace = freezing ? WaitPlace.Freezer : Fridge().IsMatch(text) ? WaitPlace.Fridge : Bench().IsMatch(text) ? WaitPlace.Bench : WaitPlace.Unspecified,
        };
    }

    private static readonly string[] Words = ["", "one", "two", "three", "four", "five", "six", "seven"];

    private static double Number(string said) =>
        Array.FindIndex(Words, w => w.Length > 0 && w.Equals(said, StringComparison.OrdinalIgnoreCase)) is > 0 and var n ? n
        : double.Parse(said, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    private const string Count = @"\d{1,3}(?:\.\d)?|one|two|three|four|five|six|seven";

    [GeneratedRegex($@"\b(?<from>{Count})\s*(?:(?<first>hours?|hrs?|days?)?\s*(?:to|or|-|–)\s*(?<to>{Count})\s*)?(?<unit>hours?|hrs?|days?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Length();

    [GeneratedRegex(@"\bover\s?night\b", RegexOptions.IgnoreCase)]
    private static partial Regex Overnight();

    [GeneratedRegex(@"\b(?:refrigerat\w*|fridge|chill\w*|marinat\w*|marinade|brin(?:e|es|ing)|prov(?:e|es|ing)|proof\w*|rest(?:s|ing)?|ris(?:e|es|ing)|ferment\w*|cur(?:e|es|ing)|soak\w*|leave|stand|pickl\w*|infus\w*|steep\w*|dry|set aside|bench|room temperature)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Waiting();

    [GeneratedRegex(@"\b(?:slow[- ]cook\w*|bak(?:e|ing)|roast(?:ing)?\s+(?:for|at)|simmer\w*|braise\w*|oven|boil\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Cooking();

    [GeneratedRegex(@"\b(?:keeps?|stor(?:e|es|ed|ing)|left\s?overs?|will last|lasts|within|freez\w*|up to \w+ (?:days?|hours?|weeks?) (?:ahead|in advance|before))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Keeping();

    [GeneratedRegex(@"\bfreeze (?:it |them |the \w+ )?(?:for (?:at least )?\d|over\s?night)", RegexOptions.IgnoreCase)]
    private static partial Regex Freezing();

    [GeneratedRegex(@"\b(?:refrigerat\w*|fridge|chill\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Fridge();

    [GeneratedRegex(@"\b(?:room temperature|bench|counter)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Bench();
}
