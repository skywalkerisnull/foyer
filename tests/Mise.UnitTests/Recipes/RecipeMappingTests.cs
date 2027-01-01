using Google.Protobuf.Reflection;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;
using Mise.Server.Recipes;

namespace Mise.UnitTests.Recipes;

public class RecipeMappingTests
{
    /// <summary>What saving doesn't take from the caller: worked out, or kept by the server.</summary>
    private static readonly string[] Ours = ["id", "photos", "create_time", "update_time", "offers_sides", "shown_equipment", "shown_amounts", "latest_note", "note_count"];

    [Fact]
    public void Everything_that_can_be_set_on_a_recipe_is_kept()
    {
        var sent = new Recipe
        {
            Title = "Pancakes", Description = "Fluffy", Servings = 3, PrepMinutes = 5, CookMinutes = 20, SourceUrl = "https://example.com/pancakes",
            RoastProfileId = Guid.NewGuid().ToString(), Batchable = true, Course = Course.Side, SidesOffer = SidesOffer.Yes, MakesQuantity = 12, MakesUnit = "pancakes",
            Equipment = Equipment.FryingPan, Amounts = RecipeAmounts.Eaters, Bases = 4, BaseMm = 300,
            Ingredients = { new Ingredient { Name = "flour", Quantity = 2, Unit = "cup" } }, Tags = { "breakfast" },
            Method = { new RecipeStep { Text = "Whisk." } }, Steps = { "Whisk." },
        };
        var given = Recipe.Descriptor.Fields.InDeclarationOrder().Where(f => !Ours.Contains(f.Name)).ToList();
        // A field added to the contract has to be given a value above, so that its saving is checked.
        Assert.All(given, f => Assert.True(IsSet(sent, f), $"Give {f.Name} a value here."));

        var entity = new RecipeEntity { Title = "" };
        entity.Apply(sent);
        var kept = entity.ToContract();

        Assert.All(given.Where(f => !f.IsRepeated), f => Assert.Equal((f.Name, f.Accessor.GetValue(sent)), (f.Name, f.Accessor.GetValue(kept))));
        Assert.Equal(("flour", "breakfast", "Whisk."), (kept.Ingredients.Single().Name, kept.Tags.Single(), kept.Method.Single().Text));
        Assert.Equal(Equipment.FryingPan, kept.ShownEquipment);
    }

    private static bool IsSet(Recipe recipe, FieldDescriptor field) => field.Accessor.GetValue(recipe) switch
    {
        System.Collections.ICollection many => many.Count > 0,
        string text => text.Length > 0,
        Enum e => Convert.ToInt32(e) != 0,
        bool on => on,
        int n => n != 0,
        double d => d != 0,
        var other => other is not null,
    };
}
