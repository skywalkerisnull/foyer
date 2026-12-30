using Mise.Server.Pantry;

namespace Mise.UnitTests;

public class IngredientMatchTests
{
    [Theory]
    [InlineData("zucchinis", "zucchini", true)]
    [InlineData("zucchini", "large zucchini, grated", true)]
    [InlineData("Zucchini", "Zucchinis", true)]
    [InlineData("cherry tomatoes", "punnet cherry tomato", true)]
    [InlineData("tomato", "cherry tomatoes", true)]
    [InlineData("cherry tomatoes", "tomatoes", false)]
    [InlineData("salt", "salted butter", false)]
    [InlineData("egg", "eggplant", false)]
    [InlineData("chicken", "chicken thigh fillets", true)]
    [InlineData("", "anything", false)]
    public void Matches_whole_words_ignoring_case_and_plurals(string have, string ingredient, bool expected) =>
        Assert.Equal(expected, IngredientMatch.Matches(have, ingredient));

    // What we have may name the form it's kept in ("garlic cloves"): a recipe asking for the food itself still uses it.
    [Theory]
    [InlineData("garlic cloves", "garlic", true)]
    [InlineData("Garlic cloves", "Garlic", true)]
    [InlineData("garlic", "garlic cloves", true)]
    [InlineData("garlic bulb", "crushed garlic", true)]
    [InlineData("basil leaves", "fresh basil", true)]
    [InlineData("bacon rashers", "bacon", true)]
    [InlineData("celery stalks", "celery", true)]
    // Only a form word is let go: anything else in what we have still has to be in the recipe.
    [InlineData("garlic bread", "garlic", false)]
    [InlineData("garlic butter", "garlic", false)]
    [InlineData("cloves", "garlic", false)]
    [InlineData("cloves", "ground cloves", true)]
    [InlineData("chicken fillets", "chicken thighs", false)]
    public void What_we_have_may_name_its_form(string have, string ingredient, bool expected) =>
        Assert.Equal(expected, IngredientMatch.Matches(have, ingredient));

    // One word of a name can be another food altogether: what we have of it isn't that.
    [Theory]
    [InlineData("Peas", "snow peas", false)]
    [InlineData("peas", "sugar snap peas, trimmed", false)]
    [InlineData("peas", "split peas", false)]
    [InlineData("potatoes", "sweet potato", false)]
    [InlineData("butter", "peanut butter", false)]
    [InlineData("milk", "coconut milk", false)]
    [InlineData("cream", "sour cream", false)]
    [InlineData("rice", "rice vinegar", false)]
    [InlineData("chicken", "chicken stock", false)]
    [InlineData("garlic cloves", "garlic powder", false)]
    // The same food said more closely still is it, and so is the food itself.
    [InlineData("peas", "frozen peas", true)]
    [InlineData("frozen peas", "peas", true)]
    [InlineData("frozen peas", "snow peas", false)]
    [InlineData("peas", "peas", true)]
    [InlineData("snow peas", "snow peas", true)]
    [InlineData("snow peas", "peas", false)]
    [InlineData("sweet potatoes", "large sweet potato", true)]
    [InlineData("peas", "peas or snow peas", true)]
    [InlineData("stock", "chicken stock", true)]
    [InlineData("vinegar", "rice vinegar", true)]
    [InlineData("butter", "unsalted butter", true)]
    public void A_name_with_the_same_word_can_be_another_food(string have, string ingredient, bool expected) =>
        Assert.Equal(expected, IngredientMatch.IsOnHand(IngredientMatch.Words(have), IngredientMatch.Words(ingredient)));

    /// <summary>Someone who can't have peas is warned of snow peas all the same.</summary>
    [Fact]
    public void A_warning_is_given_for_anything_with_the_word()
    {
        Assert.True(Mise.Server.Household.FoodWarnings.AllergyMatches("peas", "snow peas"));
        Assert.True(Mise.Server.Household.FoodWarnings.DislikeMatches("peas", "snow peas"));
    }
}
