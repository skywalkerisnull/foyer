namespace Mise.Server.Auth;

/// <summary>Mise's names for Foyer's two roles: a parent is an adult.</summary>
public static class MiseRoles
{
    public const string ClaimType = Foyer.Roles.ClaimType;
    public const string Parent = Foyer.Roles.Adult;
    public const string Child = Foyer.Roles.Child;
}

public static class MisePolicies
{
    public const string Member = Foyer.Policies.Member;
    /// <summary>For who the household is (removing, merging and moving sign-ins): never something to give away.</summary>
    public const string Adult = Foyer.Policies.Adult;
    public const string Plan = "mise.plan";
    public const string Recipes = "mise.recipes";
    public const string Shopping = "mise.shopping";
    public const string Freezer = "mise.freezer";
    public const string Kitchen = "mise.kitchen";
    /// <summary>An assistant never has it: what a person asks while cooking is asked by a person.</summary>
    public const string CookHelp = "mise.cook_help";

    /// <summary>What an adult can give someone or take away (ADR-0007). Adults have them all to begin with, and children none.</summary>
    public static IReadOnlyList<Foyer.Permission> All { get; } =
    [
        new(Plan, "Change the week's plan", "Add, move and remove meals, pick the winner of a vote, and say who's eating."),
        new(Recipes, "Change recipes", "Add, import, edit and delete them."),
        new(Shopping, "Do the shopping", "Choose the products we buy, and send the list to Coles."),
        new(Freezer, "Look after the freezer", "Add and change frozen meals, and mark dinner as cooked."),
        new(Kitchen, "Kitchen settings", "Who eats what, takeaway places and roast guides."),
        new(CookHelp, "Ask Lumen while cooking", "Ask about the food in cook mode, with a photo if they like. The question, the recipe and the photo go to whoever answers.", Assistants: false),
    ];
}
