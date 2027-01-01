using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;

namespace Mise.UnitTests.Plans;

/// <summary>Which line of a roast is the meat (<see cref="RoastMeat"/>).</summary>
public class RoastMeatTests
{
    private const string RibEye = "Beef: rolled rib eye / scotch fillet roast", Lamb = "Lamb: leg, bone-in", Chicken = "Chicken: whole", Pork = "Pork: rolled loin with crackling";

    /// <summary>"2000 g topside"; one with no weight is only its name.</summary>
    private static Ingredient Line(string text) => text.Split(" g ", 2) is [var grams, var name] ? new Ingredient { Name = name, Quantity = double.Parse(grams), Unit = "g" } : new Ingredient { Name = text };

    private static string? Find(string guide, params string[] lines) => RoastMeat.Find([.. lines.Select(Line)], guide)?.Name;

    [Theory]
    [InlineData(RibEye, "rolled rib eye roast", "1500 g rolled rib eye roast", "olive oil", "garlic cloves", "rosemary", "sea salt flakes")]
    [InlineData(RibEye, "scotch fillet", "500 g beef stock", "2000 g scotch fillet", "beef gravy powder", "ribs of celery")]
    [InlineData(Lamb, "leg of lamb", "leg of lamb", "anchovy fillets", "lamb stock")]
    [InlineData(Chicken, "whole chicken", "whole chicken", "chicken stock", "lemon", "chicken seasoning")]
    [InlineData(Pork, "pork loin", "1800 g pork loin", "200 g pork mince", "apple sauce")]
    [InlineData("", "turkey breast", "1200 g turkey breast", "butter", "100 g bacon")]
    // Another animal in it isn't the roast.
    [InlineData(RibEye, "beef joint", "1500 g beef joint", "300 g chicken thighs")]
    // Two as good by name: one is far heavier.
    [InlineData(RibEye, "beef topside", "2000 g beef topside", "400 g beef brisket")]
    public void It_goes_by_the_words(string guide, string meat, params string[] lines) => Assert.Equal(meat, Find(guide, lines));

    [Theory]
    // Nothing says meat.
    [InlineData(RibEye, "1500 g Sunday special", "olive oil")]
    [InlineData(RibEye, "500 g beef stock", "gravy powder")]
    // As good as each other, or the better name is much the lighter.
    [InlineData(RibEye, "1000 g beef topside", "900 g beef brisket")]
    [InlineData(RibEye, "beef topside", "beef brisket")]
    public void What_isnt_sure_isnt_said(string guide, params string[] lines) => Assert.Null(Find(guide, lines));
}
