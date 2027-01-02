using Foyer.Tests;
using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Feeding.Module.Tests.Api;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MealRow = Feeding.Models.Solids.Meal;
using MedicineRow = Feeding.Models.Medications.Medicine;

namespace Feeding.Module.Tests.Web;

/// <summary>Clearing out for good what was deleted long ago.</summary>
public class ClearTests(Containers containers)
{
    private const string Clear = "files:clearDeleted";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<FeedingContext> ContextAsync(FeedingApp app) => app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
    private static DateTime Ago(double days) => DateTime.UtcNow.AddDays(-days);
    private static ClearDeletedRequest Sure(GetRecordsKeptResponse kept) => new() { Confirm = "DELETE", DeletedBefore = kept.DeletedBefore };

    private static SolidFood Food(string name, double? days) => new() { Name = name, IsDeleted = days is not null, DeletedAt = days is { } d ? Ago(d) : null };
    private static FeedingEntry Feed(string note, double? days) => new() { DateTime = Ago(90), IsBF = true, ClinicalComments = note, IsDeleted = days is not null, DeletedAt = days is { } d ? Ago(d) : null };
    private static MedicineRow Medicine(string name, double? days) => new() { Name = name, IntervalHours = 4, IsDeleted = days is not null, DeletedAt = days is { } d ? Ago(d) : null };
    private static MedicationDose Dose(double? days) => new() { AdministeredAt = Ago(90), IsDeleted = days is not null, DeletedAt = days is { } d ? Ago(d) : null };
    private static MealRow Meal(string name, double? days, params SolidFood[] of) => new() { Name = name, IsDeleted = days is not null, DeletedAt = days is { } d ? Ago(d) : null, Components = [.. of.Select(f => new MealComponent { Food = f })] };
    private static SolidFoodLog Eaten(SolidFood food, double? days, MealLog? with = null) => new() { Food = food, MealLog = with, LogDate = DateOnly.FromDateTime(Ago(90)), LoggedAt = Ago(90), IsDeleted = days is not null, DeletedAt = days is { } d ? Ago(d) : null };

    [Fact]
    public async Task What_was_deleted_long_ago_goes_and_whatever_is_still_pointed_to_stays()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.GiveAsync("feeding.clear");
        await using (var db = await ContextAsync(app))
        {
            db.AddRange(Feed("kept", null), Feed("lately, stays", 29), Feed("long ago", 31), Feed("nobody knows when, stays", 40));
            db.Add(new WeightMeasurement { DateTime = Ago(90), WeightGrams = 7850, FeedingEntry = Feed("weighed at, stays", 40) });
            db.Add(new WeightMeasurement { DateTime = Ago(90), WeightGrams = 7850, FeedingEntry = Feed("weighed at, both gone", 40), IsDeleted = true, DeletedAt = Ago(40) });
            db.AddRange(Food("unused", 40), Food("used, not deleted", null));
            db.Add(Eaten(Food("eaten, stays", 40), null));
            db.Add(Eaten(Food("eaten, deleted lately, stays", 40), 5));
            db.Add(Eaten(Food("eaten, both gone", 40), 40));
            db.Add(new FoodReaction { Description = "Hives", ReactionDate = DateOnly.FromDateTime(Ago(90)), ObservedAt = Ago(90), SuspectedFoods = [Food("reacted to, stays", 40)] });
            db.Add(new FoodPlan { Food = Food("planned, stays", 40), PlanDate = DateOnly.FromDateTime(Ago(-1)), MealType = MealType.Lunch });
            // Bread is kept, so flour is, so the dough made from flour is, though nothing points to that itself.
            var flour = Food("flour, stays", 40);
            db.Add(new SolidFoodHierarchy { Parent = Food("bread", null), Child = flour });
            db.Add(new SolidFoodHierarchy { Parent = Food("dough, stays", 40), Child = flour });
            db.Add(new SolidFoodHierarchy { Parent = Food("soup, both gone", 40), Child = Food("stock, both gone", 40) });
            db.AddRange(Meal("lunch, gone", 40, Food("fig, gone", 40)), Meal("deleted lately, stays", 5, Food("plum, stays", 40)));
            var brunch = Meal("eaten once, stays", 40, Food("oats, stays", 40));
            db.Add(new MealLog { Meal = brunch, LogDate = DateOnly.FromDateTime(Ago(90)), LoggedAt = Ago(90) });
            // The meal it was eaten as is deleted, and one food of it was brought back.
            var dinner = new MealLog { Meal = Meal("dinner, stays", 40), LogDate = DateOnly.FromDateTime(Ago(90)), LoggedAt = Ago(90), IsDeleted = true, DeletedAt = Ago(40) };
            db.Add(Eaten(Food("pea", null), null, dinner));
            db.AddRange(Medicine("unused", 40), Medicine("kept", null));
            foreach (var (name, dose) in ((string, double?)[])[("given, stays", null), ("given, deleted lately, stays", 5), ("given, both gone", 40)])
            {
                var medicine = Medicine(name, 40);
                medicine.Doses.Add(Dose(dose));
                db.Add(medicine);
            }

            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE \"FeedingEntries\" SET \"DeletedAt\" = NULL WHERE \"ClinicalComments\" LIKE 'nobody%'", Ct);
        }

        var kept = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        var said = kept.Kinds.Where(k => k.Clearable + k.Held > 0).ToDictionary(k => k.Name, k => (k.Clearable, k.Held));
        Assert.Equal(new Dictionary<string, (int, int)>
        {
            ["Feeds and nappies"] = (2, 1), ["Measurements"] = (1, 0), ["Doses"] = (1, 0), ["Foods eaten"] = (1, 0), ["Meals eaten"] = (0, 1), ["Meals"] = (1, 2), ["Foods"] = (5, 8), ["Medicines"] = (2, 2),
        }, said);
        var cleared = await api.PostAsync<ClearDeletedResponse>(Clear, Sure(kept));
        // What it said it would.
        Assert.Equal(said.Where(k => k.Value.Clearable > 0).Select(k => (k.Key, k.Value.Clearable)).Order(), cleared.Kinds.Select(k => (k.Name, k.Cleared)).Order());
        await using (var db = await ContextAsync(app))
        {
            Assert.Equal(["kept", "lately, stays", "nobody knows when, stays", "weighed at, stays"], (await db.FeedingEntries.IgnoreQueryFilters().Select(e => e.ClinicalComments!).ToListAsync(Ct)).Order());
            Assert.Equal(1, await db.Measurements.IgnoreQueryFilters().CountAsync(m => m.FeedingEntryId != null, Ct));
            Assert.DoesNotContain(await NamesAsync(db.SolidFoods.Select(f => f.Name)), n => n.EndsWith("gone", StringComparison.Ordinal) || n == "unused");
            Assert.Equal(11, await db.SolidFoods.IgnoreQueryFilters().CountAsync(Ct));
            Assert.Equal(["dinner, stays", "deleted lately, stays", "eaten once, stays"], await NamesAsync(db.Meals.OrderBy(m => m.Name == "dinner, stays" ? 0 : 1).ThenBy(m => m.Name).Select(m => m.Name)));
            Assert.Equal(["given, deleted lately, stays", "given, stays", "kept"], (await NamesAsync(db.Medicines.Select(m => m.Name))).Order());
            Assert.Equal(2, await db.MedicationDoses.IgnoreQueryFilters().CountAsync(Ct));
            Assert.Equal((1, 1), (await db.FoodReactions.CountAsync(Ct), await db.FoodReactions.IgnoreQueryFilters().SelectMany(r => r.SuspectedFoods).CountAsync(Ct)));
        }

        Assert.All((await api.GetAsync<GetRecordsKeptResponse>("files/kept")).Kinds, k => Assert.Equal(0, k.Clearable));
        Assert.Empty((await api.PostAsync<ClearDeletedResponse>(Clear, Sure(kept))).Kinds);

        static async Task<List<string>> NamesAsync(IQueryable<string> names) => await names.IgnoreQueryFilters().ToListAsync(Ct);
    }

    /// <summary>It can't be undone, so that it was done is kept: by whom, when and how much.</summary>
    [Fact]
    public async Task Who_cleared_what_out_is_kept_and_a_second_press_says_there_was_nothing()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        await app.GiveAsync("feeding.clear", "sam");
        await using var db = await ContextAsync(app);
        db.AddRange(Feed("long ago", 40), Feed("long ago too", 40), Food("Kiwi", 40));
        await db.SaveChangesAsync(Ct);
        const string Page = "/feeding/files/clear";
        var page = await browser.PageAsync(Page);
        Assert.Empty((await api.GetAsync<GetRecordsKeptResponse>("files/kept")).Cleared);
        using var done = await browser.SubmitAsync(page, "clear", ("confirm", "DELETE"));
        Assert.Contains("3 cleared out for good", Browsing.Words(await browser.PageAsync(done.Headers.Location!.OriginalString)));
        using var twice = await browser.SubmitAsync(page, "clear", ("confirm", "DELETE"));
        var second = Browsing.Words(await browser.PageAsync(twice.Headers.Location!.OriginalString));
        Assert.DoesNotContain("0 cleared out", second);
        Assert.Contains("There was nothing left to clear out", second);
        // Who did is for those who may.
        Assert.Empty((await api.GetAsync<GetRecordsKeptResponse>("files/kept")).Cleared);
        Assert.DoesNotContain("ClearedOut", await api.GetStringAsync("/feeding/v1/files/export?kind=1", Ct));
        await app.GiveAsync("feeding.clear");
        Assert.Contains("ClearedOut", await api.GetStringAsync("/feeding/v1/files/export?kind=1", Ct));
        // Kept by a later version, which said more: going back to this one still reads it.
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("""UPDATE feeding."AppSettings" SET "Value" = chr(123) || '"later": 1, ' || substr("Value", 2) WHERE "Key" LIKE 'ClearedOut:%'""", Ct));
        var once = Assert.Single((await api.GetAsync<GetRecordsKeptResponse>("files/kept")).Cleared);
        Assert.Equal("sam", once.By, ignoreCase: true);
        Assert.True(DateTime.UtcNow - once.Time.ToDateTime() < TimeSpan.FromMinutes(1));
        Assert.Equal([("Feeds and nappies", 2), ("Foods", 1)], once.Kinds.Select(k => (k.Name, k.Cleared)).Order());
        Assert.Matches("(?i)Cleared out before.*by sam.*2 feeds and nappies, 1 foods", Browsing.Words(await browser.PageAsync(Page)));
    }

    /// <summary>What someone was given while they were an adult isn't enough once they're not.</summary>
    [Fact]
    public async Task Only_an_adult_even_who_was_given_it()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var child = await app.ApiAsync("child");
        using (await child.GetAsync("/v1/assistants", Ct)) { }
        await app.GiveAsync("feeding", "test-child");
        await app.GiveAsync("feeding.log", "test-child");
        await app.GiveAsync("feeding.clear", "test-child");
        // What they were given does count.
        Assert.Equal(HttpStatusCode.OK, await child.StatusAsync(HttpMethod.Post, "feeds", new Feed { Breast = true }));
        Assert.Equal(HttpStatusCode.Forbidden, await child.StatusAsync(HttpMethod.Post, Clear, new ClearDeletedRequest { Confirm = "DELETE", DeletedBefore = Ago(31).ToTimestamp() }));
    }

    [Fact]
    public async Task All_of_it_goes_or_none()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.GiveAsync("feeding.clear");
        await using var db = (await ContextAsync(app)).AsTheOwner(app.Services, "feeding");
        db.AddRange(Feed("long ago", 40), Medicine("unused", 40));
        await db.SaveChangesAsync(Ct);
        // The last kind there is.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION feeding.no() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''no''; END';
            CREATE TRIGGER no BEFORE DELETE ON feeding."Medicines" FOR EACH ROW EXECUTE FUNCTION feeding.no();
            """, Ct);
        var kept = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        Assert.Equal(HttpStatusCode.InternalServerError, await api.StatusAsync(HttpMethod.Post, Clear, Sure(kept)));
        Assert.Equal(1, await db.FeedingEntries.IgnoreQueryFilters().CountAsync(Ct));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER no ON feeding.\"Medicines\"", Ct);
        Assert.Equal(2, (await api.PostAsync<ClearDeletedResponse>(Clear, Sure(kept))).Kinds.Count);
        Assert.Equal(0, await db.FeedingEntries.IgnoreQueryFilters().CountAsync(Ct));
    }

    [Fact]
    public async Task A_medicine_given_while_its_being_cleared_out_stays()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.GiveAsync("feeding.clear");
        await using var db = await ContextAsync(app);
        var medicine = Medicine("Paracetamol", 40);
        db.Add(medicine);
        await db.SaveChangesAsync(Ct);
        var kept = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        Assert.Equal(1, kept.Kinds.Single(k => k.Name == "Medicines").Clearable);
        // Written and not finished when the clearing starts, which has to wait for it.
        await using var giving = await db.Database.BeginTransactionAsync(Ct);
        db.Add(new MedicationDose { MedicineId = medicine.Id, AdministeredAt = Ago(0) });
        await db.SaveChangesAsync(Ct);
        var clearing = api.PostAsync<ClearDeletedResponse>(Clear, Sure(kept));
        await Task.Delay(500, Ct);
        Assert.False(clearing.IsCompleted);
        await giving.CommitAsync(Ct);
        Assert.Empty((await clearing).Kinds);
        Assert.Equal(1, await db.MedicationDoses.CountAsync(Ct));
    }

    [Fact]
    public async Task Only_with_the_word_and_thirty_days_and_never_by_an_assistant()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.GiveAsync("feeding.clear");
        await using var db = await ContextAsync(app);
        db.AddRange(Feed("long ago", 40), Feed("lately", 20));
        await db.SaveChangesAsync(Ct);
        var kept = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        foreach (var word in (string[])["", "delete", "DELETE ALL", "yes"]) Assert.Equal("Type DELETE.", Assert.Single(await api.RefusedAsync(HttpMethod.Post, Clear, new ClearDeletedRequest { Confirm = word, DeletedBefore = kept.DeletedBefore }), f => f.Key == "confirm").Value);
        Assert.Contains("30 days", (await api.RefusedAsync(HttpMethod.Post, Clear, new ClearDeletedRequest { Confirm = "DELETE" }))["deleted_before"]);
        Assert.Contains("30 days", (await api.RefusedAsync(HttpMethod.Post, Clear, new ClearDeletedRequest { Confirm = "DELETE", DeletedBefore = Ago(10).ToTimestamp() }))["deleted_before"]);
        using var assistant = await app.AssistantAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await assistant.StatusAsync(HttpMethod.Post, Clear, Sure(kept)));
        // Nor could a tool, if there were one.
        Assert.False(new FeedingModule().Info.Permissions!.Single(p => p.Id == "feeding.clear").Assistants);
        Assert.Equal(2, await db.FeedingEntries.IgnoreQueryFilters().CountAsync(Ct));
    }

    [Fact]
    public async Task The_page_says_how_many_of_each_and_is_only_for_who_may()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        const string Page = "/feeding/files/clear";
        // Nobody has it until they're given it, an adult neither.
        using (var no = await browser.GetAsync(Page, Ct)) Assert.Equal(HttpStatusCode.Forbidden, no.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await api.StatusAsync(HttpMethod.Post, Clear, new ClearDeletedRequest { Confirm = "DELETE", DeletedBefore = Ago(31).ToTimestamp() }));
        await app.GiveAsync("feeding.clear", "sam");
        Assert.Contains("Nothing was deleted over 30 days ago", Browsing.Words(await browser.PageAsync(Page)));
        await using var db = await ContextAsync(app);
        db.AddRange(Feed("long ago", 40), Feed("long ago too", 40), Feed("kept", null));
        db.Add(Eaten(Food("Egg", 40), null));
        db.Add(Food("Kiwi", 40));
        await db.SaveChangesAsync(Ct);

        Assert.Contains($"href=\"{Page}\"", await browser.PageAsync("/feeding/files"));
        var page = await browser.PageAsync(Page);
        Assert.Matches(@"Feeds and nappies\s+2 to clear out", Browsing.Words(page));
        Assert.Matches(@"Foods\s+1 more stays: something kept still points to it\s+1 to clear out", Browsing.Words(page));
        using var wrong = await browser.SubmitAsync(page, "clear", ("confirm", "delete"));
        var again = await wrong.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Type DELETE.", Browsing.Words(again));
        Assert.Contains("aria-invalid=\"true\"", again);
        Assert.Equal(3, await db.FeedingEntries.IgnoreQueryFilters().CountAsync(Ct));
        using var done = await browser.SubmitAsync(again, "clear", ("confirm", "DELETE"));
        Assert.Contains("3 cleared out for good", Browsing.Words(await browser.PageAsync(done.Headers.Location!.OriginalString)));
        Assert.Equal(1, await db.FeedingEntries.IgnoreQueryFilters().CountAsync(Ct));

        await AccessTests.LeaveAsync(app, browser, "feeding.log");
        Assert.DoesNotContain(Page, await browser.PageAsync("/feeding/files"));
        using var refused = await browser.GetAsync(Page, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }
}
