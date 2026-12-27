using Mise.Contracts.Household.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Web;
using Mise.Server.Web.Components.Plan;

namespace Mise.UnitTests.Ui;

public class NotificationComponentTests
{
    private static readonly Person Mum = new() { Id = "p-mum", Name = "Mum" };
    private static readonly Person Ella = new() { Id = "p-ella", Name = "Ella" };
    private static readonly Person Dad = new() { Id = "p-dad", Name = "Dad" };

    private static MealEntry Meal(params string[] cooks)
    {
        var e = new MealEntry { Id = "m1", RecipeTitle = "Lasagne", Kind = MealKind.Recipe, RecipeId = "r1", Status = MealEntryStatus.Planned };
        e.CookPersonIds.AddRange(cooks);
        return e;
    }

    [Fact]
    public async Task A_meal_says_who_is_cooking_and_offers_everyone_as_ticks()
    {
        var root = await UiRenderer.RenderAsync<CooksForm>(new Dictionary<string, object?>
        {
            ["Entry"] = Meal("p-ella", "p-mum"), ["People"] = new[] { Mum, Dad, Ella }, ["Date"] = new DateOnly(2026, 12, 22),
        });

        // In the household's order, whatever order they were ticked in.
        Assert.Equal("Cooking: Mum and Ella", root.QuerySelector(".meal-cooks__summary")!.TextContent);
        var form = root.QuerySelector("form[action='/mise/plan/entries/m1/cooks']")!;
        Assert.Equal("#plan", form.GetAttribute("hx-target"));
        Assert.Equal("2026-12-22", form.QuerySelector("input[name=date]")!.GetAttribute("value"));
        var ticks = form.QuerySelectorAll("input[name=cook]").ToDictionary(i => i.GetAttribute("value")!, i => i.HasAttribute("checked"));
        Assert.Equal(new Dictionary<string, bool> { ["p-mum"] = true, ["p-dad"] = false, ["p-ella"] = true }, ticks);
        Assert.NotNull(form.QuerySelector("button[name=clear][value='1']"));
    }

    [Fact]
    public async Task Nobody_named_asks_and_a_dish_or_a_cooked_meal_offers_nothing_to_change()
    {
        var none = await UiRenderer.RenderAsync<CooksForm>(new Dictionary<string, object?>
        {
            ["Entry"] = Meal(), ["People"] = new[] { Mum }, ["Date"] = new DateOnly(2026, 12, 22),
        });
        Assert.Equal("Who's cooking?", none.QuerySelector(".meal-cooks__summary")!.TextContent);
        Assert.Null(none.QuerySelector("button[name=clear]"));

        var cooked = Meal("p-mum");
        cooked.Cooked = true;
        var had = await UiRenderer.RenderAsync<CooksForm>(new Dictionary<string, object?> { ["Entry"] = cooked, ["People"] = new[] { Mum }, ["Date"] = new DateOnly(2026, 12, 22) });
        Assert.Equal("Cooking: Mum", had.QuerySelector(".meal-cooks__summary")!.TextContent);
        Assert.Null(had.QuerySelector("form"));

        var dish = Meal();
        dish.WithEntryId = "m0";
        var side = await UiRenderer.RenderAsync<CooksForm>(new Dictionary<string, object?> { ["Entry"] = dish, ["People"] = new[] { Mum }, ["Date"] = new DateOnly(2026, 12, 22) });
        Assert.Null(side.QuerySelector(".meal-cooks"));
    }
}
