using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Api;

public class ReactionsTests(Containers containers)
{
    private const string Zone = "?time_zone=Australia/Sydney";

    [Fact]
    public async Task Added_once_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (egg, ham) = (await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Ham"));
        var sent = new Reaction { ClientId = Rest.NewId(), Time = Rest.At("2026-07-09T14:10Z"), Severity = ReactionSeverity.Severe, Description = " Hives ", FoodIds = { egg.Id, ham.Id } };
        var made = await api.PostAsync<Reaction>("reactions" + Zone, sent);
        Assert.Equal(made, await api.PostAsync<Reaction>("reactions" + Zone, sent));
        Assert.Equal(("Hives", ReactionSeverity.Severe, "2026-07-10"), (made.Description, made.Severity, made.Date));
        Assert.Equal(["Egg", "Ham"], made.Foods.Select(f => f.Name));
        Assert.Equal(FoodState.Reacted, (await api.GetAsync<Food>($"foods/{egg.Id}")).State);

        var stale = made.Clone();
        made.FoodIds.Remove(ham.Id);
        (made.Severity, made.Notes) = (ReactionSeverity.Mild, "Gone in an hour");
        var changed = await api.PutAsync<Reaction>($"reactions/{made.Id}{Zone}", made);
        Assert.Equal((ReactionSeverity.Mild, "Gone in an hour", "2026-07-10", 1), (changed.Severity, changed.Notes, changed.Date, changed.Foods.Count));
        Assert.Equal(FoodState.NotYet, (await api.GetAsync<Food>($"foods/{ham.Id}")).State);
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"reactions/{made.Id}{Zone}", stale));

        await api.SendAsync<DeleteReactionResponse>(HttpMethod.Delete, $"reactions/{made.Id}");
        Assert.Empty((await api.GetAsync<ListReactionsResponse>("reactions")).Reactions);
        Assert.Equal(FoodState.NotYet, (await api.GetAsync<Food>($"foods/{egg.Id}")).State);
        Assert.True(Assert.Single((await api.GetAsync<ListReactionsResponse>("reactions?show_deleted=true")).Reactions).Deleted);
        Assert.False((await api.PostAsync<Reaction>($"reactions/{made.Id}:restore")).Deleted);
        Assert.Equal(FoodState.Reacted, (await api.GetAsync<Food>($"foods/{egg.Id}")).State);
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["description", "food_ids", "severity", "time", "time_zone"], (await api.RefusedAsync(HttpMethod.Post, "reactions", new Reaction { FoodIds = { 99 }, Time = Rest.Ago(-2) })).Keys.Order());
        // Which food it was isn't always known.
        Assert.Empty((await api.PostAsync<Reaction>("reactions" + Zone, new Reaction { Description = "Rash", Severity = ReactionSeverity.Mild })).Foods);
    }

    [Fact]
    public async Task What_todays_app_wrote_and_a_food_deleted_since_are_kept()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            db.FoodReactions.Add(new() { ReactionDate = new(2026, 7, 1), ObservedAt = Rest.At("2026-07-10T02:00Z").ToDateTime(), Description = "Rash", SuspectedCause = "Omelette at Gran's", SuspectedFoods = [await db.SolidFoods.SingleAsync(TestContext.Current.CancellationToken)] });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{egg.Id}");
        var one = Assert.Single((await api.GetAsync<ListReactionsResponse>("reactions")).Reactions);
        one.Notes = "Better by night";
        one = await api.PutAsync<Reaction>($"reactions/{one.Id}{Zone}", one);
        Assert.Equal(("2026-07-01", "Omelette at Gran's", true), (one.Date, one.SuspectedCause, Assert.Single(one.Foods).Deleted));
    }
}
