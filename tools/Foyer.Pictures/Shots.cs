using Microsoft.Playwright;

namespace Foyer.Pictures;

/// <param name="Name">The file's, without its ending.</param>
/// <param name="Path">The page, where {cook}, {thing} and the like stand for ids only known once there's something there.</param>
/// <param name="Says">What it's a picture of, as the README says it to someone who can't see it.</param>
/// <param name="Pizza">Taken last, once there's a pizza meal as well (<see cref="Pizzas"/>).</param>
/// <param name="Look">What's scrolled to the top first; none, the page's own top.</param>
internal sealed record Shot(string Name, string Path, string Says, bool Phone = true, bool Dark = false, string? Look = null, int Above = 96, string Who = "Alex", int Tall = 0, Func<IPage, Task>? First = null, bool Pizza = false)
{
    public ViewportSize Size => Phone ? new() { Width = 390, Height = Tall > 0 ? Tall : 844 } : new() { Width = 1280, Height = Tall > 0 ? Tall : 860 };
}

internal static class Shots
{
    public static readonly Shot[] All =
    [
        new("home-desktop", "", "Home on a computer: a card for each part, and what needs a look", Phone: false),
        new("home-phone", "", "Home on a phone, in the dark", Dark: true),
        new("calendar-desktop", "calendar?view=month", "The month: people's calendars beside dinners, bills and jobs", Phone: false),
        new("weather-phone", "weather", "The weather where home is, for the days ahead"),
        new("notifications-phone", "notifications", "Choosing what to be told about", Dark: true, Look: "section:has(h2:text-is('Mise'))"),
        new("lumen-phone", "lumen/{lumen}", "Asking Lumen what's for dinner, with a change it has drafted waiting for a yes"),
        new("mise-plan-desktop", "mise/plan", "The week's meals, with votes on Saturday's dinner", Phone: false, Tall: 1010),
        new("mise-cook-phone", "mise/cook/sessions/{cook}", "Cooking a meal of three dishes with two people, and timers running", Dark: true),
        new("mise-shopping-phone", "mise/shopping", "The shopping list, made from the plan", Look: "#shopping-items", First: p => PressAsync(p, "Have (the rest|them all)", ".shopping-check--done")),
        new("mise-recipe-desktop", "mise/recipes/{recipe}", "A recipe, with its timed steps", Phone: false, Dark: true),
        new("mise-pizza-search-phone", "mise/plan/{pizzaDay}/add?date={pizzaDay}&slot=3&q=pizza", "Searching for pizza: the meal first, then the recipes that are only part of it", Pizza: true),
        new("mise-pizza-choose-phone", "mise/plan/{pizzaDay}/meal/{pizza}?date={pizzaDay}&slot=3", "Six small pizzas, each with its own sauce and toppings, and the day to start the dough", Look: ".pizza-kinds", Pizza: true),
        new("mise-pizza-top-phone", "mise/cook/sessions/{pizzaCook}?step={pizzaTop}", "Topping them: what goes on each pizza before the oven", Pizza: true, Look: ".cook-pizzas"),
        new("mise-pizza-garnish-phone", "mise/cook/sessions/{pizzaCook}?step={pizzaGarnish}", "Out of the oven: the basil and pesto that go on last", Pizza: true),
        new("prospera-overview-desktop", "prospera/overview", "What there is, and where the month is up to", Phone: false, Dark: true),
        new("prospera-budget-phone", "prospera/week", "This week's budget, envelope by envelope"),
        new("prospera-flow-desktop", "prospera/flow", "Where the money came from and went", Phone: false),
        new("prospera-forecast-desktop", "prospera/forecast?show=cash", "The year ahead: what there might be at hand, with the likely range round it", Phone: false, Tall: 580, Look: "h2:has-text('Money at hand'), h3:has-text('Money at hand')", Above: 84),
        new("feeding-today-phone", "feeding/today", "Pip's day so far", Dark: true),
        new("feeding-timeline-phone", "feeding/timeline", "Feeds, sleeps, nappies and first foods, as they happened"),
        new("feeding-growth-desktop", "feeding/charts/growth", "Weight, length and head against the growth curves", Phone: false),
        new("potager-garden-desktop", "potager/garden", "The garden, drawn to scale, with what's in each bed", Phone: false),
        new("potager-jobs-phone", "potager/jobs", "What the garden wants doing today"),
        new("potager-plants-phone", "potager/plants", "What to sow this month, with a reason for each", Dark: true),
        new("tablinum-thing-desktop", "tablinum/things/{thing}", "A dishwasher: its manual, receipt and warranty, and what it needs doing", Phone: false),
        new("tablinum-upkeep-phone", "tablinum/upkeep", "Jobs round the house, by when they're due", Dark: true),
    ];

    /// <summary>Presses what's named, and waits for what comes of it.</summary>
    private static async Task PressAsync(IPage page, string name, string then)
    {
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new(name) }).First.ClickAsync();
        await page.Locator(then).First.WaitForAsync();
        // As it is from then on, with the numbers round it.
        await page.ReloadAsync();
    }

    public static string FileOf(Shot shot) => shot.Name + ".webp";
}
