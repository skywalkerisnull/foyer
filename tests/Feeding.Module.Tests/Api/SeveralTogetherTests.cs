using System.Text;
using System.Text.Json.Nodes;
using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

/// <summary>What's logged for several at once, with medicines of each child's own.</summary>
public class SeveralTogetherTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>All of both children's is in the file, each record with whose it is, and only the chosen child's comes back.</summary>
    [Fact]
    public async Task A_file_has_both_childrens_and_brings_back_one()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        var both = new CreateServingsRequest { ClientId = Rest.NewId(), BabyId = 1, TimeZone = "UTC", FoodIds = { home.Egg }, AlsoFor = { home.Jay } };
        await api.PostAsync<CreateServingsResponse>("servings", both);
        await AlsoForTests.ReactedAsync(api, home.Jay, home.Egg);
        var drops = await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={home.Jay}", new Medicine { Name = "Vitamin D", Active = true, IntervalHours = 20 });
        var jays = await api.GetAsync<Medicine>($"medicines/{drops.Id}?baby_id={home.Jay}");
        (jays.ForBaby.IntervalHours, jays.ForBaby.Notes) = (44, "Every second day");
        await api.PutAsync<Medicine>($"medicines/{drops.Id}?baby_id={home.Jay}", jays);
        foreach (var (baby, notes) in new[] { (1, "Hers"), (home.Jay, "His") }) await api.PostAsync<Feed>($"feeds?baby_id={baby}", new Feed { Breast = true, VitaminD = true, Notes = notes, Time = Rest.Ago(baby == 1 ? 3 : 2) });

        // The same whichever child it's asked for from.
        var file = JsonNode.Parse(await api.GetStringAsync($"feeding/v1/files/export?kind={(int)FileKind.Everything}&time_zone=UTC&baby_id=1", Ct))!;
        List<int> Whose(string rows) => [.. file[rows]!.AsArray().Select(r => (int)r!["BabyId"]!).Order()];
        Assert.Equal([1, home.Jay], Whose("foodLogs"));
        Assert.Equal([1, home.Jay], Whose("feedingEntries"));
        Assert.Equal([1, home.Jay], Whose("medicinesForBabies"));
        Assert.Equal([home.Jay], Whose("reactions"));

        // Into a household of two others, for one who is Jay there.
        await using var there = await FeedingApp.StartAsync(containers);
        using var other = await there.ApiAsync();
        var spare = await ChildrenTests.SecondAsync(other, "Spare");
        var here = (await other.PostAsync<Medicine>($"medicines?baby_id={spare}", new Medicine { Name = "Vitamin D", Active = true, IntervalHours = 20 })).Id;
        file["babies"]!.AsArray().Single(b => (int)b!["Id"]! == home.Jay)!["ClientId"] = (await other.GetAsync<ListBabiesResponse>("babies")).Babies.Single(b => b.Id == 1).ClientId;
        file["babies"]!.AsArray().Single(b => (int)b!["Id"]! == 1)!["ClientId"] = Rest.NewId();
        using var content = new StringContent(file.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await other.PostAsync("feeding/v1/files:import?save=true&baby_id=1", content, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        var brought = Google.Protobuf.JsonParser.Default.Parse<ImportRecordsResponse>(text);
        Assert.Contains("solids given", brought.LeftOut);
        var feeds = (await other.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds;
        Assert.Equal("His", Assert.Single(feeds).Notes);
        Assert.Empty((await other.GetAsync<ListFeedsResponse>($"feeds?baby_id={spare}")).Feeds);
        var (his, spares) = (await other.GetAsync<Medicine>($"medicines/{here}?baby_id=1"), await other.GetAsync<Medicine>($"medicines/{here}?baby_id={spare}"));
        Assert.Equal((true, 44, 20), (his.Active, his.ForBaby.Limits.IntervalHours, spares.ForBaby.Limits.IntervalHours));

        // Vitamin D on the feed that came goes by the limits that came with it, and by the usual for the one who had none of it.
        Assert.False((await other.GetAsync<GetDoseCheckResponse>("doses:check?vitamin_d=true&baby_id=1")).Fine);
        Assert.True((await other.GetAsync<GetDoseCheckResponse>($"doses:check?vitamin_d=true&baby_id={spare}")).Fine);
    }

    /// <summary>One child's reaction is no question about the other's plan, and is one as soon as it's planned for them too.</summary>
    [Fact]
    public async Task A_plan_goes_by_the_reactions_of_the_child_its_for()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        PlannedMeal Lunch(string version, params int[] foods) => new() { Date = "2031-05-04", MealOfDay = MealOfDay.Lunch, Version = version, Items = { foods.Select(f => new PlannedItem { FoodId = f }) } };
        async Task<int> PlannedAsync(int baby) => (await api.GetAsync<ListPlannedMealsResponse>($"plans?first=2031-05-04&last=2031-05-04&baby_id={baby}")).PlannedMeals.Sum(p => p.Items.Count);
        var planned = await api.PutAsync<PlannedMeal>("plans?baby_id=1", Lunch("", home.Egg));
        await AlsoForTests.ReactedAsync(api, home.Jay, home.Egg);
        planned = await api.PutAsync<PlannedMeal>("plans?baby_id=1", Lunch(planned.Version, home.Egg, home.Pear));
        Assert.Contains("also_for", (await api.RefusedAsync(HttpMethod.Put, $"plans?baby_id=1&also_for={home.Jay}", Lunch(planned.Version, home.Egg, home.Pear))).Keys);
        Assert.Contains("items", (await api.RefusedAsync(HttpMethod.Put, $"plans?baby_id={home.Jay}", Lunch("", home.Egg))).Keys);
        Assert.Equal((2, 0), (await PlannedAsync(1), await PlannedAsync(home.Jay)));
        async Task<FoodState> StateAsync(int baby) => (await api.GetAsync<Food>($"foods/{home.Egg}?time_zone=UTC&baby_id={baby}")).State;
        Assert.NotEqual(FoodState.Reacted, await StateAsync(1));
        Assert.Equal(FoodState.Reacted, await StateAsync(home.Jay));
    }
}
