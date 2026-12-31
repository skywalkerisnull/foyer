using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Feeding.Module.Tests;

/// <summary>What reads, decides and then writes waits for whoever has the rows, and decides on what they left. Without the lock each of these would write over it.</summary>
public class HeldRowsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Someone else has made <paramref name="change"/> and isn't done when <paramref name="act"/> is asked for; they're done once it waits for them.</summary>
    private static async Task<T> WhileAsync<T>(FeedingApp app, string change, Func<Task<T>> act)
    {
        await using var data = NpgsqlDataSource.Create(app.Tables);
        await using var other = await data.OpenConnectionAsync(Ct);
        await using var theirs = await other.BeginTransactionAsync(Ct);
        await using (var make = new NpgsqlCommand(change, other, theirs)) Assert.Equal(1, await make.ExecuteNonQueryAsync(Ct));
        var asked = act();
        await using var waits = data.CreateCommand("SELECT count(*) FROM pg_locks l JOIN pg_stat_activity a USING (pid) WHERE NOT l.granted AND a.datname = current_database()");
        for (var tries = 0; !asked.IsCompleted && (long)(await waits.ExecuteScalarAsync(Ct))! == 0; tries++)
        {
            Assert.True(tries < 200, "It never came to the row.");
            await Task.Delay(50, Ct);
        }

        Assert.False(asked.IsCompleted);
        await theirs.CommitAsync(Ct);
        return await asked;
    }

    [Fact]
    public async Task A_dose_changed_meanwhile_is_not_written_over()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Drops", IntervalHours = 4 });
        var dose = await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id });
        dose = await api.GetAsync<Dose>($"doses/{dose.Id}");
        dose.Notes = "Mine";
        Assert.Equal(HttpStatusCode.Conflict, await WhileAsync(app, $"""UPDATE "MedicationDoses" SET "Notes" = 'Theirs', "UpdatedAt" = now() WHERE "Id" = {dose.Id}""", () => api.StatusAsync(HttpMethod.Put, $"doses/{dose.Id}", dose)));
        Assert.Equal("Theirs", (await api.GetAsync<Dose>($"doses/{dose.Id}")).Notes);
    }

    /// <summary>What the children share has no child to look for.</summary>
    [Fact]
    public async Task A_food_changed_meanwhile_is_not_written_over()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var food = await api.FoodAsync("Pear");
        food.Name = "Mine";
        Assert.Equal(HttpStatusCode.Conflict, await WhileAsync(app, $"""UPDATE "SolidFoods" SET "Name" = 'Theirs', "UpdatedAt" = now() WHERE "Id" = {food.Id}""", () => api.StatusAsync(HttpMethod.Put, $"foods/{food.Id}", food)));
        Assert.Equal("Theirs", (await api.GetAsync<Food>($"foods/{food.Id}")).Name);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Something_eaten_changed_meanwhile_is_not_written_over(bool meal)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var pear = await api.FoodAsync("Pear");
        var sent = new CreateServingsRequest { Time = Rest.At("2026-07-10T02:00Z"), TimeZone = "Australia/Sydney" };
        if (meal) sent.MealIds.Add((await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = pear.Id } } })).Id);
        else sent.FoodIds.Add(pear.Id);
        var id = Assert.Single((await api.PostAsync<CreateServingsResponse>("servings", sent)).Servings).Id;
        var was = await api.GetAsync<Sitting>($"sittings/{id}");
        var mine = new UpdateSittingRequest { Id = id, Version = was.Version, Time = was.Time, TimeZone = "Australia/Sydney", MealOfDay = was.MealOfDay, FoodIds = { sent.FoodIds }, MealIds = { sent.MealIds }, Notes = "Mine" };
        Assert.Equal(HttpStatusCode.Conflict, await WhileAsync(app, $"""UPDATE "{(meal ? "MealLogs" : "SolidFoodLogs")}" SET "Notes" = 'Theirs', "UpdatedAt" = now()""", () => api.StatusAsync(HttpMethod.Put, $"sittings/{id}", mine)));
        Assert.Equal("Theirs", (await api.GetAsync<Sitting>($"sittings/{id}")).Notes);
    }

    [Fact]
    public async Task A_medicine_brought_back_while_its_being_cleared_out_stays()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.GiveAsync("feeding.clear");
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        db.Add(new Models.Medications.Medicine { Name = "Drops", IntervalHours = 4, IsDeleted = true, DeletedAt = DateTime.UtcNow.AddDays(-40) });
        await db.SaveChangesAsync(Ct);
        var kept = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        var answer = await WhileAsync(app, """UPDATE "Medicines" SET "IsDeleted" = false, "DeletedAt" = NULL WHERE "Name" = 'Drops'""",
            () => api.PostAsync<ClearDeletedResponse>("files:clearDeleted", new ClearDeletedRequest { Confirm = "DELETE", DeletedBefore = kept.DeletedBefore }));
        Assert.Empty(answer.Kinds);
        Assert.Equal(1, await db.Medicines.CountAsync(m => m.Name == "Drops", Ct));
    }

    [Fact]
    public async Task Of_two_plans_for_one_meal_at_the_same_moment_one_is_made()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var second = await FeedingApp.StartAsync(containers, app.Database);
        using var one = await app.ApiAsync();
        using var two = await second.ApiAsync();
        var foods = new List<Food>();
        for (var i = 0; i < 6; i++) foods.Add(await one.FoodAsync($"Food {i}"));
        var answers = await Task.WhenAll(foods.Select((f, i) => (i % 2 == 0 ? one : two).StatusAsync(HttpMethod.Put, "plans", new PlannedMeal { Date = "2026-07-02", MealOfDay = MealOfDay.Lunch, Items = { new PlannedItem { FoodId = f.Id } } })));
        Assert.Equal([HttpStatusCode.OK, .. Enumerable.Repeat(HttpStatusCode.Conflict, 5)], answers.Order());
        Assert.Single(Assert.Single((await one.GetAsync<ListPlannedMealsResponse>("plans?first=2026-07-01&last=2026-07-14")).PlannedMeals).Items);
    }
}
