using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;
using Mise.Server.Recipes;
using Mise.Server.Web;
using Mise.Server.Web.Components.Ui;

namespace Mise.UnitTests.Recipes;

public class RecipeEquipmentTests
{
    private static RecipeEntity Of(params string[] steps) => new() { Title = "Dish", Steps = [.. steps.Select((s, i) => new RecipeStepEntity { Position = i, Text = s })] };

    [Theory]
    [InlineData("Heat the milk in a saucepan.|Freeze in the Ninja Creami tub.", Equipment.IceCreamMaker)]
    [InlineData("Pour into the ice cream maker and churn.", Equipment.IceCreamMaker)]
    [InlineData("Smoke at 110°C for 8 hours.", Equipment.Smoker)]
    [InlineData("Add the smoked paprika and simmer.", Equipment.Pot)]
    [InlineData("Cook on the BBQ for 10 minutes.", Equipment.Barbecue)]
    [InlineData("Stir in the BBQ sauce and simmer.", Equipment.Pot)]
    [InlineData("Brown the mince in a frying pan.|Slow cook for 8 hours.", Equipment.SlowCooker)]
    [InlineData("Boil the pasta.|Bake for 20 minutes.", Equipment.Oven)]
    [InlineData("Fry the onion.|Simmer for an hour.", Equipment.FryingPan)]
    [InlineData("Put it all in the blender.", Equipment.Blender)]
    [InlineData("Heat a stainless-steel pan on a medium heat.|Keep warm in a low oven.", Equipment.FryingPan)]
    [InlineData("Put the roasting pan in the oven.", Equipment.Oven)]
    [InlineData("Mix with the baking powder.", Equipment.Unspecified)]
    public void The_most_telling_thing_in_its_steps(string steps, Equipment equipment) => Assert.Equal(equipment, RecipeEquipment.Find(Of(steps.Split('|'))));

    [Fact]
    public void A_sauce_has_a_gravy_boat_a_roast_an_oven_and_what_someone_said_wins()
    {
        var sauce = Of("Simmer in a pot.");
        sauce.Course = (short)Course.Sauce;
        Assert.Equal(Equipment.GravyBoat, RecipeEquipment.Find(sauce));
        var roast = Of("Rest and carve.");
        roast.RoastProfileId = Guid.NewGuid();
        Assert.Equal(Equipment.Oven, RecipeEquipment.Find(roast));
        roast.EquipmentFound = (short)Equipment.Oven;
        Assert.Equal(Equipment.Oven, RecipeEquipment.Shown(roast));
        roast.Equipment = (short)Equipment.Smoker;
        Assert.Equal(Equipment.Smoker, RecipeEquipment.Shown(roast));
    }

    [Fact]
    public void Every_kind_has_a_name_and_an_icon_of_its_own()
    {
        var kinds = Enum.GetValues<Equipment>().Where(e => e != Equipment.Unspecified).ToList();
        Assert.Equal(kinds.Order(), EquipmentText.All.Select(e => e.Value).Order());
        Assert.Equal(kinds.Count, kinds.Select(EquipmentText.Icon).Where(i => i != IconName.Flame).Distinct().Count());
        Assert.Equal(IconName.Flame, EquipmentText.Icon(Equipment.Unspecified));
        Assert.All(kinds, k => Assert.Equal(EquipmentText.Icon(k), EquipmentText.RecipeIcon(k)));
        Assert.Equal(IconName.Recipe, EquipmentText.RecipeIcon(Equipment.Unspecified));
    }
}
