using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Web;
using Mise.Server.Web.Components.Recipes;

namespace Mise.UnitTests.Ui;

/// <summary>The recipe editor's step rows (m-recipe-edit, d-recipe-edit) and the recipe page's method, roast guide and
/// Add to plan cards (m-recipe, m-recipe-roast, d-recipe).</summary>
public class RecipeComponentTests
{
    private static RecipeForm TwoRows() => new()
    {
        Title = "Bolognese",
        Steps =
        [
            new StepRow { Text = "Dice the onion." },
            new StepRow { Text = "Soften the vegetables.", Rule = StepTimingKind.Fixed, Minutes = 8 },
        ],
    };

    private static Task<AngleSharp.Dom.IElement> RenderEditor(RecipeForm form, string? error = null) =>
        UiRenderer.RenderAsync<StepsEditor>(new Dictionary<string, object?> { ["Form"] = form, ["Error"] = error });

    [Fact]
    public async Task Each_row_has_text_rule_and_move_buttons()
    {
        var root = await RenderEditor(TwoRows());

        var section = root.QuerySelector("section#steps-editor.steps-editor")!;
        var rows = section.QuerySelectorAll("ol > li.steps-editor__row");
        Assert.Equal(2, rows.Length);
        Assert.Equal("1", rows[0].QuerySelector(".method__num")!.TextContent);

        var text = section.QuerySelector("input#step-1")!;
        Assert.Equal("Form.Steps[0].Text", text.GetAttribute("name"));
        Assert.Equal("Dice the onion.", text.GetAttribute("value"));
        Assert.Equal("Step 1", section.QuerySelector("label[for=step-1]")!.TextContent.Trim());

        var summary = rows[0].QuerySelector("details.rule-picker > summary")!;
        Assert.Equal("Step 1 timer: none", summary.GetAttribute("aria-label"));
        Assert.Equal("Add timer", summary.QuerySelector(".rule")!.TextContent.Trim());

        var body = rows[0].QuerySelector("details.rule-picker")!;
        Assert.Equal("Step 1 timer", body.QuerySelector("h3")!.TextContent.Trim());
        Assert.Equal("Timer rule", body.QuerySelector(".segmented.segmented--radios")!.GetAttribute("aria-label"));
        Assert.Equal(["None", "Fixed", "PerKg", "RoastGuide", "LongWait"],
            body.QuerySelectorAll("input[type=radio][name='Form.Steps[0].Rule']").Select(r => r.GetAttribute("value")));
        Assert.NotNull(body.QuerySelector("input[type=radio][value=None][checked]"));
        Assert.Equal("Set timer", body.QuerySelector("button[type=button][data-close-details]")!.TextContent.Trim());

        var up = section.QuerySelector("button[name='Form.Command'][value='up:1']")!;
        Assert.Equal("Move step 2 up", up.GetAttribute("aria-label"));
        Assert.Equal("closest form", up.GetAttribute("hx-include"));
        Assert.Equal("#steps-editor", up.GetAttribute("hx-target"));
        Assert.Equal("Move step 1 down", section.QuerySelector("button[value='down:0']")!.GetAttribute("aria-label"));
        Assert.Equal("Delete step 2", section.QuerySelector("button[value='delete:1']")!.GetAttribute("aria-label"));
        Assert.Null(section.QuerySelector("button[value='up:0']"));
        Assert.Null(section.QuerySelector("button[value='down:1']"));

        var add = section.QuerySelector("button[name='Form.Command'][value=add]")!;
        Assert.Equal("Add a step", add.TextContent.Trim());
        Assert.StartsWith("Timer rules: None; Fixed", section.QuerySelector("p.t-small.muted")!.TextContent);
    }

    [Fact]
    public async Task The_rule_radios_mark_the_current_rule()
    {
        var root = await RenderEditor(TwoRows());

        var row = root.QuerySelectorAll("li.steps-editor__row")[1];
        Assert.NotNull(row.QuerySelector("input[type=radio][value=Fixed][checked]"));
        Assert.Null(row.QuerySelector("input[type=radio][value=None][checked]"));
        Assert.Equal("8 min", row.QuerySelector("summary .rule")!.TextContent.Trim());
        Assert.Equal("Step 2 timer: 8 min", row.QuerySelector("summary")!.GetAttribute("aria-label"));
        Assert.Equal("8", row.QuerySelector("input[name='Form.Steps[1].Minutes']")!.GetAttribute("value"));
        Assert.Equal("An 8 min timer starts when the cook reaches this step.", row.QuerySelector(".rule-picker__fixed .field__hint")!.TextContent.Trim());
    }

    [Fact]
    public async Task A_method_error_shows_at_the_top()
    {
        var root = await RenderEditor(TwoRows(), "Step 2: give the timer 1 to 1440 minutes.");

        var alert = root.QuerySelector("#steps-editor > .alert.alert--error")!;
        Assert.Equal("Step 2: give the timer 1 to 1440 minutes.", alert.TextContent.Trim());
    }
    private static RecipeStep Step(string text, StepTimingKind kind = StepTimingKind.None, int minutes = 0,
        RoastStage stage = RoastStage.Unspecified) =>
        new() { Text = text, Timing = new StepTiming { Kind = kind, Minutes = minutes, RoastStage = stage } };

    // SCREENS-SPEC's bolognese: 9 steps, fixed 8/8/45/10 on steps 3/4/6/7.
    private static List<RecipeStep> Bolognese() =>
    [
        Step("Dice the onion, carrot and celery."), Step("Heat the oil in a heavy pot."),
        Step("Soften the vegetables.", StepTimingKind.Fixed, 8), Step("Brown the mince.", StepTimingKind.Fixed, 8),
        Step("Add the tomatoes and stock."), Step("Simmer, lid ajar.", StepTimingKind.Fixed, 45),
        Step("Cook the spaghetti.", StepTimingKind.Fixed, 10), Step("Drain and toss with the sauce."), Step("Serve with parmesan."),
    ];

    private static RoastProfile RibEyeProfile() => new()
    {
        Id = "rib-eye", Name = "Beef, rolled rib eye", OvenC = 180, BenchMinutes = 60, InitialMinutes = 20, InitialNote = "220°C to brown",
        RestMinutes = 20,
        Timings = { new RoastTiming { Doneness = Doneness.MediumRare, MinutesPerKg = 22, TargetCoreC = 54 } },
    };

    private static List<RecipeStep> RibEye() =>
    [
        Step("Take the beef out of the fridge.", StepTimingKind.RoastGuide, stage: RoastStage.Bench),
        Step("Heat the oven to 220 °C."), Step("Rub the beef with oil."),
        Step("Roast at 220 °C, then turn the oven down to 180 °C.", StepTimingKind.RoastGuide, stage: RoastStage.Oven),
        Step("Cut the potatoes and roast them beside the beef.", StepTimingKind.Fixed, 50),
        Step("Rest the beef, loosely covered with foil.", StepTimingKind.RoastGuide, stage: RoastStage.Rest),
        Step("Carve and serve with the potatoes."),
    ];

    private static Task<AngleSharp.Dom.IElement> RenderMethod(IReadOnlyList<RecipeStep> steps, RoastProfile? profile = null, bool hasGuide = false) =>
        UiRenderer.RenderAsync<MethodList>(new Dictionary<string, object?> { ["Steps"] = steps, ["Profile"] = profile, ["HasGuide"] = hasGuide });

    [Fact]
    public async Task The_method_shows_rule_pills_and_a_step_count()
    {
        var root = await RenderMethod(Bolognese());

        Assert.Equal("Method", root.QuerySelector("h2")!.TextContent.Trim());
        Assert.Equal("9 steps", root.QuerySelector(".t-small.muted.only-phone")!.TextContent.Trim());
        Assert.Equal("9 steps · timers start in cook mode", root.QuerySelector(".t-small.muted.only-desktop")!.TextContent.Trim());
        var steps = root.QuerySelectorAll("ol.method > li.method__step");
        Assert.Equal(9, steps.Length);
        Assert.Equal("6", root.QuerySelector("ol.method > li.method__step:nth-child(6) .method__num")!.TextContent.Trim());
        Assert.Equal("45 min", root.QuerySelector("ol.method > li.method__step:nth-child(6) .rule")!.TextContent.Trim());
        Assert.Null(root.QuerySelector("ol.method > li.method__step:nth-child(1) .rule"));
        Assert.Contains("Simmer, lid ajar.", steps[5].TextContent);
    }

    [Fact]
    public async Task One_step_is_one_step_and_none_says_so()
    {
        var one = await RenderMethod([Step("Bake.")]);
        Assert.Equal("1 step", one.QuerySelector(".t-small.muted.only-phone")!.TextContent.Trim());

        var none = await RenderMethod([]);
        Assert.Equal("No method written down.", none.QuerySelector("p.muted")!.TextContent.Trim());
        Assert.Null(none.QuerySelector("ol"));
    }

    [Fact]
    public async Task Roast_guide_pills_name_their_stage()
    {
        var root = await RenderMethod(RibEye(), RibEyeProfile(), hasGuide: true);

        Assert.Equal("Roast guide · bench 60 min", root.QuerySelector("li.method__step:nth-child(1) .rule")!.TextContent.Trim());
        Assert.Equal("Roast guide", root.QuerySelector("li.method__step:nth-child(4) .rule")!.TextContent.Trim());
        Assert.Equal("50 min", root.QuerySelector("li.method__step:nth-child(5) .rule")!.TextContent.Trim());
        Assert.Equal("Roast guide · rest 20 min", root.QuerySelector("li.method__step:nth-child(6) .rule")!.TextContent.Trim());
        Assert.Empty(root.QuerySelectorAll(".rule--muted"));
    }

    [Fact]
    public async Task A_missing_guide_is_muted()
    {
        var root = await RenderMethod(RibEye(), profile: null, hasGuide: false);

        var pill = root.QuerySelector("li.method__step:nth-child(1) .rule.rule--muted")!;
        Assert.Equal("Roast guide (none chosen)", pill.TextContent.Trim());
        Assert.Null(root.QuerySelector("li.method__step:nth-child(5) .rule--muted"));
    }

    [Fact]
    public async Task The_roast_guide_card_shows_its_three_stages()
    {
        var root = await UiRenderer.RenderAsync<RoastGuideCard>(new Dictionary<string, object?>
        {
            ["Profile"] = RibEyeProfile(), ["EditHref"] = "/mise/recipes/roast/edit",
        });

        var card = root.QuerySelector("section.card.card--plain")!;
        Assert.Equal("Roast guide", card.QuerySelector(".t-small.muted")!.TextContent.Trim());
        Assert.Equal("Beef, rolled rib eye", card.QuerySelector("h2")!.TextContent.Trim());
        Assert.Equal("Change", card.QuerySelector("a[href='/mise/recipes/roast/edit']")!.TextContent.Trim());
        Assert.Equal(3, card.QuerySelectorAll(".roast-guide__stats .stat").Length);
        Assert.Equal(["Start", "220 °C", "for 20 min"], Parts(card, 0));
        Assert.Equal(["Then", "180 °C", "22 min per kg"], Parts(card, 1));
        Assert.Equal(["Rest", "20 min", "loosely covered"], Parts(card, 2));
        Assert.Equal("Times depend on the weight you enter when you start.", root.QuerySelector(".alert.alert--info")!.TextContent.Trim());
    }

    [Fact]
    public async Task A_guide_without_a_first_stage_has_two_stats_and_no_change_link_for_children()
    {
        var profile = RibEyeProfile();
        profile.InitialMinutes = 0;
        profile.InitialNote = "";
        var root = await UiRenderer.RenderAsync<RoastGuideCard>(new Dictionary<string, object?> { ["Profile"] = profile });

        var card = root.QuerySelector("section.card")!;
        Assert.Equal(2, card.QuerySelectorAll(".roast-guide__stats .stat").Length);
        Assert.Equal(["Then", "180 °C", "22 min per kg"], Parts(card, 0));
        Assert.Null(card.QuerySelector("a"));
    }

    private static string[] Parts(AngleSharp.Dom.IElement card, int stat) =>
        card.QuerySelectorAll(".roast-guide__stats .stat")[stat].Children.Select(c => c.TextContent.Trim()).ToArray();

    [Fact]
    public async Task Add_to_plan_offers_this_weeks_days_and_dinner()
    {
        var today = new DateOnly(2026, 12, 25); // a Friday: the week runs Sat 19 – Fri 25
        var root = await UiRenderer.RenderAsync<AddToPlanCard>(new Dictionary<string, object?>
        {
            ["RecipeId"] = "bolognese", ["RecipeTitle"] = "Spaghetti bolognese", ["Today"] = today,
        });

        var form = root.QuerySelector("form[method=get][action='/mise/plan/2026-12-19/add']")!;
        Assert.Equal("Add to plan", root.QuerySelector("h2")!.TextContent.Trim());
        Assert.Equal("recipe", form.QuerySelector("input[type=hidden][name=kind]")!.GetAttribute("value"));
        Assert.Equal("r:bolognese", form.QuerySelector("input[type=hidden][name=pick]")!.GetAttribute("value"));
        Assert.Equal("Spaghetti bolognese", form.QuerySelector("input[type=hidden][name=q]")!.GetAttribute("value"));

        var days = form.QuerySelectorAll("select[name=date] option");
        Assert.Equal(["Sat 19", "Sun 20", "Mon 21", "Tue 22", "Wed 23", "Thu 24", "Fri 25"], days.Select(o => o.TextContent.Trim()));
        Assert.Equal("2026-12-19", days[0].GetAttribute("value"));
        Assert.Equal("2026-12-25", form.QuerySelector("select[name=date] option[selected]")!.GetAttribute("value"));

        var meals = form.QuerySelectorAll("select[name=slot] option");
        Assert.Equal(["Breakfast", "Lunch", "Snacks", "Dinner", "Supper"], meals.Select(o => o.TextContent.Trim()));
        Assert.Equal("3", form.QuerySelector("select[name=slot] option[selected]")!.GetAttribute("value"));
        Assert.Equal("Plan it", form.QuerySelector("button[type=submit]")!.TextContent.Trim());
        Assert.Equal("/mise/plan/2026-12-25/add?kind=recipe&pick=r%3Abolognese&q=Spaghetti%20bolognese", AddToPlanCard.Href("bolognese", "Spaghetti bolognese", today));
    }

    [Fact]
    public async Task A_step_shows_what_it_cooks_in()
    {
        var root = await RenderMethod(
        [
            new RecipeStep { Text = "Bake.", Timing = new StepTiming { Kind = StepTimingKind.Fixed, Minutes = 25 }, Appliance = Appliance.Oven, Celsius = 200 },
            new RecipeStep { Text = "Crisp.", Appliance = Appliance.AirFryer },
            new RecipeStep { Text = "Serve." },
        ]);

        Assert.Equal("25 min", root.QuerySelector("li.method__step:nth-child(1) .rule:not(.rule--heat)")!.TextContent.Trim());
        Assert.Equal("Oven 200 °C", root.QuerySelector("li.method__step:nth-child(1) .rule--heat")!.TextContent.Trim());
        Assert.Equal("Air fryer", root.QuerySelector("li.method__step:nth-child(2) .rule--heat")!.TextContent.Trim());
        Assert.Null(root.QuerySelector("li.method__step:nth-child(3) .rule"));
    }

    [Fact]
    public async Task Each_row_posts_what_it_cooks_in()
    {
        var form = TwoRows();
        form.Steps[1].Appliance = Appliance.Oven;
        form.Steps[1].Celsius = 200;
        var root = await RenderEditor(form);

        var first = root.QuerySelectorAll("input[name='Form.Steps[0].Appliance']");
        Assert.Equal(["Unspecified", "Oven", "AirFryer"], first.Select(i => i.GetAttribute("value")));
        Assert.True(first[0].HasAttribute("checked"));
        Assert.True(root.QuerySelector("input[name='Form.Steps[1].Appliance'][value=Oven]")!.HasAttribute("checked"));
        var celsius = root.QuerySelector("input#step-2-celsius")!;
        Assert.Equal("Form.Steps[1].Celsius", celsius.GetAttribute("name"));
        Assert.Equal("200", celsius.GetAttribute("value"));
        Assert.Equal("", root.QuerySelector("input#step-1-celsius")!.GetAttribute("value") ?? "");
        Assert.Equal("Oven 200 °C", root.QuerySelector("li.steps-editor__row:nth-child(2) summary .rule--heat")!.TextContent.Trim());
        Assert.Null(root.QuerySelector("li.steps-editor__row:nth-child(1) summary .rule--heat"));
        Assert.Equal("Step 2 timer: 8 min, cooks in the oven at 200 °C",
            root.QuerySelector("li.steps-editor__row:nth-child(2) summary")!.GetAttribute("aria-label"));
    }

    [Fact]
    public async Task The_editor_offers_the_ingredients_with_an_amount_to_put_in_a_step()
    {
        var form = TwoRows();
        form.IngredientsText = "100 g butter\n20 g butter, melted\n500 g flour (4 cups)\nsalt";
        form.AmountStep = 2;

        var root = await RenderEditor(form);

        Assert.Equal(["", "butter", "butter, melted", "flour"], root.QuerySelectorAll("#steps-editor #amount-of option").Select(o => o.GetAttribute("value")));
        Assert.Equal("2", root.QuerySelector("#amount-step option[selected]")!.GetAttribute("value"));
        var add = root.QuerySelector("#step-amounts-add")!;
        Assert.Equal(("submit", "Form.Command", "amount"), (add.GetAttribute("type"), add.GetAttribute("name"), add.GetAttribute("value")));
    }

    [Fact]
    public async Task With_no_ingredients_yet_the_editor_says_to_write_them_first()
    {
        var root = await RenderEditor(TwoRows());

        Assert.Null(root.QuerySelector("#amount-of"));
        Assert.Contains("Write the ingredients first", root.QuerySelector("#step-amounts")!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Other_servings_change_the_ingredients_and_the_amounts_in_the_steps()
    {
        var recipe = new Recipe { Title = "Loaf", Servings = 2 };
        recipe.Ingredients.AddRange(Mise.Server.Recipes.IngredientParser.ParseLines(["1.5 g dry yeast (½ tsp)"]));
        recipe.Method.Add(new RecipeStep { Text = "Dissolve the {yeast}." });

        var root = await UiRenderer.RenderAsync<Mise.Server.Web.Components.Partials.ScaledRecipe>(new Dictionary<string, object?> { ["Recipe"] = recipe, ["Factor"] = 2d });

        Assert.Equal("3 g · 1 tsp", root.QuerySelector(".ing__qty")!.TextContent);
        Assert.Equal("· 1 tsp", root.QuerySelector(".ing__second")!.TextContent);
        var method = root.QuerySelector("#method")!;
        Assert.Equal("true", method.GetAttribute("hx-swap-oob"));
        Assert.Contains("Dissolve the 3 g (1 tsp) yeast.", method.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_preview_shows_a_second_amount_in_a_column_of_its_own_only_when_there_is_one()
    {
        async Task<string[]> Heads(params string[] lines) => [.. (await UiRenderer.RenderAsync<Mise.Server.Web.Components.Partials.IngredientPreview>(new Dictionary<string, object?>
            { ["Ingredients"] = Mise.Server.Recipes.IngredientParser.ParseLines(lines) })).QuerySelectorAll("thead th").Select(h => h.TextContent)];

        Assert.Equal(["Qty", "Unit", "Also", "Ingredient", "Note"], await Heads("500 g flour (4 cups)", "2 eggs"));
        Assert.Equal(["Qty", "Unit", "Ingredient", "Note"], await Heads("2 eggs"));
    }
}
