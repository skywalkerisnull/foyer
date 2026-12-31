using AngleSharp.Dom;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Recipes;
using Mise.Server.Web;
using Mise.Server.Web.Components.Cooking.Session;
using Mise.Server.Web.Components.Plan;
using Mise.Server.Web.Components.Ui;
using static Mise.UnitTests.Web.PlanSamples;

namespace Mise.UnitTests.Ui;

/// <summary>A pizza meal (ADR-0016) on the plan, the day sheet, the add sheet and the shopping list, and a dough in the editor.</summary>
public class PizzaComponentTests
{
    private static readonly DateOnly Saturday = new(2026, 12, 19);

    private static string Text(IElement? e) => string.Join(" ", (e?.TextContent ?? "").Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Six made, four that night, and whatever's said for later.</summary>
    private static MealEntry Pizzas(int later = 0)
    {
        var entry = Entry("pie", "2026-12-19", "Pizza", MealKind.Recipe);
        entry.RecipeId = "r-dough";
        entry.Pizza = new MealPizza
        {
            SizeMm = 300, SizeShown = "30 cm (12\")", DoughTitle = "Slow dough", DoughMeasured = true, Made = 6, EatenTonight = 4, PlannedLater = later, Spare = Math.Max(0, 2 - later), Short = Math.Max(0, later - 2),
            Pizzas =
            {
                new Pizza { Name = "Margherita", Count = 4, WrittenMm = 300, Left = 4, Toppings = { IngredientParser.Parse("100 g mozzarella") } },
                new Pizza { Name = "Ham", Count = 2, WrittenMm = 300, Left = 2 - Math.Min(2, later), Toppings = { IngredientParser.Parse("60 g ham") } },
            },
        };
        if (later > 0) entry.Leftovers.Add(new LeftoversUse { EntryId = "left", Date = "2026-12-22", Pizzas = { new LeftoverPizza { Name = "Ham", Count = later } } });
        return entry;
    }

    private static Task<IElement> SectionAsync(MealEntry entry, bool canPlan = true) =>
        UiRenderer.RenderAsync<PizzaSection>(new Dictionary<string, object?> { ["Entry"] = entry, ["Date"] = Saturday, ["CanPlan"] = canPlan });

    [Fact]
    public async Task The_day_sheet_says_whats_made_and_offers_what_is_left()
    {
        var section = await SectionAsync(Pizzas());
        Assert.Contains("Margherita × 4", Text(section.QuerySelector(".pizza-list")), StringComparison.Ordinal);
        Assert.Contains("6 pizzas, 30 cm (12\"): 4 that night, 2 left over, not planned yet. Dough: Slow dough.", Text(section), StringComparison.Ordinal);
        Assert.Equal("Plan the other 2", Text(section.QuerySelector("summary")));
        Assert.Equal("/mise/plan/entries/pie/pizza-later", section.QuerySelector("form")!.GetAttribute("action"));
        Assert.Equal(["2026-12-20", "2026-12-21"], section.QuerySelectorAll("select[name=on] option").Take(2).Select(o => o.GetAttribute("value")));
        Assert.Equal(["Any of them", "Margherita (4 left)", "Ham (2 left)"], section.QuerySelectorAll("select[name=which] option").Select(Text));
        Assert.Equal("2", section.QuerySelector("input[name=count]")!.GetAttribute("max"));

        // Once they're all spoken for there's nothing to offer; a child sees them and changes nothing.
        Assert.Null((await SectionAsync(Pizzas(2))).QuerySelector("form"));
        Assert.Null((await SectionAsync(Pizzas(), canPlan: false)).QuerySelector("form, a"));
    }

    [Fact]
    public async Task Its_with_the_days_other_meals_and_can_be_voted_on()
    {
        var week = new Week { WeekStart = WeekStart };
        var maybe = Pizzas();
        (maybe.Id, maybe.Slot, maybe.Status) = ("maybe", MealSlot.Lunch, MealEntryStatus.Candidate);
        week.Entries.Add([Pizzas(), maybe]);
        var plan = PlanView.Build(week, null, Saturday, canPlan: true, [], null);
        var panel = await UiRenderer.RenderAsync<DayPanel>(new Dictionary<string, object?> { ["Model"] = DayPanelModel.From(plan, Saturday, new Dictionary<string, string>()), ["Open"] = true });
        Assert.NotNull(panel.QuerySelector(".planned .pizza-section a[href='/mise/plan/2026-12-19/pizza?entry=pie']"));
        Assert.Contains("Margherita × 4, Ham × 2", Text(panel.QuerySelector(".candidate")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Topping_them_shows_what_each_one_has()
    {
        var plan = new CookPlan { Pizzas = { new CookPlanPizza { Name = "Ham", Count = 2, Each = { IngredientParser.Parse("60 g ham") } } } };
        var step = new CookStep { Number = 3, PizzaStep = PizzaStep.Top };
        var shown = await UiRenderer.RenderAsync<CookPizzas>(new Dictionary<string, object?> { ["Plan"] = plan, ["Step"] = step });
        Assert.Contains("Ham × 260 gham", Text(shown.QuerySelector(".cook-pizza")), StringComparison.Ordinal);
        step.PizzaStep = PizzaStep.Unspecified;
        Assert.Empty((await UiRenderer.RenderAsync<CookPizzas>(new Dictionary<string, object?> { ["Plan"] = plan, ["Step"] = step })).Children);
    }

    [Fact]
    public async Task Too_many_planned_for_later_is_said_plainly() =>
        Assert.Contains("That's 1 more than you're making: 4 that night and 3 for later, from 6.", Text((await SectionAsync(Pizzas(3))).QuerySelector(".alert")), StringComparison.Ordinal);

    [Fact]
    public void The_plan_names_the_pizzas_and_counts_leftovers_in_them()
    {
        Assert.Equal("Margherita × 4, Ham × 2", MealText.Detail(Pizzas()));
        Assert.Equal(("Pizza", IconName.PizzaOven, KindTone.Recipe, "Dough"), (MealText.Word(Pizzas()), MealText.Icon(Pizzas()), MealText.Tone(Pizzas()), MealText.RecipeWord(Pizzas())));
        var left = Entry("left", "2026-12-22", "Pizza leftovers", MealKind.Leftovers);
        left.LeftoversSourceDate = "2026-12-19";
        left.LeftoverPizzas.Add(new LeftoverPizza { Name = "Ham", Count = 2 });
        Assert.Equal("Leftovers from Saturday · 2 pizzas, reheated · Ham × 2", MealText.Detail(left));
    }

    [Fact]
    public void The_add_sheet_offers_a_pizza_meals_leftovers_only_while_there_are_some()
    {
        var (usable, _) = AddMealChoices.Leftovers(new(2026, 12, 21), [Pizzas()], 5, 3);
        Assert.Contains("2 pizzas left over", Assert.Single(usable).Sub, StringComparison.Ordinal);
        var (none, unusable) = AddMealChoices.Leftovers(new(2026, 12, 21), [Pizzas(2)], 5, 3);
        Assert.Empty(none);
        Assert.Contains("none left over that aren't planned", Assert.Single(unusable).Sub, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pizza_is_beside_the_other_kinds_once_a_recipe_is_a_dough(bool dough)
    {
        var model = new AddMealModel("2026-12-19", Saturday, MealSlot.Dinner, MealKind.Recipe, null, null, [], [], null, null, null, null) { HasDough = dough };
        var picker = await UiRenderer.RenderAsync<KindPicker>(new Dictionary<string, object?> { ["Model"] = model });
        var link = picker.QuerySelector("a[href*='/pizza?']");
        Assert.Equal(dough ? "/mise/plan/2026-12-19/pizza?slot=3&date=2026-12-19" : null, link?.GetAttribute("href"));
        Assert.Equal(!dough, Text(picker).Contains("under Advanced, say how many bases it makes", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_pizza_nights_on_one_dough_are_shopped_for_as_themselves()
    {
        var other = Pizzas();
        (other.Id, other.Date) = ("pie2", "2026-12-23");
        var left = Entry("left", "2026-12-21", "Pizza leftovers", MealKind.Leftovers);
        left.LeftoversOfEntryId = "pie";
        var dishes = ShoppingDish.From([new ShoppingMeal { Entry = Pizzas(), ServingsToBuy = 4 }, new ShoppingMeal { Entry = left }, new ShoppingMeal { Entry = other, ServingsToBuy = 4 }]);
        Assert.Equal(["pie,left", "pie2"], dishes.Select(d => string.Join(",", d.EntryIds)));
        // Serves and freezer extra aren't what it goes by.
        Assert.Empty(dishes[0].ToCook);
        Assert.Equal("Margherita × 4, Ham × 2 · 4 that night, 2 left over, not planned yet", ShoppingMealText.Feeds(Pizzas(), []));
        Assert.Equal("2 pizzas reheated Tue", ShoppingMealText.Leftovers(Pizzas(2)));
    }

    [Fact]
    public void What_bases_a_dough_makes_is_edited_in_the_homes_measure_and_kept_when_it_isnt_touched()
    {
        var dough = new Recipe { Title = "Dough", Servings = 4, Bases = 3, BaseMm = 230 };
        var form = RecipeForm.From(dough, inches: true);
        Assert.Equal((3, "9"), (form.Bases, form.BaseSize));
        Assert.Contains("Makes 3 pizza bases", form.AdvancedText([]), StringComparison.Ordinal);
        Assert.Equal(230, form.ToRecipe("", [], inches: true, usualMm: 300).BaseMm);
        form.BaseSize = "12";
        Assert.Equal(300, form.ToRecipe("", [], inches: true, usualMm: 300).BaseMm);
        (form.Bases, form.BaseSize) = (null, "");
        var plain = form.ToRecipe("", [], inches: true, usualMm: 300);
        Assert.Equal((0, 0), (plain.Bases, plain.BaseMm));
        Assert.Equal("Makes 6 pizza bases of 23 cm (9\")", PizzaText.Bases(dough, 2, inches: false));
        Assert.Null(PizzaText.Bases(plain, 1, inches: false));
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 6)]
    [InlineData(0.5, 2)]
    [InlineData(0.1, 1)]
    public async Task A_doughs_page_says_one_number_of_bases_in_its_line_and_its_steps(double factor, int many)
    {
        var dough = new Recipe { Title = "Dough", Servings = 4, Bases = 3, BaseMm = 230, Method = { new RecipeStep { Text = "Divide into {count} equal pieces." } } };
        var page = Text((await UiRenderer.RenderAsync<Mise.Server.Web.Components.Partials.ScaledRecipe>(new Dictionary<string, object?> { ["Recipe"] = dough, ["Factor"] = factor })));
        Assert.Contains($"Makes {many} pizza base", page, StringComparison.Ordinal);
        Assert.Contains($"Divide into {many} equal pieces.", page, StringComparison.Ordinal);
    }
}
