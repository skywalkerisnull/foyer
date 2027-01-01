using System.Globalization;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>
/// How much a pizza meal takes (ADR-0016): dough and toppings go by area, exactly, for the pizzas made. Never by servings or who's eating. Pure.
/// <c>js/cook-calc.js</c> has a copy: change both together.
/// </summary>
public static class PizzaAmounts
{
    /// <summary>
    /// What a dough is multiplied by for <paramref name="made"/> pizzas of <paramref name="sizeMm"/>. A recipe that doesn't say what bases it makes is made once, as written.
    /// </summary>
    /// <param name="servings">For several with no size (<paramref name="sizeMm"/> is 0), how many the recipe serves: one each, or a base each when it says what it makes.</param>
    public static double DoughScale(int made, int sizeMm, int bases, int baseMm, int servings = 0) =>
        sizeMm == 0 && made > 0 && (bases > 0 ? bases : servings) is > 0 and var each ? (double)made / each : made <= 0 || sizeMm <= 0 || bases <= 0 || baseMm <= 0 ? 1 : (double)((long)made * sizeMm * sizeMm) / ((long)bases * baseMm * baseMm);

    /// <summary>How many bases a dough makes at <paramref name="scale"/> times what's written: always whole, and at least one. 0 for a recipe that isn't a dough.</summary>
    public static int Bases(int bases, double scale) => bases <= 0 ? 0 : (int)Math.Max(1, Math.Floor((bases * (scale > 0 ? scale : 1)) + 0.5));

    /// <summary>What the toppings of one pizza, written for <paramref name="writtenMm"/>, are multiplied by on one of <paramref name="sizeMm"/>.</summary>
    public static double ToppingScale(int sizeMm, int writtenMm) => sizeMm <= 0 || writtenMm <= 0 ? 1 : (double)((long)sizeMm * sizeMm) / ((long)writtenMm * writtenMm);

    /// <summary>A pizza's toppings for <paramref name="count"/> of them at <paramref name="sizeMm"/>.</summary>
    public static IEnumerable<Ingredient> Toppings(IEnumerable<Ingredient> toppings, int writtenMm, int sizeMm, int count) =>
        toppings.Select(t => AmountText.Scaled(t, count * ToppingScale(sizeMm, writtenMm)));

    /// <summary>
    /// How many are eaten that night when nobody has said: one of the home's usual size a serving, so more of a smaller one, but never more than are made.
    /// </summary>
    public static int Tonight(int servings, int made, int sizeMm, int usualMm) =>
        servings <= 0 ? 0 : (int)Math.Clamp(Math.Ceiling(Math.Round(servings * ToppingScale(usualMm, sizeMm), 6)), 0, made);
}

/// <summary>How big a pizza is, in words. Kept in millimetres, and said in inches or centimetres as the home likes. Pure; <c>js/cook-calc.js</c> has a copy.</summary>
public static class PizzaSize
{
    public const int Least = 100, Most = 600;

    public static bool IsSize(int mm) => mm is >= Least and <= Most;

    /// <summary>The number alone, to the nearest half: "12", "30.5".</summary>
    public static string Number(int mm, bool inches) => (Math.Round(mm / (inches ? 25.4 : 10) * 2, MidpointRounding.AwayFromZero) / 2).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>"30 cm", or 12" in inches.</summary>
    public static string Text(int mm, bool inches) => inches ? $"{Number(mm, true)}\"" : $"{Number(mm, false)} cm";

    /// <summary>With the other beside it: "30 cm (12")".</summary>
    public static string Both(int mm, bool inches) => $"{Text(mm, inches)} ({Text(mm, !inches)})";

    /// <summary>What was typed, in the home's own measure, in millimetres; null when it isn't a size of <see cref="Least"/> to <see cref="Most"/>.</summary>
    /// <param name="like">Sizes in use already: one that reads the same as what was typed is what was meant, so 12" is the home's 300 mm and not 305.</param>
    public static int? Parse(string? typed, bool inches, params int[] like)
    {
        var text = (typed ?? "").Trim().TrimEnd('"', '″').Replace("cm", "", StringComparison.OrdinalIgnoreCase).Trim().Replace(',', '.');
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) || number > 1000) return null;
        foreach (var size in like)
            if (IsSize(size) && Number(size, inches) == number.ToString("0.#", CultureInfo.InvariantCulture)) return size;
        var mm = (int)Math.Round(number * (inches ? 25.4m : 10m), MidpointRounding.AwayFromZero);
        return IsSize(mm) ? mm : null;
    }
}
