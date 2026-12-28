namespace Potager.Rules;

/// <param name="Name">Its maker's, without the maker: WaterUps, for all of these.</param>
/// <param name="Litres">What its maker says it holds, to the whole litre.</param>
public sealed record Planter(string Key, string Name, int WidthCm, int LengthCm, int Litres);

/// <summary>
/// Wicking boxes whose size and litres their maker gives (https://www.waterups.com.au/pages/planters-raised-beds, read 28 December 2026), to save typing them: only ever
/// offered. The page doesn't say whether one has a float.
/// </summary>
public static class Planters
{
    // The mean of the four below, from 80 for the smallest to 109: near enough to start on, and no nearer.
    public const double LitresPerM2 = 94;

    public static IReadOnlyList<Planter> Known { get; } =
    [
        new("oasis-1680", "Oasis 1680", 167, 87, 140),
        new("oasis-1240", "Oasis 1240", 127, 47, 53),
        new("oasis-8080", "Oasis 8080", 80, 80, 70),
        new("square-planter", "Square Planter", 47, 47, 18),
    ];

    /// <summary>About what one this size holds, to the nearest ten litres, or five for a small one. Null without a size.</summary>
    public static int? About(int widthCm, int lengthCm, bool round = false)
    {
        if (widthCm <= 0 || lengthCm <= 0) return null;
        var litres = (round ? Math.PI / 4 : 1) * widthCm * lengthCm / 10_000 * LitresPerM2;
        var to = litres < 50 ? 5 : 10;
        return Math.Clamp((int)Math.Round(litres / to, MidpointRounding.AwayFromZero) * to, 5, 2000);
    }
}
