using Foyer.Tests;
using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Api;

/// <summary>What's eaten by, or planned for, several children at once: a record for each, all of them or none, and each asked about by their own reactions.</summary>
public class AlsoForTests(Containers containers)
{
    private const string Yes = "also_if_reacted";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Wren, who is 1, Jay and Robin, and three foods.</summary>
    internal sealed record Home(int Jay, int Robin, int Egg, int Pear, int Nut);

    internal static async Task<Home> HomeAsync(HttpClient api)
    {
        var foods = new List<int>();
        foreach (var name in (string[])["Egg", "Pear", "Peanut"]) foods.Add((await api.FoodAsync(name)).Id);
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        return new(await ChildrenTests.SecondAsync(api, "Jay"), await ChildrenTests.SecondAsync(api, "Robin"), foods[0], foods[1], foods[2]);
    }

    internal static Task<Reaction> ReactedAsync(HttpClient api, int baby, int food) =>
        api.PostAsync<Reaction>($"reactions?time_zone=UTC&baby_id={baby}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { food }, Time = Rest.Ago(1) });

    private static async Task<List<string>> EatenAsync(HttpClient api, int baby)
    {
        var (from, to) = (DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(1));
        return [.. (await api.GetAsync<ListServingsResponse>($"servings?first={from:yyyy-MM-dd}&last={to:yyyy-MM-dd}&baby_id={baby}")).Servings.Select(s => s.Name).Order()];
    }

    private static CreateServingsRequest Eaten(int baby, params int[] foods) => new() { ClientId = Rest.NewId(), BabyId = baby, TimeZone = "UTC", FoodIds = { foods } };

    [Fact]
    public async Task Each_gets_a_record_of_their_own_and_only_once()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await HomeAsync(api);
        var brunch = (await api.PostAsync<Meal>("meals?baby_id=1", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = home.Egg } } })).Id;
        var sent = Eaten(1, home.Pear);
        sent.MealIds.Add(brunch);
        sent.NewFoods.Add(new NewFood { Name = "Kiwi" });
        sent.AlsoFor.Add(home.Jay);
        var made = await api.PostAsync<CreateServingsResponse>("servings", sent);
        Assert.Equal(home.Jay, Assert.Single(made.Also).BabyId);
        Assert.Empty(made.Servings.Select(s => s.Id).Intersect(made.Also[0].Servings.Select(s => s.Id)));
        foreach (var baby in (int[])[1, home.Jay]) Assert.Equal(["Brunch", "Kiwi", "Pear"], await EatenAsync(api, baby));
        Assert.Empty(await EatenAsync(api, home.Robin));
        // One new food, for the household.
        Assert.Single((await api.GetAsync<ListFoodsResponse>("foods?baby_id=1")).Foods, f => f.Name == "Kiwi");

        // Sent again, it's the same ones, though one of the two was deleted or put away since.
        await api.SendAsync<DeleteSittingResponse>(HttpMethod.Delete, $"sittings/{made.Also[0].Servings[0].Id}?baby_id={home.Jay}");
        await ChildrenTests.PutAwayAsync(api, home.Jay);
        var again = await api.PostAsync<CreateServingsResponse>("servings", sent);
        Assert.Equal(made.Servings.Select(s => s.Id).Order(), again.Servings.Select(s => s.Id).Order());
        Assert.Equal(made.Also[0].Servings.Select(s => s.Id).Order(), again.Also[0].Servings.Select(s => s.Id).Order());
        Assert.Empty(await EatenAsync(api, home.Jay));
        // It was only Jay's that was deleted, and it's only Jay's that comes back.
        Assert.Equal(3, (await EatenAsync(api, 1)).Count);
        await api.PostAsync<Sitting>($"sittings/{made.Also[0].Servings[0].Id}:restore?baby_id={home.Jay}");
        Assert.Equal(["Brunch", "Kiwi", "Pear"], await EatenAsync(api, home.Jay));
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Delete, $"sittings/{made.Also[0].Servings[0].Id}?baby_id=1"));

        // The same id with another child ticked: that one's is made, and the rest isn't made again.
        sent.AlsoFor.Add(home.Robin);
        await api.PostAsync<CreateServingsResponse>("servings", sent);
        foreach (var baby in (int[])[1, home.Jay, home.Robin]) Assert.Equal(["Brunch", "Kiwi", "Pear"], await EatenAsync(api, baby));
    }

    [Fact]
    public async Task Sent_twice_at_once_its_recorded_once_for_each()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await HomeAsync(api);
        var sent = Eaten(1, home.Pear, home.Egg);
        sent.AlsoFor.Add([home.Jay, home.Robin]);
        var all = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => api.PostAsync<CreateServingsResponse>("servings", sent)));
        Assert.Single(all.Select(a => string.Join(' ', a.Servings.Concat(a.Also.SelectMany(s => s.Servings)).Select(s => s.Id).Order())).Distinct());
        foreach (var baby in (int[])[1, home.Jay, home.Robin]) Assert.Equal(["Egg", "Pear"], await EatenAsync(api, baby));
    }

    [Fact]
    public async Task One_who_has_reacted_is_named_and_a_yes_is_only_to_what_was_read()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await HomeAsync(api);
        await ReactedAsync(api, home.Jay, home.Egg);
        await ReactedAsync(api, 1, home.Nut);
        var brunch = (await api.PostAsync<Meal>("meals?baby_id=1", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = home.Egg } }, AlsoIfReacted = { $"{home.Jay}-{home.Egg}" } })).Id;
        var sent = Eaten(1, home.Nut);
        sent.MealIds.Add(brunch);
        sent.AlsoFor.Add([home.Jay, home.Robin]);

        // Jay's reaction and nobody else's: Wren's own is no question, as it's been eaten.
        var asked = await api.RefusedAsync(HttpMethod.Post, "servings", sent);
        Assert.Equal(["also_for", Yes], asked.Keys.Order());
        Assert.StartsWith("Jay: A reaction to Egg is recorded", asked["also_for"], StringComparison.Ordinal);
        Assert.DoesNotContain("Robin", asked["also_for"], StringComparison.Ordinal);
        Assert.DoesNotContain("Peanut", asked["also_for"], StringComparison.Ordinal);
        Assert.Equal($"{home.Jay}-{home.Egg}", asked[Yes]);
        foreach (var baby in (int[])[1, home.Jay, home.Robin]) Assert.Empty(await EatenAsync(api, baby));

        // Robin reacts to the same food before the yes comes: it was read about Jay, and isn't about Robin.
        await ReactedAsync(api, home.Robin, home.Egg);
        sent.AlsoIfReacted.Add(asked[Yes]);
        asked = await api.RefusedAsync(HttpMethod.Post, "servings", sent);
        Assert.Contains("Jay: A reaction to Egg", asked["also_for"], StringComparison.Ordinal);
        Assert.Contains("Robin: A reaction to Egg", asked["also_for"], StringComparison.Ordinal);
        Assert.Equal($"{home.Jay}-{home.Egg},{home.Robin}-{home.Egg}", asked[Yes]);
        Assert.Empty(await EatenAsync(api, 1));
        // Nor is Jay's yes to egg one to peanut.
        await ReactedAsync(api, home.Jay, home.Nut);
        sent.AlsoIfReacted.Clear();
        sent.AlsoIfReacted.Add(asked[Yes].Split(','));
        Assert.Equal($"{home.Jay}-{home.Egg},{home.Jay}-{home.Nut},{home.Robin}-{home.Egg}", (await api.RefusedAsync(HttpMethod.Post, "servings", sent))[Yes]);
        sent.AlsoIfReacted.Add($"{home.Jay}-{home.Nut}");
        await api.PostAsync<CreateServingsResponse>("servings", sent);
        foreach (var baby in (int[])[1, home.Jay, home.Robin]) Assert.Equal(["Brunch", "Peanut"], await EatenAsync(api, baby));

        // Something new, called after it, and what's there already by the name that was typed.
        foreach (var name in (string[])["Egg sandwich", "egg"])
        {
            var named = Eaten(1);
            named.NewFoods.Add(new NewFood { Name = name });
            named.AlsoFor.Add(home.Jay);
            Assert.Equal($"{home.Jay}-{home.Egg}", (await api.RefusedAsync(HttpMethod.Post, "servings", named))[Yes]);
        }

        // Nor does spelling it another way get past it, as the food there is is what's recorded.
        var yoghurt = (await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Yoghurt", Tier = FoodTier.Ingredient })).Id;
        await ReactedAsync(api, home.Jay, yoghurt);
        foreach (var name in (string[])["Yogurt", "yoghourt", "Strawberry yogurt"])
        {
            var named = Eaten(1);
            named.NewFoods.Add(new NewFood { Name = name });
            named.AlsoFor.Add(home.Jay);
            Assert.Equal($"{home.Jay}-{yoghurt}", (await api.RefusedAsync(HttpMethod.Post, "servings", named))[Yes]);
        }

        // For Jay alone it's as it always was.
        await api.PostAsync<CreateServingsResponse>("servings", Eaten(home.Jay, home.Egg));
    }

    [Fact]
    public async Task Only_another_child_there_is_and_who_isnt_put_away()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await HomeAsync(api);
        await ChildrenTests.PutAwayAsync(api, home.Robin);
        foreach (var other in (int[])[1, 99, 0, -1, home.Robin])
        {
            var sent = Eaten(1, home.Pear);
            sent.AlsoFor.Add([home.Jay, other]);
            Assert.Equal(["also_for"], (await api.RefusedAsync(HttpMethod.Post, "servings", sent)).Keys);
            Assert.Equal(["also_for"], (await api.RefusedAsync(HttpMethod.Put, $"plans?baby_id=1&also_for={home.Jay}&also_for={other}", Lunch("", home.Pear))).Keys);
        }

        foreach (var baby in (int[])[1, home.Jay, home.Robin])
        {
            Assert.Empty(await EatenAsync(api, baby));
            Assert.Empty(await PlannedAsync(api, baby));
        }
    }

    /// <summary>The last of them can't be saved, and then neither is the first.</summary>
    [Fact]
    public async Task All_of_them_or_none()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await HomeAsync(api);
        await using (var db = (await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct)).AsTheOwner(app.Services, "feeding"))
        {
            foreach (var table in (string[])["SolidFoodLogs", "FoodPlans"])
#pragma warning disable EF1002 // Names and a number of the test's own.
                await db.Database.ExecuteSqlRawAsync($"""ALTER TABLE "{table}" ADD CONSTRAINT "NotRobin{table}" CHECK ("BabyId" <> {home.Robin})""", Ct);
#pragma warning restore EF1002
        }

        var sent = Eaten(1, home.Pear);
        sent.AlsoFor.Add([home.Jay, home.Robin]);
        Assert.Equal(HttpStatusCode.InternalServerError, await api.StatusAsync(HttpMethod.Post, "servings", sent));
        Assert.Equal(HttpStatusCode.InternalServerError, await api.StatusAsync(HttpMethod.Put, $"plans?baby_id=1&also_for={home.Jay}&also_for={home.Robin}", Lunch("", home.Pear)));
        foreach (var baby in (int[])[1, home.Jay, home.Robin])
        {
            Assert.Empty(await EatenAsync(api, baby));
            Assert.Empty(await PlannedAsync(api, baby));
        }
    }

    private static PlannedMeal Lunch(string version, params int[] foods) => new() { Date = "2031-05-04", MealOfDay = MealOfDay.Lunch, Version = version, Items = { foods.Select(f => new PlannedItem { FoodId = f }) } };
    private static async Task<List<string>> PlannedAsync(HttpClient api, int baby) =>
        [.. (await api.GetAsync<ListPlannedMealsResponse>($"plans?first=2031-05-04&last=2031-05-04&baby_id={baby}")).PlannedMeals.SelectMany(m => m.Items).Select(i => i.Name).Order()];

    [Fact]
    public async Task Planned_for_others_its_added_to_theirs_and_takes_nothing_off()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await HomeAsync(api);
        await api.PutAsync<PlannedMeal>($"plans?baby_id={home.Jay}", Lunch("", home.Nut));
        var mine = await api.PutAsync<PlannedMeal>("plans?baby_id=1", Lunch("", home.Egg));

        // Wren's is already so; it's only Jay's that's new. Sent again, nothing is.
        for (var twice = 0; twice < 2; twice++) await api.PutAsync<PlannedMeal>($"plans?baby_id=1&also_for={home.Jay}", Lunch(mine.Version, home.Egg));
        Assert.Equal(["Egg"], await PlannedAsync(api, 1));
        Assert.Equal(["Egg", "Peanut"], await PlannedAsync(api, home.Jay));

        // What's taken off Wren's stays on Jay's.
        await api.PutAsync<PlannedMeal>($"plans?baby_id=1&also_for={home.Jay}&also_for={home.Robin}", Lunch(mine.Version, home.Pear));
        Assert.Equal(["Pear"], await PlannedAsync(api, 1));
        Assert.Equal(["Egg", "Peanut", "Pear"], await PlannedAsync(api, home.Jay));
        Assert.Equal(["Pear"], await PlannedAsync(api, home.Robin));

        // Nothing for them isn't quietly taken for clearing theirs.
        Assert.Equal(["also_for"], (await api.RefusedAsync(HttpMethod.Put, $"plans?baby_id=1&also_for={home.Jay}", Lunch(""))).Keys);
        // Someone changed Wren's meanwhile: then nobody's is changed.
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"plans?baby_id=1&also_for={home.Robin}", Lunch(mine.Version, home.Nut)));
        Assert.Equal(["Pear"], await PlannedAsync(api, home.Robin));
    }

    [Fact]
    public async Task Planning_asks_about_each_child_and_a_yes_for_one_is_none_for_another()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await HomeAsync(api);
        await ReactedAsync(api, 1, home.Egg);
        await ReactedAsync(api, home.Jay, home.Egg);
        var asked = await api.RefusedAsync(HttpMethod.Put, $"plans?baby_id=1&also_for={home.Jay}&also_for={home.Robin}", Lunch("", home.Egg, home.Pear));
        Assert.Equal(["also_for", Yes, "even_if_reacted", "items"], asked.Keys.Order());
        Assert.StartsWith("Wren: A reaction to Egg", asked["items"], StringComparison.Ordinal);
        Assert.StartsWith("Jay: A reaction to Egg", asked["also_for"], StringComparison.Ordinal);

        // Wren's yes is Wren's, and Jay's is Jay's: with one of them missing both are asked again, so that both can be answered.
        var wren = Lunch("", home.Egg, home.Pear);
        wren.EvenIfReacted.Add(home.Egg);
        Assert.Equal(asked, await api.RefusedAsync(HttpMethod.Put, $"plans?baby_id=1&also_for={home.Jay}", wren));
        Assert.Equal(asked, await api.RefusedAsync(HttpMethod.Put, $"plans?baby_id=1&also_for={home.Jay}&also_if_reacted={asked[Yes]}", Lunch("", home.Egg, home.Pear)));
        foreach (var baby in (int[])[1, home.Jay, home.Robin]) Assert.Empty(await PlannedAsync(api, baby));
        await api.PutAsync<PlannedMeal>($"plans?baby_id=1&also_for={home.Jay}&also_if_reacted={asked[Yes]}", wren);
        foreach (var baby in (int[])[1, home.Jay]) Assert.Equal(["Egg", "Pear"], await PlannedAsync(api, baby));
    }
}
