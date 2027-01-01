using AngleSharp.Dom;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.DependencyInjection;
using Mise.Contracts.Plans.V1;
using Mise.Server;
using Mise.Server.Web;
using Mise.Server.Web.Components.Partials;

namespace Mise.UnitTests.Ui;

/// <summary>A list for some days: what's left off it, what there's more of, starting again and finishing.</summary>
public class ShopTodayComponentTests
{
    // Wednesday 5 March 2031, 10 am in Brisbane. The last shop was on Saturday.
    private static readonly DateTimeOffset Now = new(2031, 3, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly Timestamp Saturday = Timestamp.FromDateTimeOffset(Now.AddDays(-4));
    private static readonly ShopList Days = new(new(2031, 3, 5), new(2031, 3, 11));
    private const string Forms = "/mise/shopping/2031-03-05_2031-03-11";

    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    private static ShoppingItem Item(string name, bool got = false, bool leftOff = false) => new()
    {
        Key = name, Name = name, Checked = got || leftOff, Answered = got, LeftOff = leftOff, GotTime = got || leftOff ? Saturday : null, Seen = name + "~what it showed", Amounts = { new Amount { Quantity = 600, Unit = "g" } },
    };

    private static Task<IElement> RenderAsync(ShoppingItem[] items, bool mayShop = true, ShoppingStart? start = null, bool keepsHome = true, params ShoppingMeal[] meals) =>
        UiRenderer.RenderAsync<ShoppingListView>(new Dictionary<string, object?> { ["Days"] = (ShopList?)Days, ["Items"] = items, ["Meals"] = meals, ["CanShop"] = mayShop, ["Start"] = start },
            s => s.AddSingleton<TimeProvider>(new Clock()).AddSingleton<ISettings>(new Chosen().With(MiseSettings.FreshShopKeepsHome, keepsHome)));

    [Fact]
    public async Task What_was_got_before_is_said_and_can_be_put_back()
    {
        var root = await RenderAsync([Item("onions", leftOff: true), Item("leek")]);

        var got = root.QuerySelector(".shopping-got")!;
        Assert.Equal("Onions: got Saturday", got.QuerySelector("li > span")!.TextContent);
        Assert.Equal(Forms + "/check", got.QuerySelector("form")!.GetAttribute("action"));
        Assert.Equal("false", got.QuerySelector("input[name=checked]")!.GetAttribute("value"));
        Assert.Equal("Need onions after all", got.QuerySelector("button")!.GetAttribute("aria-label"));
        // It's in one place only, and not counted as something to buy.
        Assert.Equal("(1)", root.QuerySelector("#shopping-to-buy .t-num")!.TextContent);
        Assert.DoesNotContain(root.QuerySelectorAll(".shopping-item"), r => r.TextContent.Contains("onions", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task What_there_is_more_of_says_how_much_more()
    {
        var flour = Item("flour");
        flour.GotTime = Saturday;
        flour.Got.Add(new Amount { Quantity = 400, Unit = "g" });
        flour.ToBuy.Add(new Amount { Quantity = 200, Unit = "g" });
        var rice = Item("rice");
        rice.SentTime = Saturday;

        var rows = (await RenderAsync([flour, rice])).QuerySelectorAll(".shopping-item").ToList();

        Assert.Contains("200 g more", rows[0].TextContent);
        Assert.Contains("400 g got Saturday", rows[0].TextContent);
        Assert.Contains("600 g", rows[1].TextContent);
        Assert.Contains("Sent to Coles Saturday", rows[1].TextContent);
    }

    [Fact]
    public async Task Ticking_sends_what_the_row_showed_in_one_press()
    {
        var form = (await RenderAsync([Item("leek")])).QuerySelector("form.shopping-item, .shopping-item form")!;

        Assert.Equal(Forms + "/check", form.GetAttribute("action"));
        Assert.Equal("leek~what it showed", form.QuerySelector("input[name=seen]")!.GetAttribute("value"));
        Assert.Equal("true", form.QuerySelector("input[name=checked]")!.GetAttribute("value"));
        Assert.NotNull(form.QuerySelector("input[name=__RequestVerificationToken]"));
    }

    [Fact]
    public async Task Starting_again_says_what_each_way_does_in_numbers()
    {
        var root = await RenderAsync([Item("leek", got: true), Item("rice", got: true), Item("onions", leftOff: true)]);

        var again = root.QuerySelector("details#start-again")!;
        Assert.False(again.HasAttribute("open"));
        var forms = again.QuerySelectorAll($"form[action='{Forms}/again']").ToDictionary(f => f.QuerySelector("input[name=kind]")!.GetAttribute("value")!);
        Assert.Equal("Puts the 2 things ticked on this shop back on the list. Earlier shops and what went to Coles are kept.", forms["untick"].QuerySelector("p")!.TextContent);
        Assert.Equal("Clears the 2 things you've got off the list. They still count for their meals, so they aren't bought twice.", forms["fresh"].QuerySelector("p")!.TextContent);
        Assert.All(forms.Values, f => Assert.NotNull(f.QuerySelector("input[name=__RequestVerificationToken]")));

        Assert.Null((await RenderAsync([Item("leek")])).QuerySelector("#start-again"));
        Assert.Null((await RenderAsync([Item("leek", got: true)], mayShop: false)).QuerySelector("#start-again"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [Foyer.Tests.Setting("mise.fresh_shop_keeps_home")]
    public async Task A_fresh_shop_changes_whats_at_home_only_when_it_isnt_remembered(bool keeps, bool offered)
    {
        var salt = new ShoppingItem { Key = "salt", Name = "salt", Checked = true, Answered = true, Check = ShoppingItemCheck.Staple };

        var root = await RenderAsync([salt], keepsHome: keeps);

        Assert.Equal(offered, root.QuerySelector("#start-again input[value=fresh]") is not null);
        Assert.NotNull(root.QuerySelector("#start-again input[value=untick]"));
    }

    [Fact]
    public async Task What_was_just_done_can_be_undone_by_those_who_may()
    {
        var start = new ShoppingStart { Number = 7, Kind = ShoppingStartKind.Unticked, Count = 14 };

        var done = (await RenderAsync([Item("leek")], start: start)).QuerySelector(".shopping-started")!;

        Assert.Contains("14 things unticked.", done.TextContent);
        Assert.Equal((Forms + "/undo", "7"), (done.QuerySelector("form")!.GetAttribute("action"), done.QuerySelector("input[name=number]")!.GetAttribute("value")));
        Assert.Null((await RenderAsync([Item("leek")], mayShop: false, start: start)).QuerySelector(".shopping-started form"));
    }

    [Fact]
    public async Task Done_shopping_asks_only_about_what_isnt_ticked()
    {
        var ask = (await RenderAsync([Item("leek"), Item("rice"), Item("salt", got: true)])).QuerySelector(".shopped")!;
        Assert.Contains("2 aren't ticked. Did you get them?", ask.TextContent);
        Assert.Equal(["false", "true"], ask.QuerySelectorAll("input[name=only]").Select(i => i.GetAttribute("value")));

        var none = (await RenderAsync([Item("leek", got: true)])).QuerySelector(".shopped")!;
        Assert.Null(none.QuerySelector("details"));
        Assert.Equal("Done shopping", none.QuerySelector("form button")!.TextContent.Trim());
    }

    [Fact]
    public async Task A_line_with_a_product_has_its_photo_at_a_set_size_and_one_without_stays_text()
    {
        var mince = Item("mince");
        mince.Product = new ShoppingProduct { Name = "Made up mince", Url = "https://www.coles.com.au/product/7654399", ImageUrl = "https://productimages.coles.com.au/productimages/7/7654399.jpg" };
        var root = await RenderAsync([mince, Item("leek")]);

        var photo = Assert.Single(root.QuerySelectorAll(".shopping-items img"));
        Assert.Equal(mince.Product.ImageUrl, photo.GetAttribute("src"));
        // Its place is kept, it waits its turn, and a screen reader has the name already.
        Assert.Equal(("32", "32", "lazy", "", "no-referrer"), (photo.GetAttribute("width"), photo.GetAttribute("height"), photo.GetAttribute("loading"), photo.GetAttribute("alt"), photo.GetAttribute("referrerpolicy")));
        Assert.Contains("Made up mince", photo.Closest("a")!.TextContent);
    }

    [Fact]
    public async Task By_meal_says_whats_got_for_one_meal_and_still_to_buy_for_another()
    {
        static ShoppingMeal Meal(string id, string date) => new() { Entry = new MealEntry { Id = id, Date = date, Slot = MealSlot.Dinner, RecipeTitle = "Dish " + id, Kind = MealKind.Recipe, RecipeId = id, Status = MealEntryStatus.Planned, Servings = 1, EatingIds = { "mum" } }, ServingsToBuy = 2 };
        var flour = Item("flour");
        flour.GotTime = Saturday;
        flour.EntryIds.AddRange(["a", "b"]);
        flour.Shares.Add(new ShoppingItemShare { EntryId = "a", Covered = true });
        flour.Shares.Add(new ShoppingItemShare { EntryId = "b" });

        var root = await UiRenderer.RenderAsync<ShoppingListView>(new Dictionary<string, object?>
        {
            ["Days"] = (ShopList?)Days, ["Items"] = new[] { flour }, ["Meals"] = new[] { Meal("a", "2031-03-05"), Meal("b", "2031-03-07") }, ["View"] = ShoppingView.Meal, ["CanPlan"] = true, ["People"] = (IReadOnlyList<Mise.Contracts.Household.V1.Person>)Web.PeopleTextTests.Household(),
        }, s => s.AddSingleton<TimeProvider>(new Clock()));

        var first = root.QuerySelector(".shopping-group[data-entry-id=a]")!;
        Assert.Equal("Flour: got Saturday", first.QuerySelector("li")!.TextContent.Trim());
        Assert.Equal("Nothing left to buy", first.QuerySelector(".shopping-group__count")!.TextContent);
        Assert.NotNull(root.QuerySelector(".shopping-group[data-entry-id=b] .shopping-item"));
        // In the shop the list comes first: the meals are folded below it, with how many there are.
        var meals = root.QuerySelector("details#shopping-for")!;
        Assert.False(meals.HasAttribute("open"));
        Assert.Equal("What it's for: 2 meals", meals.QuerySelector("summary")!.TextContent);
        Assert.True(root.QuerySelector("#shopping-items")!.CompareDocumentPosition(meals).HasFlag(DocumentPositions.Following));
        Assert.Equal(2, meals.QuerySelectorAll(".shopping-meal").Length);
        Assert.Null(root.QuerySelector(".shopping-meals"));
        // Today's meals stay until they're marked cooked, and it says so.
        Assert.Contains("until they're marked cooked", root.TextContent);
        Assert.Contains("/eaters?week=2031-03-05&from=2031-03-05_2031-03-11", root.QuerySelector(".shopping-meal__feeds a")!.GetAttribute("href"));
    }
}
