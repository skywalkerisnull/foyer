using Mise.Contracts.Recipes.V1;
using Mise.Server.Web.Components.Ui;

namespace Mise.Server.Web;

/// <summary>What a recipe is mainly made with, in words and as the icon on "Start cooking".</summary>
public static class EquipmentText
{
    /// <summary>In the order the editor lists them.</summary>
    public static readonly IReadOnlyList<(Equipment Value, string Name)> All =
    [
        (Equipment.Pot, "Pot"), (Equipment.FryingPan, "Frying pan or wok"), (Equipment.Oven, "Oven"), (Equipment.PizzaOven, "Pizza oven"),
        (Equipment.AirFryer, "Air fryer"), (Equipment.Barbecue, "Barbecue"), (Equipment.Smoker, "Smoker"), (Equipment.SlowCooker, "Slow cooker"),
        (Equipment.PressureCooker, "Pressure cooker"), (Equipment.RiceCooker, "Rice cooker"), (Equipment.Microwave, "Microwave"),
        (Equipment.Blender, "Blender or food processor"), (Equipment.Mixer, "Mixer"), (Equipment.IceCreamMaker, "Ice cream maker"),
        (Equipment.GravyBoat, "Gravy boat"), (Equipment.MixingBowl, "Mixing bowl, nothing cooked"),
    ];

    /// <summary>The flame, then each one's, for the Cook tab.</summary>
    public static IReadOnlyList<string> Shapes { get; } = [Icons.Markup(IconName.Flame), .. All.Select(e => Icons.Markup(Icon(e.Value)))];

    /// <summary>Null when it isn't known.</summary>
    public static string? Name(Equipment equipment) => All.FirstOrDefault(e => e.Value == equipment).Name;

    /// <summary>The flame when it isn't known.</summary>
    public static IconName Icon(Equipment equipment) => equipment switch
    {
        Equipment.Pot => IconName.Pot,
        Equipment.FryingPan => IconName.FryingPan,
        Equipment.Oven => IconName.Oven,
        Equipment.PizzaOven => IconName.PizzaOven,
        Equipment.AirFryer => IconName.AirFryer,
        Equipment.Barbecue => IconName.Barbecue,
        Equipment.Smoker => IconName.Smoker,
        Equipment.SlowCooker => IconName.SlowCooker,
        Equipment.PressureCooker => IconName.PressureCooker,
        Equipment.RiceCooker => IconName.RiceCooker,
        Equipment.Microwave => IconName.Microwave,
        Equipment.Blender => IconName.Blender,
        Equipment.Mixer => IconName.Mixer,
        Equipment.IceCreamMaker => IconName.IceCreamMaker,
        Equipment.GravyBoat => IconName.GravyBoat,
        Equipment.MixingBowl => IconName.MixingBowl,
        _ => IconName.Flame,
    };

    /// <summary>For a recipe or a meal in a list: what it's made with, or the plain recipe icon when that isn't known.</summary>
    public static IconName RecipeIcon(Equipment equipment) => Icon(equipment) is var icon and not IconName.Flame ? icon : IconName.Recipe;
}
