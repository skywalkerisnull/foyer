namespace Potager.EndToEndTests;

/// <summary>Nine wicking boxes for an invented garden, at the sizes their maker gives: three of 1665 by 865 mm and 140 litres, and six of 470 by 470 mm and 17.6 litres close together, each with a float.</summary>
internal static class Boxes
{
    public static IEnumerable<(string Name, int X, int Y, object Body)> Nine(string? area = null) => Enumerable.Range(1, 9).Select(n =>
    {
        var (large, x, y) = (n <= 3, n <= 3 ? 150 + ((n - 1) * 190) : 100 + ((n - 4) * 60), n <= 3 ? 400 : 620);
        return ($"Box {n}", x, y, (object)new { name = $"Box {n}", kind = "BED_KIND_RAISED", widthCm = large ? 167 : 47, lengthCm = large ? 87 : 47, reservoirLitres = large ? 140 : 18, hasFloat = true, placement = new { areaId = area ?? "", xCm = x, yCm = y } });
    });
}
