using Mise.Contracts.Plans.V1;
using Mise.Contracts.Products.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Coles;
using Mise.Server.Data;
using Mise.Server.Plans;
using Mise.Server.Products;

namespace Mise.UnitTests.Plans;

/// <summary>What's got is kept for each meal (docs/mise/adr/0018), so a list for any days knows what's still to buy.</summary>
public class ShoppingCoverTests
{
    private static readonly DateOnly Saturday = new(2031, 3, 1);
    private static readonly DateTimeOffset Shop = new(2031, 3, 1, 1, 0, 0, TimeSpan.Zero);
    private static readonly string Sunday = Guid.NewGuid().ToString(), Thursday = Guid.NewGuid().ToString(), Friday = Guid.NewGuid().ToString();

    private static DateOnly DayOf(string meal) => Saturday.AddDays(meal == Sunday ? 1 : meal == Thursday ? 5 : 6);

    private static ShoppingListBuilder.PlannedRecipe Meal(string id, string name, double quantity, string unit = "") =>
        new($"Dish {DayOf(id):ddd}", 1, 1, [quantity == 0 ? new Ingredient { Name = name } : new Ingredient { Name = name, Quantity = quantity, Unit = unit }], id) { On = DayOf(id) };

    private static ProductChooser Packs(string name, int grams) => new([new ProductLinkEntity { Id = Guid.NewGuid(), Ingredient = name, IngredientKey = ShoppingListBuilder.Key(name), Store = (short)Store.Coles, Stockcode = "77", Name = $"Coles {name}", Url = "https://www.coles.com.au/product/77", PackQuantity = grams, PackUnit = "g", Usual = true }]);

    private static IReadOnlyList<BuiltItem> Build(ProductChooser? products, params ShoppingListBuilder.PlannedRecipe[] meals) => ShoppingListBuilder.BuildParts(meals, products);

    /// <summary>What ticking everything on <paramref name="list"/> keeps.</summary>
    private static List<GotFor> Tick(IReadOnlyList<BuiltItem> list, DateTimeOffset at)
    {
        var press = Guid.NewGuid();
        return [.. list.SelectMany(i => i.Needs).Select(n => new GotFor(press, n.Key, n.Quantity, at))];
    }

    private static CoveredItem One(IReadOnlyList<BuiltItem> list, IReadOnlyCollection<GotFor>? got = null, IReadOnlyCollection<SaidAtHome>? home = null, DateTimeOffset? fresh = null, OldRecords? old = null, ShoppingItemCheck check = ShoppingItemCheck.Unspecified) =>
        Assert.Single(ShoppingCover.Apply(list, _ => (check, check == ShoppingItemCheck.OnHand ? "Pantry" : ""), got ?? [], home ?? [], fresh, old));

    private static string Text(IEnumerable<Amount> amounts) => string.Join(" + ", amounts.Select(a => $"{a.Quantity:0.###} {a.Unit}".Trim()));

    [Fact]
    public void Something_ticked_for_two_meals_is_got_for_the_later_one_on_any_list()
    {
        var got = Tick(Build(null, Meal(Sunday, "onion", 1), Meal(Thursday, "onion", 2)), Shop);

        var wednesday = One(Build(null, Meal(Thursday, "onion", 2)), got);

        Assert.True(wednesday.Item.Checked);
        Assert.Empty(wednesday.Item.ToBuy);
        Assert.Equal("2", Text(wednesday.Item.Got));
        Assert.Equal(Shop, wednesday.Item.GotTime.ToDateTimeOffset());
    }

    [Fact]
    public void A_meal_planned_since_needs_its_own()
    {
        var got = Tick(Build(null, Meal(Thursday, "onion", 2)), Shop);

        var item = One(Build(null, Meal(Thursday, "onion", 2), Meal(Friday, "onion", 1)), got).Item;

        Assert.False(item.Checked);
        Assert.Equal(("3", "1", "2"), (Text(item.Amounts), Text(item.ToBuy), Text(item.Got)));
        Assert.Equal([true, false], item.Shares.Select(s => s.Covered));
    }

    [Fact]
    public void An_amount_that_grows_is_back_for_the_difference()
    {
        var got = Tick(Build(null, Meal(Thursday, "mince", 400, "g")), Shop);

        var item = One(Build(null, Meal(Thursday, "mince", 0.6, "kg")), got).Item;

        Assert.False(item.Checked);
        Assert.Equal(("200 g", "400 g"), (Text(item.ToBuy), Text(item.Got)));
        Assert.True(One(Build(null, Meal(Thursday, "mince", 300, "g")), got).Item.Checked);
    }

    [Theory]
    [InlineData(450, true)]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void A_pack_counts_whole_for_the_meal_it_was_bought_for(double grams, bool enough)
    {
        var mince = Packs("mince", 500);
        var got = Tick(Build(mince, Meal(Thursday, "mince", 300, "g")), Shop);

        Assert.Equal(enough, One(Build(mince, Meal(Thursday, "mince", grams, "g")), got).Item.Checked);
        // Another meal's isn't taken from it: it may have been used.
        Assert.False(One(Build(mince, Meal(Thursday, "mince", 300, "g"), Meal(Friday, "mince", 50, "g")), got).Item.Checked);
    }

    [Fact]
    public void A_pack_shared_with_a_meal_thats_eaten_has_only_the_rest_of_it()
    {
        var mince = Packs("mince", 500);
        var got = Tick(Build(mince, Meal(Sunday, "mince", 300, "g"), Meal(Thursday, "mince", 150, "g")), Shop);

        Assert.True(One(Build(mince, Meal(Thursday, "mince", 200, "g")), got).Item.Checked);
        Assert.Equal("150 g", Text(One(Build(mince, Meal(Thursday, "mince", 300, "g")), got).Item.ToBuy));
    }

    [Fact]
    public void What_an_early_part_uses_is_apart_from_the_rest_of_its_meal()
    {
        ShoppingListBuilder.PlannedRecipe Bread(bool early) => new("Bread", 1, 1, [new Ingredient { Name = "flour", Quantity = 300, Unit = "g" }, new Ingredient { Name = "flour", Quantity = 200, Unit = "g" }], Friday)
        {
            On = DayOf(Friday), EarlierOn = new Dictionary<int, DateOnly> { [0] = Saturday }, Buys = early ? line => line == 0 : null,
        };
        var got = Tick(Build(null, Bread(early: true)), Shop);

        Assert.Equal("200 g", Text(One(Build(null, Bread(early: false)), got).Item.ToBuy));
    }

    [Fact]
    public void Something_with_no_amount_is_got_or_it_isnt()
    {
        var list = Build(null, Meal(Thursday, "parsley", 0));
        Assert.False(One(list).Item.Checked);
        Assert.True(One(Build(null, Meal(Thursday, "parsley", 0)), Tick(list, Shop)).Item.Checked);
    }

    [Fact]
    public void After_a_fresh_shop_what_was_got_is_named_as_left_off()
    {
        var got = Tick(Build(null, Meal(Thursday, "onion", 2)), Shop);

        Assert.False(One(Build(null, Meal(Thursday, "onion", 2)), got).Item.LeftOff);
        Assert.True(One(Build(null, Meal(Thursday, "onion", 2)), got, fresh: Shop.AddDays(4)).Item.LeftOff);
        // More is needed: it's on the list, for the rest.
        var grown = One(Build(null, Meal(Thursday, "onion", 3)), got, fresh: Shop.AddDays(4)).Item;
        Assert.Equal((false, false, "1"), (grown.LeftOff, grown.Checked, Text(grown.ToBuy)));
    }

    // ---- At home ----

    private static SaidAtHome Said(HomeAnswer answer, int until, int hours = 0) => new("salt", Saturday, Saturday.AddDays(until), answer, Shop.AddHours(hours));

    [Fact]
    public void Have_it_is_for_any_amount_on_the_days_it_was_said_for()
    {
        var item = One(Build(null, Meal(Thursday, "salt", 500, "g")), home: [Said(HomeAnswer.Have, 5)], check: ShoppingItemCheck.Staple).Item;
        Assert.Equal((true, true, null), (item.Checked, item.Answered, item.GotTime));

        var later = One(Build(null, Meal(Thursday, "salt", 5, "g"), Meal(Friday, "salt", 5, "g")), home: [Said(HomeAnswer.Have, 5)], check: ShoppingItemCheck.Staple).Item;
        Assert.Equal((false, false, "5 g"), (later.Checked, later.Answered, Text(later.ToBuy)));
    }

    [Fact]
    public void The_last_answer_wins_and_asking_again_forgets_it()
    {
        ShoppingItem With(params SaidAtHome[] said) => One(Build(null, Meal(Thursday, "salt", 5, "g")), home: said, check: ShoppingItemCheck.OnHand).Item;

        var need = With(Said(HomeAnswer.Have, 6), Said(HomeAnswer.Need, 6, 1));
        Assert.Equal((false, true), (need.Checked, need.Answered));
        // Asked again, it's as it was before anybody answered: ticked, as it's on the pantry list.
        var again = With(Said(HomeAnswer.Need, 6), Said(HomeAnswer.Ask, 6, 1));
        Assert.Equal((true, false), (again.Checked, again.Answered));
    }

    [Fact]
    public void Something_that_needed_buying_is_ticked_as_bought()
    {
        var list = Build(null, Meal(Thursday, "salt", 5, "g"));
        Assert.True(One(list, check: ShoppingItemCheck.Staple).TicksAsHome);
        Assert.False(One(Build(null, Meal(Thursday, "salt", 5, "g")), home: [Said(HomeAnswer.Need, 6)], check: ShoppingItemCheck.Staple).TicksAsHome);
        Assert.True(One(Build(null, Meal(Thursday, "salt", 5, "g")), Tick(list, Shop), [Said(HomeAnswer.Need, 6)], check: ShoppingItemCheck.Staple).Item.Checked);
    }

    // ---- From before ----

    [Fact]
    public void An_old_tick_covers_the_whole_amount_of_a_meal_planned_before_it()
    {
        OldRecords Ticked(bool covers) => new((_, n) => new OldTick(true, Shop, covers || n.Entry != Friday), _ => null);

        Assert.True(One(Build(null, Meal(Thursday, "onion", 200)), old: Ticked(true)).Item.Checked);
        Assert.Equal("1", Text(One(Build(null, Meal(Thursday, "onion", 2), Meal(Friday, "onion", 1)), old: Ticked(false)).Item.ToBuy));
        // On something that's asked about, it said it's at home: for the week, as it always did.
        Assert.True(One(Build(null, Meal(Friday, "salt", 1)), old: Ticked(false), check: ShoppingItemCheck.Staple).Item.Checked);
    }

    [Fact]
    public void A_week_marked_shopped_before_is_got_but_for_whats_still_asked()
    {
        var shopped = new OldRecords((_, _) => null, _ => Shop);
        Assert.True(One(Build(null, Meal(Thursday, "onion", 2)), old: shopped).Item.Checked);
        Assert.False(One(Build(null, Meal(Thursday, "salt", 2)), old: shopped, check: ShoppingItemCheck.Staple).Item.Answered);
    }

    // ---- What a tick gives back ----

    [Fact]
    public void A_tick_gives_back_what_was_shown()
    {
        var built = Assert.Single(Build(null, Meal(Thursday, "50% ~ crème! & co", 1.25, "cup"), Meal(Friday, "50% ~ crème! & co", 0)));
        var seen = One([built]).Item.Seen;

        var read = ShoppingSeen.Read(seen);

        Assert.Equal(built.Item.Key, read!.Value.Key);
        Assert.Equal(built.Needs, read.Value.Needs);
    }

    [Theory]
    [InlineData("")]
    [InlineData("onion")]
    [InlineData("onion~nobody!onion!!!1!2031-03-01")]
    [InlineData("onion~b2a5d1a0-0000-0000-0000-000000000000!onion!!!-1!2031-03-01")]
    [InlineData("onion~b2a5d1a0-0000-0000-0000-000000000000!onion!!!99999999999!2031-03-01")]
    public void What_isnt_ours_is_refused(string text) => Assert.Null(ShoppingSeen.Read(text));

    // ---- Coles ----

    private static SentPacks Sent(IReadOnlyList<BuiltItem> list, int packs, DateTimeOffset at, params string[] gone) =>
        new("77", "Coles passata", packs, at, list.SelectMany(i => i.Needs).Where(n => !gone.Contains(n.Entry)).ToDictionary(n => n.Key, n => n.Quantity));

    private static readonly ProductChooser Passata = Packs("passata", 500);

    private static IReadOnlyList<BuiltItem> Sauce(double sunday, double thursday, double friday = 0) => Build(Passata,
        [.. new[] { (Sunday, sunday), (Thursday, thursday), (Friday, friday) }.Where(m => m.Item2 > 0).Select(m => Meal(m.Item1, "passata", m.Item2, "g"))]);

    private static int ToSend(IReadOnlyList<BuiltItem> list, SentPacks[] sent, DateTimeOffset? fresh = null, IReadOnlyCollection<GotFor>? got = null) =>
        ColesTrolleyLink.Build([One(list, got, fresh: fresh)], sent, 99, fresh).Lines.Sum(l => l.Quantity);

    [Theory]
    [InlineData(800, 0, 0)]  // as it was
    [InlineData(1100, 0, 0)] // within the packs, with Sunday's 400 g used
    [InlineData(1200, 0, 1)] // 1.6 kg is four
    [InlineData(800, 300, 0)]
    [InlineData(800, 400, 1)]
    public void Only_the_difference_goes_to_Coles_counting_what_was_eaten(double thursday, double friday, int more)
    {
        SentPacks[] sent = [Sent(Sauce(400, 800), 3, Shop)];
        Assert.Equal(more, ToSend(Sauce(0, thursday, friday), sent));
    }

    [Theory]
    [InlineData(800, 0, 0)]
    [InlineData(900, 0, 1)]
    [InlineData(800, 300, 1)]
    public void After_a_fresh_shop_spare_in_old_packs_isnt_relied_on(double thursday, double friday, int more)
    {
        SentPacks[] sent = [Sent(Sauce(400, 800), 3, Shop)];
        Assert.Equal(more, ToSend(Sauce(0, thursday, friday), sent, fresh: Shop.AddDays(4)));
    }

    [Fact]
    public void Packs_for_a_meal_taken_off_the_plan_are_spare() => Assert.Equal(0, ToSend(Sauce(0, 800, 400), [Sent(Sauce(400, 800), 3, Shop, gone: Sunday)]));

    [Fact]
    public void Sending_twice_since_counts_both()
    {
        SentPacks[] sent = [Sent(Sauce(0, 800), 2, Shop), Sent(Sauce(0, 1200), 1, Shop.AddHours(1))];
        Assert.Equal(0, ToSend(Sauce(0, 1200), sent));
        Assert.Equal(1, ToSend(Sauce(0, 1600), sent));
    }

    [Fact]
    public void What_was_bought_by_hand_isnt_sent()
    {
        Assert.Equal(1, ToSend(Sauce(0, 1200), [], got: Tick(Sauce(0, 800), Shop)));
        Assert.Equal(0, ToSend(Sauce(0, 800), [], got: Tick(Sauce(0, 800), Shop)));
    }

    [Fact]
    public void What_was_sent_and_isnt_ticked_says_so()
    {
        var item = One(Sauce(0, 800));
        var trolley = ColesTrolleyLink.Build([item], [Sent(Sauce(0, 800), 2, Shop)], 99);

        Assert.Equal((false, Shop), (item.Item.Checked, item.Item.SentTime.ToDateTimeOffset()));
        Assert.Equal(("Coles passata", 2, Shop), (trolley.Sent[0].Name, trolley.Sent[0].Quantity, trolley.Sent[0].SentTime.ToDateTimeOffset()));
    }

    [Fact]
    public void An_old_send_covers_what_was_planned_when_it_was_sent()
    {
        var trolley = ColesTrolleyLink.Build([One(Sauce(0, 800, 300))], [], 99, null, (_, n) => n.Entry == Thursday ? Shop : null);
        Assert.Equal(1, Assert.Single(trolley.Lines).Quantity);
    }

    // ---- Which days ----

    [Theory]
    [InlineData("3", "2031-03-07")]
    [InlineData("7", "2031-03-11")]
    [InlineData("week", "2031-03-07")]
    public void Shop_today_goes_as_far_as_the_home_says(string ahead, string until) => Assert.Equal(until, Weeks.ToText(ShoppingScope.Ahead(new DateOnly(2031, 3, 5), ahead, DayOfWeek.Saturday)));
}
