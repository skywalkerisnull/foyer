using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server;
using Mise.Server.Auth;
using Mise.Server.Plans;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.UnitTests.Web;

/// <summary>
/// The pizza pages (ADR-0016), served and posted as they are without script, with the API's answers made up. What the API does with
/// them is PizzaApiTests'.
/// </summary>
public sealed class PizzaPageTests : IAsyncLifetime
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private readonly Api api = new();
    private readonly Chosen chosen = new();
    private WebApplication app = null!;
    private HttpClient browser = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0").UseStaticWebAssets();
        builder.Logging.ClearProviders();
        builder.Services.AddRazorComponents();
        builder.Services.AddRouting().AddAuthentication();
        builder.Services.AddAuthorizationBuilder().AddPolicy(MisePolicies.Plan, p => p.RequireAssertion(_ => true)).AddPolicy(MisePolicies.Recipes, p => p.RequireAssertion(_ => true));
        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddSingleton<ISettings>(chosen);
        builder.Services.AddSingleton(Asking.Weeks());
        builder.Services.AddSingleton(new MiseApiClient(new HttpClient(api) { BaseAddress = new Uri("http://mise.test/") }));
        app = builder.Build();
        // As Foyer's own gate does.
        app.Use(async (http, next) =>
        {
            using var home = Foyer.CurrentHome.Be(Guid.NewGuid());
            await next(http);
        });
        app.Use(async (http, next) =>
        {
            http.User.AddIdentity(new Allowed(new HashSet<string> { MisePolicies.Plan }));
            try
            {
                await next(http);
            }
            catch (Exception e) when (!http.Response.HasStarted)
            {
                http.Response.StatusCode = 500;
                await http.Response.WriteAsync(e.ToString(), Ct);
            }
        });
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapRazorComponents<Shell>().AddAdditionalAssemblies(typeof(MiseSettings).Assembly);
        await app.StartAsync(Ct);
        browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        browser.Dispose();
        await app.DisposeAsync();
    }

    /// <summary>As much of a page round the pages as they need.</summary>
    private sealed class Shell : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<Router>(0);
            builder.AddComponentParameter(1, nameof(Router.AppAssembly), typeof(MiseSettings).Assembly);
            builder.AddComponentParameter(2, nameof(Router.Found), (RenderFragment<RouteData>)(data => b =>
            {
                b.OpenComponent<RouteView>(0);
                b.AddComponentParameter(1, nameof(RouteView.RouteData), data);
                b.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    /// <summary>The API's answers: two doughs unless there are none, a saved pizza, nobody in the household (so a meal is for 4), and whatever it's sent.</summary>
    private sealed class Api : HttpMessageHandler
    {
        public List<Recipe> Doughs { get; } = [Dough("quick", "Quick dough", false), Dough("slow", "Three-day dough", true)];
        public List<SavedPizza> Saved { get; } = [new() { Id = "s1", Name = "Margherita", WrittenMm = 300, Toppings = { IngredientParser.Parse("80 g tomato passata"), IngredientParser.Parse("100 g mozzarella") } }];
        public List<SavedMeal> Meals { get; } = [];
        public List<MealEntry> Planned { get; } = [];
        public string? Refuse { get; set; }

        private static Recipe Dough(string id, string title, bool waits)
        {
            var dough = new Recipe { Id = id, Title = title, Bases = 4, BaseMm = 300, Servings = 4 };
            if (waits) dough.Method.Add(new RecipeStep { Text = "Chill.", Timing = new StepTiming { Kind = StepTimingKind.LongWait, WaitMinutes = 4320, WaitPlace = WaitPlace.Fridge } });
            return dough;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/mise/v1/", "", StringComparison.Ordinal);
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            T Read<T>() where T : IMessage<T>, new() => new MessageParser<T>(() => new T()).ParseJson(body);
            return (request.Method.Method, path) switch
            {
                ("GET", "recipes") => Ok(new ListRecipesResponse { Recipes = { Doughs } }),
                ("GET", "saved-meals") => Ok(new ListSavedMealsResponse { SavedMeals = { Meals } }),
                ("GET", "saved-pizzas") => Ok(new ListSavedPizzasResponse { SavedPizzas = { Saved } }),
                ("POST", "saved-pizzas") => Ok(Keep(Read<SavedPizza>())),
                ("GET", "starter-pizzas") => Ok(new ListStarterPizzasResponse { Starters = { StarterPizzas.All.Select(s => new StarterPizza { StarterId = s.Id, Pizza = s.Pizza }) } }),
                ("POST", "ingredients:parse") => Ok(new ParseIngredientsResponse { Ingredients = { IngredientParser.ParseLines(Read<ParseIngredientsRequest>().Lines) } }),
                ("GET", "people") => Ok(new Contracts.Household.V1.ListPeopleResponse()),
                ("GET", "meal-entries") => Ok(new ListMealEntriesResponse { Entries = { Planned } }),
                ("POST", "meal-entries") when Refuse is { } why && Planned.Count > 0 => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent($$"""{"code":9,"message":"{{why}}"}""", Encoding.UTF8, "application/json") },
                ("POST", "meal-entries") => Ok(Plan(Read<MealEntry>())),
                ("POST", _) when path.EndsWith(":pizza", StringComparison.Ordinal) => Ok(Change(Read<SetMealEntryPizzaRequest>())),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private SavedPizza Keep(SavedPizza pizza)
        {
            Saved.Add(pizza);
            return pizza;
        }

        private MealEntry Plan(MealEntry entry)
        {
            entry.Id = $"e{Planned.Count + 1}";
            entry.Servings = 4;
            if (entry.Pizza is { } pizza) Count(pizza, 0);
            Planned.Add(entry);
            return entry;
        }

        private MealEntry Change(SetMealEntryPizzaRequest request)
        {
            var entry = Planned[0];
            var later = entry.Pizza.PlannedLater;
            entry.Pizza = request.Pizza;
            if (request.RecipeId.Length > 0) entry.RecipeId = request.RecipeId;
            Count(entry.Pizza, later);
            return entry;
        }

        public static void Count(MealPizza pizza, int later)
        {
            pizza.Made = pizza.Pizzas.Sum(p => p.Count);
            pizza.EatenTonight = pizza.HasTonight ? pizza.Tonight : Math.Min(4, pizza.Made);
            pizza.PlannedLater = later;
            pizza.Spare = Math.Max(0, pizza.Made - pizza.EatenTonight - later);
            pizza.Short = Math.Max(0, pizza.EatenTonight + later - pizza.Made);
        }

        private static HttpResponseMessage Ok(IMessage message) => new(HttpStatusCode.OK) { Content = new StringContent(JsonFormatter.Default.Format(message), Encoding.UTF8, "application/json") };
    }

    private const string New = "/mise/plan/2026-12-19/pizza?date=2026-12-26&slot=3";
    private string? cookies;

    private async Task<IHtmlDocument> OpenAsync(string url)
    {
        using var response = await browser.GetAsync(url, Ct);
        return await PageAsync(response);
    }

    private async Task<IHtmlDocument> PageAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        if (response.Headers.TryGetValues("Set-Cookie", out var set)) cookies = string.Join("; ", set.Select(c => c.Split(';')[0]));
        return new HtmlParser().ParseDocument(text);
    }

    /// <summary>Presses a button of a page's form, with what's in its fields as a browser would send it; null presses Enter.</summary>
    private async Task<HttpResponseMessage> PressAsync(IHtmlDocument page, string url, string? button, params (string Name, string Value)[] typed)
    {
        var form = page.QuerySelector<IHtmlFormElement>("form")!;
        var fields = form.QuerySelectorAll("input[name], select[name], textarea[name]").Where(f => f is not IHtmlInputElement { Type: "checkbox", IsChecked: false })
            .Select(f => KeyValuePair.Create<string, string?>(f.GetAttribute("name")!, f switch { IHtmlSelectElement s => s.Value, IHtmlTextAreaElement t => t.Value, IHtmlInputElement i => i.Value, _ => "" })).ToList();
        foreach (var (name, value) in typed)
        {
            Assert.Contains(fields, f => f.Key == name);
            fields = [.. fields.Select(f => f.Key == name ? KeyValuePair.Create<string, string?>(name, value) : f)];
        }

        if (button is not null)
        {
            var pressed = form.QuerySelectorAll("button").Last(b => (b.GetAttribute("aria-label") ?? b.TextContent).Trim() == button);
            if (pressed.GetAttribute("name") is { } name) fields.Add(KeyValuePair.Create<string, string?>(name, pressed.GetAttribute("value")!));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        if (cookies is not null) request.Headers.Add("Cookie", cookies);
        return await browser.SendAsync(request, Ct);
    }

    private async Task<IHtmlDocument> AgainAsync(IHtmlDocument page, string url, string button, params (string Name, string Value)[] typed)
    {
        using var response = await PressAsync(page, url, button, typed);
        return await PageAsync(response);
    }

    private static string Text(IElement? e) => string.Join(" ", (e?.TextContent ?? "").Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

    private static string? Value(IHtmlDocument page, string id) => page.GetElementById(id) switch { IHtmlInputElement i => i.Value, IHtmlSelectElement s => s.Value, IHtmlTextAreaElement t => t.Value, _ => null };

    [Fact]
    public async Task Six_pizzas_with_two_for_tuesday_are_planned_from_one_page_without_script()
    {
        var page = await OpenAsync(New);
        Assert.Equal(("4", "30"), (Value(page, "pizza-total"), Value(page, "pizza-size")));
        Assert.Equal("0 of 4 chosen", Text(page.GetElementById("pizza-chosen")));
        Assert.Contains("Makes 4 bases of 30 cm.", Text(page.GetElementById("pizza-dough-hint")), StringComparison.Ordinal);

        // A saved one in a press, and one written here.
        page = await AgainAsync(page, New, "Add Margherita", ("Form.Total", "6"), ("Form.DoughId", "slow"));
        Assert.Equal("1 of 6 chosen", Text(page.GetElementById("pizza-chosen")));
        Assert.Contains("Waits 3 days in the fridge", Text(page.GetElementById("pizza-dough-hint")), StringComparison.Ordinal);
        page = await AgainAsync(page, New, "Add another kind", ("Form.Kinds[0].Count", "4"));
        Assert.Equal("80 g tomato passata\n100 g mozzarella", Value(page, "pizza-0-toppings"));
        page = await AgainAsync(page, New, "Plan some for another day", ("Form.Kinds[1].Name", "Ham"), ("Form.Kinds[1].Toppings", "60 g ham, torn"), ("Form.Kinds[1].Count", "2"));
        Assert.Equal("All 6 chosen", Text(page.GetElementById("pizza-chosen")));
        Assert.Equal(("2026-12-27", "2"), (Value(page, "later-0-date"), Value(page, "later-0-count")));

        using var saved = await PressAsync(page, New, null, ("Form.Later[0].Date", "2026-12-29"), ("Form.Later[0].Which", "Ham"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.EndsWith("/mise/plan/2026-12-26", saved.Headers.Location!.ToString(), StringComparison.Ordinal);

        var meal = api.Planned[0];
        Assert.Equal(("slow", "2026-12-26", MealSlot.Dinner, MealEntryStatus.Planned, 300, false), (meal.RecipeId, meal.Date, meal.Slot, meal.Status, meal.Pizza.SizeMm, meal.Pizza.HasTonight));
        Assert.Equal(["Margherita 4 tomato passata, mozzarella", "Ham 2 ham"], meal.Pizza.Pizzas.Select(p => $"{p.Name} {p.Count} {string.Join(", ", p.Toppings.Select(t => t.Name))}"));
        var later = api.Planned[1];
        Assert.Equal((MealKind.Leftovers, "e1", "2026-12-29"), (later.Kind, later.LeftoversOfEntryId, later.Date));
        Assert.Equal(new LeftoverPizza { Name = "Ham", Count = 2 }, Assert.Single(later.LeftoverPizzas));
    }

    [Fact]
    public async Task Fewer_chosen_than_asked_for_is_said_and_made_right_in_a_press()
    {
        var page = await AgainAsync(await OpenAsync(New), New, "Add Margherita");
        page = await AgainAsync(page, New, "Plan pizza", ("Form.Kinds[0].Count", "3"));
        Assert.Contains("3 of 4 chosen. Choose 1 more, or make 3.", Text(page.QuerySelector(".alert")), StringComparison.Ordinal);
        Assert.Empty(api.Planned);
        page = await AgainAsync(page, New, "Make 3");
        Assert.Equal("All 3 chosen", Text(page.GetElementById("pizza-chosen")));
        using var vote = await PressAsync(page, New, "Add as an option to vote on");
        Assert.Equal(HttpStatusCode.Redirect, vote.StatusCode);
        Assert.Equal(MealEntryStatus.Candidate, Assert.Single(api.Planned).Status);
    }

    [Fact]
    public async Task One_worth_keeping_is_saved_from_its_card_and_what_was_typed_stays()
    {
        var page = await AgainAsync(await OpenAsync(New), New, "Add a pizza");
        page = await AgainAsync(page, New, "Save this one", ("Form.Kinds[0].Name", "Potato"), ("Form.Kinds[0].Toppings", "150 g potato, thinly sliced"), ("Form.Size", "25"));
        Assert.Equal("Saved Potato.", Text(page.QuerySelector(".alert")));
        Assert.Equal("potato", Assert.Single(api.Saved.Single(s => s.Name == "Potato").Toppings).Name);
        Assert.Equal(("Potato", "25"), (Value(page, "pizza-0-name"), Value(page, "pizza-size")));
        Assert.Contains(page.QuerySelectorAll("button"), b => b.GetAttribute("aria-label") == "Add Potato");
        Assert.Contains(page.QuerySelectorAll("button"), b => Text(b) == "Change the saved one");
    }

    [Fact]
    public async Task A_day_that_cant_be_is_said_without_planning_the_pizza_twice()
    {
        api.Refuse = "Leftovers can be planned up to 5 days later.";
        var page = await AgainAsync(await OpenAsync(New), New, "Add Margherita", ("Form.Total", "5"));
        page = await AgainAsync(page, New, "Plan some for another day", ("Form.Kinds[0].Count", "5"));
        using var saved = await PressAsync(page, New, null);
        var to = Uri.UnescapeDataString(saved.Headers.Location!.ToString());
        Assert.Contains("entry=e1", to, StringComparison.Ordinal);
        Assert.Contains("The pizza is planned, but Sunday's leftovers aren't: Leftovers can be planned up to 5 days later.", to, StringComparison.Ordinal);
        Assert.Single(api.Planned);
    }

    [Fact]
    public async Task Making_fewer_than_are_planned_for_later_says_so_on_the_way_out()
    {
        api.Planned.Add(new MealEntry
        {
            Id = "e1", Date = "2026-12-26", Slot = MealSlot.Dinner, Kind = MealKind.Recipe, RecipeId = "slow", RecipeTitle = "Pizza", Servings = 4,
            Pizza = new MealPizza { SizeMm = 230, SizeShown = "23 cm (9\")", Pizzas = { new Pizza { Name = "Ham", Count = 6, WrittenMm = 300, Toppings = { IngredientParser.Parse("60 g ham") } } } },
            Leftovers = { new LeftoversUse { EntryId = "e2", Date = "2026-12-29", Pizzas = { new LeftoverPizza { Count = 2 } } } },
        });
        Api.Count(api.Planned[0].Pizza, 2);
        const string Change = "/mise/plan/2026-12-26/pizza?entry=e1";
        var page = await OpenAsync(Change);
        Assert.Equal(("6", "23", "slow"), (Value(page, "pizza-total"), Value(page, "pizza-size"), Value(page, "pizza-dough")));
        Assert.Contains("Tuesday: 2 pizzas, reheated", Text(page.GetElementById("pizza-shares")), StringComparison.Ordinal);

        using var saved = await PressAsync(page, Change, null, ("Form.Total", "4"), ("Form.Kinds[0].Count", "4"), ("Form.DoughId", "quick"));
        Assert.Equal(("quick", 230, 300), (api.Planned[0].RecipeId, api.Planned[0].Pizza.SizeMm, api.Planned[0].Pizza.Pizzas[0].WrittenMm));
        page = await OpenAsync(saved.Headers.Location!.PathAndQuery);
        Assert.Contains("That's 2 more than you're making: 4 that night and 2 for later, from 4.", Text(page.QuerySelector(".alert")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_home_with_no_dough_is_told_how_to_have_one()
    {
        api.Doughs.Clear();
        var page = await OpenAsync(New);
        Assert.Contains("under Advanced say how many pizzas it makes and how big", Text(page.QuerySelector(".mise, body")), StringComparison.Ordinal);
        Assert.Null(page.QuerySelector("form"));
    }

    [Fact]
    [Setting("mise.pizza_size")]
    [Setting("mise.pizza_count")]
    [Setting("mise.pizza_sizes_in")]
    public async Task A_new_night_starts_at_the_homes_own_size_and_number_in_its_own_measure()
    {
        chosen.With(MiseSettings.PizzaSize, 230).With(MiseSettings.PizzaCount, 3).With(MiseSettings.PizzaSizesIn, "inches");
        var page = await OpenAsync(New);
        Assert.Equal(("3", "9"), (Value(page, "pizza-total"), Value(page, "pizza-size")));
        Assert.Equal("That's 23 cm.", Text(page.GetElementById("pizza-size-hint")));
        page = await AgainAsync(await AgainAsync(page, New, "Add Margherita"), New, "Make 1");
        using var saved = await PressAsync(page, New, null);
        Assert.Equal(230, Assert.Single(api.Planned).Pizza.SizeMm);
    }

    [Fact]
    public async Task A_pizza_is_kept_with_its_meal_from_the_meals_own_choices()
    {
        api.Meals.Add(Meal("m1", "Pizza", new MealSeveral { Count = 4, Sized = true, SizeMm = 300, WrittenMm = 300 }, Part(MealPartKind.Base, true, "dough"), Part(MealPartKind.Topping, false, "100 g corn", "80 g mozzarella")));
        const string Add = "/mise/meals/m1/kinds/new";
        var page = await OpenAsync(Add);
        Assert.Equal("Add a pizza", Text(page.QuerySelector("h1")));
        // The base is the whole meal's, so it isn't asked about for one pizza.
        Assert.DoesNotContain("dough", Text(page.GetElementById("kind-form")), StringComparison.Ordinal);
        Tick(page, "corn");
        using var saved = await PressAsync(page, Add, "Save", ("Form.Kinds[0].Name", "Corn"));
        Assert.EndsWith("/mise/meals/m1/parts#kinds", saved.Headers.Location?.OriginalString, StringComparison.Ordinal);
        var kept = api.Saved[^1];
        Assert.Equal(("Corn", "", "corn"), (kept.Name, kept.SavedMealId, Assert.Single(kept.Toppings).Name));
    }

    [Fact]
    public async Task A_roasts_favourite_says_what_every_part_of_it_is()
    {
        api.Meals.Add(Meal("m2", "Roast", null, Part(MealPartKind.Main, true, "1 kg beef"), Part(MealPartKind.Sauce, false, "gravy", "horseradish")));
        const string Add = "/mise/meals/m2/kinds/new";
        var page = await OpenAsync(Add);
        Assert.Equal("Add a favourite", Text(page.QuerySelector("h1")));
        Assert.DoesNotContain("pizza", page.Body!.TextContent, StringComparison.OrdinalIgnoreCase);
        Tick(page, "horseradish");
        using var saved = await PressAsync(page, Add, "Save", ("Form.Kinds[0].Name", "With horseradish"));
        var kept = api.Saved[^1];
        Assert.Equal(("With horseradish", "m2", "beef, horseradish"), (kept.Name, kept.SavedMealId, string.Join(", ", kept.Toppings.Select(t => t.Name))));
    }

    [Fact]
    public async Task A_kind_that_has_gone_says_so()
    {
        api.Meals.Add(Meal("m2", "Roast", null, Part(MealPartKind.Main, true, "1 kg beef", "1 kg lamb")));
        Assert.Contains("That isn't saved any more", (await OpenAsync("/mise/meals/m2/kinds/gone")).Body!.TextContent, StringComparison.Ordinal);
        Assert.Contains("That meal isn't there any more", (await OpenAsync("/mise/meals/nope/kinds/new")).Body!.TextContent, StringComparison.Ordinal);
    }

    private static void Tick(IHtmlDocument page, string choice) =>
        page.QuerySelectorAll("#kind-form label.chip").Single(l => l.TextContent.Contains(choice, StringComparison.OrdinalIgnoreCase)).QuerySelector<IHtmlInputElement>("input")!.IsChecked = true;

    private static SavedMeal Meal(string id, string name, MealSeveral? several, params SavedMealPart[] parts) =>
        SavedMealReader.Finish(new SavedMeal { Id = id, Name = name, Several = several, HasChoices = true, Parts = { parts } }, new Dictionary<MealPartKind, string>());

    /// <summary>A part shared by all of several or not, its first choice the usual when it's shared.</summary>
    private static SavedMealPart Part(MealPartKind kind, bool shared, params string[] lines) => new()
    {
        Kind = kind, Shared = shared, PickMany = !shared,
        Choices = { lines.Select((l, i) => new SavedMealChoice { Line = IngredientParser.Parse(l), Usual = shared && i == 0 }) },
    };
}
