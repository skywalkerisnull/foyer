using AngleSharp.Dom;
using Mise.Contracts.Plans.V1;
using Mise.Server.Web;
using Mise.Server.Web.Components.Plan;
using static Mise.UnitTests.Web.PlanSamples;

namespace Mise.UnitTests.Ui;

public class RemovePanelTests
{
    private static MealEntry Meal(string id, string date, string title, string leftoversOf = "", string with = "", MealSlot slot = MealSlot.Dinner) => new()
    {
        Id = id, Date = date, Slot = slot, RecipeTitle = title, Kind = leftoversOf.Length > 0 ? MealKind.Leftovers : MealKind.Recipe, LeftoversOfEntryId = leftoversOf, WithEntryId = with,
    };

    private static Task<IElement> RenderAsync(RemoveModel model, bool open = false) =>
        UiRenderer.RenderAsync<RemovePanel>(new Dictionary<string, object?> { ["Model"] = model, ["Open"] = open });

    [Fact]
    public async Task One_with_leftovers_names_their_day_and_offers_both_or_neither()
    {
        var root = await RenderAsync(RemoveModel.Build(WeekStart, "roast", [.. Week().Entries.Where(e => e.Id is "roast" or "rolls")])!);

        Assert.Equal("Remove Rolled rib eye roast?", root.QuerySelector("h2")!.TextContent);
        Assert.Contains("Monday's dinner is its leftovers.", root.TextContent);
        Assert.Equal(["Sunday 20 dinner", "Monday 21 dinner"], root.QuerySelectorAll(".row__sub").Select(r => r.TextContent));
        var form = root.QuerySelector("form[method=post][action='/mise/plan/entries/roast/delete']")!;
        Assert.Equal("Remove both", form.QuerySelector("button")!.TextContent.Trim());
        Assert.Equal(("2026-12-20", "rolls"), (form.QuerySelector("input[name=date]")!.GetAttribute("value"), form.QuerySelector("input[name=also]")!.GetAttribute("value")));
        Assert.Equal("Keep them", root.QuerySelector(".didnt-happen__actions form[method=dialog] button")!.TextContent.Trim());
        Assert.Null(root.QuerySelector(".alert"));
    }

    [Fact]
    public async Task More_are_counted_with_what_is_served_with_them_and_eaten_ones_stay()
    {
        var curry = Meal("curry", "2026-12-20", "Curry");
        curry.Leftovers.Add(new LeftoversUse { EntryId = "had", Date = "2026-12-21" });
        curry.Leftovers.Add(new LeftoversUse { EntryId = "wed", Date = "2026-12-23" });
        var model = RemoveModel.Build(WeekStart, "curry",
        [
            curry, Meal("rice", "2026-12-20", "Rice", with: "curry"),
            Meal("wed", "2026-12-23", "Leftovers: Curry", "curry"), Meal("beans", "2026-12-23", "Beans", with: "wed"),
            // A dish of a meal that stays, and one made from the beans.
            Meal("side", "2026-12-24", "Leftovers: Rice", "rice", with: "elsewhere"), Meal("late", "2026-12-25", "Leftovers: Beans", "beans", slot: MealSlot.Lunch),
        ])!;

        var root = await RenderAsync(model with { Changed = true }, open: true);

        Assert.Equal("Wednesday's dinner and part of Thursday's dinner are its leftovers.", model.Why);
        Assert.Equal(["Sunday 20 dinner, with Rice", "Wednesday 23 dinner, with Beans", "Part of Thursday 24 dinner", "Friday 25 lunch"], root.QuerySelectorAll(".row__sub").Select(r => r.TextContent));
        Assert.Contains("Remove all 4", root.TextContent);
        Assert.Contains("Monday's leftovers were eaten, so they stay on the plan.", root.TextContent);
        Assert.Contains("More leftovers were planned from it since.", root.QuerySelector(".alert--warn")!.TextContent);
        Assert.Equal($"/mise/plan/{WeekStart}", root.QuerySelector("a.btn")!.GetAttribute("href"));
        Assert.True(model.Said(["wed", "side", "late"]));
        Assert.False(model.Said(["wed"]));
    }

    [Fact]
    public void One_that_has_gone_is_not_asked_about() => Assert.Null(RemoveModel.Build(WeekStart, "roast", []));
}
