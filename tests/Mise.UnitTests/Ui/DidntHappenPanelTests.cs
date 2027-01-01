using Mise.Server.Plans;
using AngleSharp.Dom;
using Mise.Contracts.Plans.V1;
using Mise.Server.Web;
using Mise.Server.Web.Components.Partials;
using Mise.Server.Web.Components.Plan;
using static Mise.UnitTests.Web.PlanSamples;

namespace Mise.UnitTests.Ui;

public class DidntHappenPanelTests
{
    private static readonly DateOnly Monday = new(2026, 12, 21);

    private static DidntHappenModel Model(string id = "roast", string? what = null, DateOnly? to = null, bool shopped = false)
    {
        var week = Week();
        var days = PlanView.Build(week, null, Monday, true, [], null).Days;
        return DidntHappenModel.Build(WeekStart, week.Entries.Single(e => e.Id == id), days, what, to, Monday, shopped);
    }

    private static Task<IElement> RenderAsync(DidntHappenModel model, bool open = false) =>
        UiRenderer.RenderAsync<DidntHappenPanel>(new Dictionary<string, object?> { ["Model"] = model, ["Open"] = open });

    [Theory]
    [Setting("mise.leftovers_latest")]
    [InlineData(6, "here they're eaten within 3 days")]
    [InlineData(2, "here they're eaten within 2 days")]
    [InlineData(1, "here they're eaten within a day")]
    public async Task Too_late_for_leftovers_says_what_the_home_chose(int latest, string why)
    {
        var week = Week();
        var days = PlanView.Build(week, null, Monday, true, [], null).Days;
        var model = DidntHappenModel.Build(WeekStart, week.Entries.Single(e => e.Id == "roast"), days, DidntHappenModel.TurnIntoLeftovers, null, Monday, false, PlanWays.Usual with { LeftoversLatest = latest }) with { Nights = [] };
        Assert.Contains(why, (await RenderAsync(model)).TextContent);
    }

    [Fact]
    public async Task Moving_to_a_night_with_a_vote_shows_what_changes()
    {
        var root = await RenderAsync(Model(to: new DateOnly(2026, 12, 24), shopped: true));

        var dialog = root.QuerySelector("dialog#didnt-happen-panel.panel-dialog")!;
        Assert.Equal("Sunday's roast didn't happen", dialog.QuerySelector("h2#didnt-happen-panel-title")!.TextContent);
        Assert.Contains("Rolled rib eye roast · Sunday 20 dinner", dialog.TextContent);

        var choose = dialog.QuerySelector("form[method=get][action='/mise/plan/entries/roast/didnt-happen']")!;
        Assert.Equal("/mise/plan/entries/_didnt-happen", choose.GetAttribute("hx-get"));
        Assert.Equal(".panel-body", choose.GetAttribute("hx-select"));
        Assert.Equal(["Move to another night", "Turn into leftovers", "Skip it"],
            choose.QuerySelectorAll("label.row .row__title").Select(t => t.TextContent));
        Assert.Equal("move", choose.QuerySelector("input[name=what]:checked")!.GetAttribute("value"));

        var picker = choose.QuerySelector("fieldset.night-picker")!;
        Assert.Equal("Which night?", picker.QuerySelector("legend.field__label")!.TextContent);
        var thursday = picker.QuerySelector("input[type=radio][name=to][value='2026-12-24']")!;
        Assert.True(thursday.HasAttribute("checked"));
        Assert.Equal("Thu 24, Vote", thursday.GetAttribute("aria-label"));
        Assert.Equal(7, picker.QuerySelectorAll("input[name=to]").Length);
        Assert.Equal("Show what changes", choose.QuerySelector("noscript")!.TextContent.Trim());

        Assert.Equal(
            [
                "Monday's Leftovers: Rolled rib eye roast depend on this meal. They'll move to Friday 25 too.",
                "That's 4 days later. It was bought for Sunday: check the use-by dates, or freeze it today.",
                "Already on this week's shopping. It won't be bought again.",
                "Thursday's vote closes.",
            ],
            dialog.QuerySelectorAll(".alert").Select(a => a.TextContent.Trim()));
        Assert.Null(dialog.QuerySelector(".swap-card"));

        var post = dialog.QuerySelector("form[method=post][action='/mise/plan/entries/roast/move']")!;
        Assert.Equal("#plan", post.GetAttribute("hx-target"));
        Assert.Equal("2026-12-24", post.QuerySelector("input[name=date]")!.GetAttribute("value"));
        Assert.Equal("3", post.QuerySelector("input[name=slot]")!.GetAttribute("value"));
        Assert.Equal("false", post.QuerySelector("input[name=swap]")!.GetAttribute("value"));
        Assert.Equal("Didn't happen", post.QuerySelector("input[name=reason]")!.GetAttribute("value"));
        Assert.Equal(WeekStart, post.QuerySelector("input[name=week]")!.GetAttribute("value"));
        Assert.Equal("Move roast to Thursday 24", post.QuerySelector("button.btn--primary.btn--lg.btn--block")!.TextContent.Trim());

        // In the fragment Cancel closes the dialog; on the page it goes back to the plan.
        Assert.NotNull(dialog.QuerySelector("form[method=dialog] .btn--ghost"));
        var page = await RenderAsync(Model(to: new DateOnly(2026, 12, 24)), open: true);
        Assert.Equal($"/mise/plan/{WeekStart}", page.QuerySelectorAll("a.btn--ghost").Single(a => a.TextContent.Trim() == "Cancel").GetAttribute("href"));
    }

    [Fact]
    public async Task A_night_with_dinner_offers_a_swap()
    {
        var root = await RenderAsync(Model(to: new DateOnly(2026, 12, 22)));

        var card = root.QuerySelector("section.card.card--outline.swap-card")!;
        Assert.Equal("Swap with Spaghetti bolognese?", card.QuerySelector("h2")!.TextContent);
        Assert.Contains("Rolled rib eye roast moves to Tuesday 22", card.TextContent);
        // Sunday has passed, so the bolognese goes where the move will put it: the first free night, here tonight
        // (the rolls move on to Wednesday with the roast).
        Assert.Contains("Spaghetti bolognese moves to Monday 21", card.TextContent);
        Assert.Equal("Sunday has passed, so the bolognese goes to the next night with no dinner planned.",
            card.QuerySelector("p.t-small.muted")!.TextContent.Trim());
        var post = root.QuerySelector("form[method=post]")!;
        Assert.Equal("true", post.QuerySelector("input[name=swap]")!.GetAttribute("value"));
        Assert.Equal("Swap roast and bolognese", post.QuerySelector("button")!.TextContent.Trim());
    }

    [Fact]
    public async Task A_swap_names_the_free_night_and_warns_its_vote_closes()
    {
        // With tonight taken, the next night with no dinner planned is Thursday, which has a vote on.
        var week = Week();
        week.Entries.Add(Entry("curry", "2026-12-21", "Chicken curry", Mise.Contracts.Plans.V1.MealKind.Recipe));
        var days = PlanView.Build(week, null, Monday, true, [], null).Days;
        var model = DidntHappenModel.Build(WeekStart, week.Entries.Single(e => e.Id == "roast"), days, null, new DateOnly(2026, 12, 22), Monday, true);

        var root = await RenderAsync(model);

        var card = root.QuerySelector("section.swap-card")!;
        Assert.Contains("Spaghetti bolognese moves to Thursday 24", card.TextContent);
        Assert.Equal("Sunday has passed, so the bolognese goes to the next night with no dinner planned. Thursday's vote closes.",
            card.QuerySelector("p.t-small.muted")!.TextContent.Trim());
        Assert.NotNull(root.QuerySelector("form[method=post][action='/mise/plan/entries/roast/move']"));
    }

    [Fact]
    public async Task A_swap_onto_a_night_that_has_not_passed_goes_back_to_the_old_night()
    {
        var model = Model("bolognese", to: new DateOnly(2026, 12, 23));

        var root = await RenderAsync(model);

        var card = root.QuerySelector("section.swap-card")!;
        Assert.Contains("Beef and barley soup moves to Tuesday 22", card.TextContent);
        Assert.Null(card.QuerySelector("p.t-small.muted"));
    }

    [Fact]
    public async Task Leftovers_and_skip_say_what_they_do()
    {
        var leftovers = await RenderAsync(Model(what: "leftovers", to: new DateOnly(2026, 12, 22)));
        var post = leftovers.QuerySelector("form[method=post][action='/mise/plan/entries/roast/leftovers']")!;
        Assert.Equal("Plan leftovers for Tuesday 22", post.QuerySelector("button")!.TextContent.Trim());
        // The fridge keeps them 3 days: Monday to Wednesday.
        Assert.Equal(["2026-12-21", "2026-12-22", "2026-12-23"],
            leftovers.QuerySelectorAll("input[name=to]").Select(i => i.GetAttribute("value")));

        // Skipping a meal its leftovers come from takes them too, and says so first.
        var week = Week();
        var roast = await RenderAsync(Model(what: "skip") with { Removal = RemoveModel.Build(WeekStart, "roast", [.. week.Entries.Where(e => e.Id is "roast" or "rolls")]) });
        Assert.Equal("Monday's dinner is its leftovers. That comes off the plan too.", roast.QuerySelector(".alert--warn")!.TextContent.Trim());
        var skip = roast.QuerySelector("form[method=post][action='/mise/plan/entries/roast/skip']")!;
        Assert.Equal("Skip it and remove its leftovers", skip.QuerySelector("button")!.TextContent.Trim());
        Assert.Equal("rolls", skip.QuerySelector("input[name=also]")!.GetAttribute("value"));

        var bolognese = await RenderAsync(Model("bolognese", what: "skip"));
        Assert.Null(bolognese.QuerySelector("fieldset.night-picker"));
        Assert.Equal("Skip Spaghetti bolognese",
            bolognese.QuerySelector("form[method=post][action='/mise/plan/entries/bolognese/skip'] button")!.TextContent.Trim());

        // Takeaway can't be leftovers.
        var pizza = await RenderAsync(Model("pizza", what: "leftovers"));
        Assert.DoesNotContain(pizza.QuerySelectorAll(".row__title"), t => t.TextContent == "Turn into leftovers");
        Assert.Equal("move", pizza.QuerySelector("input[name=what]:checked")!.GetAttribute("value"));
    }

    [Fact]
    public async Task Move_to_offers_any_day_meal_and_swap()
    {
        var week = Week();
        var days = PlanView.Build(week, null, Monday, true, [], null).Days;
        var model = MoveToModel.Build(WeekStart, week.Entries.Single(e => e.Id == "bolognese"), days, null, null, null, Monday);
        var root = await UiRenderer.RenderAsync<MoveToPanel>(new Dictionary<string, object?> { ["Model"] = model, ["Open"] = false });

        Assert.Equal("Move Spaghetti bolognese", root.QuerySelector("h2#move-to-panel-title")!.TextContent);
        var post = root.QuerySelector("form[method=post][action='/mise/plan/entries/bolognese/move']")!;
        Assert.Equal(7, post.QuerySelectorAll("input[name=date]").Length);
        Assert.Equal("Sat 19, Swap", post.QuerySelector("input[name=date][value='2026-12-19']")!.GetAttribute("aria-label"));
        Assert.Equal("3", post.QuerySelector("input[name=slot]:checked")!.GetAttribute("value"));
        Assert.NotNull(post.QuerySelector("input[type=checkbox][name=swap][value=true]"));
        Assert.Contains("Swap with what's there", post.TextContent);
        Assert.Equal("Move it", post.QuerySelector("button.btn--primary")!.TextContent.Trim());
        Assert.Equal("/mise/plan/entries/bolognese/move-to?week=2026-12-19&on=2026-12-26&slot=3",
            root.QuerySelector("a[aria-label='Later week']")!.GetAttribute("href"));
    }

    [Fact]
    public async Task Done_shopping_for_parents_and_undo()
    {
        Task<IElement> Render(bool parent, DateOnly? on) => UiRenderer.RenderAsync<ShoppingListView>(new Dictionary<string, object?>
        {
            ["WeekStart"] = WeekStart, ["Items"] = Array.Empty<ShoppingItem>(), ["CanPlan"] = parent, ["CanShop"] = parent, ["ShoppedOn"] = on,
        });

        var open = await Render(true, null);
        var form = open.QuerySelector($"form[action='/mise/shopping/{Weeks.ToText(Weeks.Middle(DateOnly.Parse(WeekStart, null)))}/shopped'][hx-target='#shopping-list']")!;
        Assert.Equal("true", form.QuerySelector("input[name=shopped]")!.GetAttribute("value"));
        Assert.Equal("Done shopping", form.QuerySelector("button.btn--secondary.btn--block")!.TextContent.Trim());
        Assert.Contains("Meals moved to another week after this stay on this list.", open.QuerySelector(".shopped")!.TextContent);

        var done = await Render(true, new DateOnly(2026, 12, 19));
        Assert.Equal("Shopped Saturday 19 December.", done.QuerySelector(".alert--success")!.TextContent.Trim());
        Assert.Equal("false", done.QuerySelector("input[name=shopped]")!.GetAttribute("value"));
        Assert.Equal("Not done yet", done.QuerySelector("button.btn--ghost.btn--sm")!.TextContent.Trim());

        var child = await Render(false, null);
        Assert.Null(child.QuerySelector("form[action$='/shopped']"));
    }
}
