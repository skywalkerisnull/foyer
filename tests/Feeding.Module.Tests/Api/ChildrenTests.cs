using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Web;
using Feeding.Data;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Feeding.Module.Tests.Api;

/// <summary>Whose a record is, by the API: known, or refused, and never another's.</summary>
public class ChildrenTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The first child, and one added after.</summary>
    internal static async Task<int> SecondAsync(HttpClient api, string name = "Second") => (await api.PostAsync<Baby>("babies", new Baby { Name = name, ClientId = Rest.NewId() })).Id;

    internal static async Task PutAwayAsync(HttpClient api, int id)
    {
        var away = await api.GetAsync<Baby>($"baby?baby_id={id}");
        away.PutAway = true;
        Assert.True((await api.PutAsync<Baby>($"baby?baby_id={id}", away)).PutAway);
    }

    private static IEnumerable<MethodDescriptor> Methods() => typeof(TodayReflection).Assembly.GetTypes().Where(t => t.Name.EndsWith("Reflection", StringComparison.Ordinal))
        .Select(t => (FileDescriptor)t.GetProperty("Descriptor")!.GetValue(null)!).SelectMany(f => f.Services).SelectMany(s => s.Methods);

    /// <summary>A method that forgot would answer for no child, or, worse, be thought to be about one.</summary>
    [Fact]
    public async Task Every_method_says_whose_or_is_known_to_need_nobody()
    {
        var none = Module.Api.WhoseInterceptor.AboutNoChild;
        Assert.Equal(none.Select(d => d.Name).Order(), Methods().Where(m => m.InputType.FindFieldByName("baby_id") is null).Select(m => m.InputType.Name).Order());
        Assert.All(Methods().Where(m => !none.Contains(m.InputType)), m => Assert.Equal(FieldType.Int32, m.InputType.FindFieldByName("baby_id").FieldType));

        // And each asks: nothing is left to a service that wasn't given the interceptor. An unknown child is refused before anything else is looked at.
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        List<string> wrong = [];
        foreach (var method in Methods().Where(m => !none.Contains(m.InputType)))
        {
            var rule = method.GetOptions().GetExtension(Google.Api.AnnotationsExtensions.Http);
            var (verb, path) = rule.PatternCase switch
            {
                Google.Api.HttpRule.PatternOneofCase.Get => (HttpMethod.Get, rule.Get), Google.Api.HttpRule.PatternOneofCase.Post => (HttpMethod.Post, rule.Post),
                Google.Api.HttpRule.PatternOneofCase.Put => (HttpMethod.Put, rule.Put), _ => (HttpMethod.Delete, rule.Delete),
            };
            path = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]*\}", "1");
            using var ask = new HttpRequestMessage(verb, $"feeding{path}{(rule.Body == "*" ? "" : "?baby_id=99")}");
            if (rule.Body.Length > 0) ask.Content = new StringContent(rule.Body == "*" ? """{"babyId":99}""" : "{}", Encoding.UTF8, "application/json");
            using var answer = await api.SendAsync(ask, Ct);
            var text = await answer.Content.ReadAsStringAsync(Ct);
            if (answer.StatusCode != HttpStatusCode.NotFound || !text.Contains("Child not found", StringComparison.Ordinal)) wrong.Add($"{method.Name}: {(int)answer.StatusCode} {text}");
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public async Task Left_out_its_the_only_child_and_with_two_its_refused()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1) });
        var second = await SecondAsync(api);
        foreach (var (method, path, body) in new (HttpMethod, string, IMessage?)[]
        {
            (HttpMethod.Get, "feeds", null), (HttpMethod.Get, $"feeds/{feed.Id}", null), (HttpMethod.Get, "medicines", null), (HttpMethod.Get, "foods", null), (HttpMethod.Get, "today?time_zone=UTC", null), (HttpMethod.Get, "baby", null),
            (HttpMethod.Post, "feeds", new Feed { Breast = true }), (HttpMethod.Post, "sleeps:start", new StartSleepRequest()), (HttpMethod.Put, "baby", new Baby { Name = "Whose?" }), (HttpMethod.Delete, $"feeds/{feed.Id}", null),
        }) Assert.Equal("Say which child.", (await api.RefusedAsync(method, path, body))["baby_id"]);
        // What's about them all still answers.
        Assert.Equal([1, second], (await api.GetAsync<ListBabiesResponse>("babies")).Babies.Select(b => b.Id));
        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(HttpMethod.Get, "food-kinds"));
        // One put away still has records, so it's still to be said.
        await PutAwayAsync(api, second);
        foreach (var path in (string[])["feeds", "sleeps"]) Assert.Equal("Say which child.", (await api.RefusedAsync(HttpMethod.Get, path))["baby_id"]);
        Assert.Equal(feed.Id, Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds).Id);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);
    }

    /// <summary>Said where it isn't read, it would be as if nobody had said, and another child's.</summary>
    [Fact]
    public async Task A_child_said_in_the_wrong_place_is_refused()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        foreach (var said in (string[])["baby_id=99", "babyId=99", "baby_id=1"]) Assert.Equal(["baby_id"], (await api.RefusedAsync(HttpMethod.Post, $"sleeps:start?{said}", new StartSleepRequest())).Keys);
        var second = await SecondAsync(api);
        await PutAwayAsync(api, second);
        Assert.Equal(["baby_id"], (await api.RefusedAsync(HttpMethod.Post, $"sleeps:start?baby_id={second}", new StartSleepRequest())).Keys);
        using var inside = await api.PostAsync("feeding/v1/feeds", new StringContent($$"""{"breast":true,"babyId":{{second}}}""", Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, inside.StatusCode);
        foreach (var baby in (int[])[1, second])
        {
            Assert.Empty((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={baby}")).Feeds);
            Assert.Empty((await api.GetAsync<ListSleepsResponse>($"sleeps?baby_id={baby}")).Sleeps);
        }
    }

    /// <summary>Twins eat together: at the same moment, the same food, and still each their own.</summary>
    [Fact]
    public async Task What_two_children_ate_at_one_moment_is_two_sittings()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await SecondAsync(api);
        var pear = (await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Pear", Tier = FoodTier.Ingredient })).Id;
        var oats = (await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Oats", Tier = FoodTier.Ingredient })).Id;
        var time = Rest.Ago(3);
        async Task<string> AteAsync(int baby, params int[] foods) => (await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { BabyId = baby, Time = time, TimeZone = Sydney, MealOfDay = MealOfDay.Lunch, FoodIds = { foods } })).Servings[0].Id;
        var (first, others) = (await AteAsync(1, pear, oats), await AteAsync(second, pear, oats));
        async Task<int> EatenAsync(int baby, string id) => (await api.GetAsync<Sitting>($"sittings/{id}?baby_id={baby}")).Servings.Count;
        Assert.Equal((2, 2), (await EatenAsync(1, first), await EatenAsync(second, others)));
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"sittings/{others}?baby_id=1"));

        // Changed for one, it isn't for the other.
        var was = await api.GetAsync<Sitting>($"sittings/{first}?baby_id=1");
        await api.PutAsync<Sitting>($"sittings/{first}", new UpdateSittingRequest { BabyId = 1, Version = was.Version, Time = was.Time, TimeZone = Sydney, MealOfDay = MealOfDay.Dinner, FoodIds = { pear } });
        var theirs = await api.GetAsync<Sitting>($"sittings/{others}?baby_id={second}");
        Assert.Equal((2, MealOfDay.Lunch), (theirs.Servings.Count, theirs.MealOfDay));

        // Nor deleted, nor brought back.
        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(HttpMethod.Delete, $"sittings/{others}?baby_id={second}"));
        Assert.Equal(1, await EatenAsync(1, was.Servings.Single(o => o.Foods[0].FoodId == pear).Id));
        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(HttpMethod.Post, $"sittings/{others}:restore?baby_id={second}"));
        Assert.Equal((1, 2), (await EatenAsync(1, was.Servings.Single(o => o.Foods[0].FoodId == pear).Id), await EatenAsync(second, others)));
    }

    /// <summary>What one reacted to is asked about before it's planned for them, and is an ordinary food to the other.</summary>
    [Fact]
    public async Task A_reaction_is_one_childs()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await SecondAsync(api);
        var egg = (await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Egg", Tier = FoodTier.Ingredient })).Id;
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}&baby_id=1", new Reaction { Time = Rest.Ago(2), Severity = ReactionSeverity.Mild, Description = "Hives", FoodIds = { egg } });
        async Task<FoodState> StateAsync(int baby) => (await api.GetAsync<Food>($"foods/{egg}?time_zone={Sydney}&baby_id={baby}")).State;
        Assert.Equal((FoodState.Reacted, true), (await StateAsync(1), await StateAsync(second) != FoodState.Reacted));
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        var plan = new PlannedMeal { Date = $"{day:yyyy-MM-dd}", MealOfDay = MealOfDay.Lunch, Items = { new PlannedItem { FoodId = egg } } };
        Assert.Contains("even_if_reacted", (await api.RefusedAsync(HttpMethod.Put, "plans?baby_id=1", plan)).Keys);
        Assert.False((await api.PutAsync<PlannedMeal>($"plans?baby_id={second}", plan)).Items[0].Reacted);
    }

    /// <summary>What the page of one child can't do to another's record, whatever number it's sent.</summary>
    [Fact]
    public async Task Anothers_record_isnt_there()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await SecondAsync(api);
        var medicine = await api.PostAsync<Medicine>("medicines?baby_id=1", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        var egg = (await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Egg", Tier = FoodTier.Ingredient })).Id;
        IReadOnlyList<(string Path, IMessage Kept)> all =
        [
            ("feeds", await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Breast = true })), ("nappies", await api.PostAsync<Nappy>("nappies?baby_id=1", new Nappy { Wet = NappySize.Small })),
            ("sleeps", await api.PostAsync<Sleep>("sleeps?baby_id=1", new Sleep { StartTime = Rest.Ago(3), EndTime = Rest.Ago(2) })), ("doses", await api.PostAsync<Dose>("doses?baby_id=1", new Dose { MedicineId = medicine.Id })),
            ("measurements", await api.PostAsync<Measurement>("measurements?baby_id=1", new Measurement { WeightKg = 6 })), ("events", await api.PostAsync<Event>("events?baby_id=1", new Event { Title = "First laugh", Category = EventCategory.Milestone })),
            ("reactions", await api.PostAsync<Reaction>("reactions?time_zone=UTC&baby_id=1", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg } })),
            ("servings", Assert.Single((await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { BabyId = 1, FoodIds = { egg }, TimeZone = Sydney })).Servings)),
        ];
        foreach (var (path, kept) in all)
        {
            var id = kept.Descriptor.FindFieldByName("id").Accessor.GetValue(kept);
            foreach (var (method, at) in new[] { (HttpMethod.Get, ""), (HttpMethod.Put, ""), (HttpMethod.Delete, ""), (HttpMethod.Post, ":restore") })
                Assert.True(await api.StatusAsync(method, $"{path}/{id}{at}?time_zone=UTC&baby_id={second}", method == HttpMethod.Put ? kept : null) == HttpStatusCode.NotFound, $"{method} {path}{at}");
            Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(HttpMethod.Get, $"{path}/{id}?baby_id=1"));
            Assert.DoesNotContain("\"id\"", await api.GetStringAsync($"feeding/v1/{path}?baby_id={second}{(path == "servings" ? $"&first={DateTime.UtcNow.AddDays(-2):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}" : "")}", Ct), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_client_id_used_for_one_child_is_refused_for_another()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        var (second, once) = (await SecondAsync(api), Rest.NewId());
        var egg = (await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Egg", Tier = FoodTier.Ingredient })).Id;
        var feed = new Feed { Breast = true, ClientId = once };
        var made = await api.PostAsync<Feed>("feeds?baby_id=1", feed);
        Assert.Equal(made.Id, (await api.PostAsync<Feed>("feeds?baby_id=1", feed)).Id);
        Assert.Equal(["client_id"], (await api.RefusedAsync(HttpMethod.Post, $"feeds?baby_id={second}", feed)).Keys);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { BabyId = 1, ClientId = once });
        Assert.Equal(["client_id"], (await api.RefusedAsync(HttpMethod.Post, "sleeps:start", new StartSleepRequest { BabyId = second, ClientId = once })).Keys);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { BabyId = 1, ClientId = once, FoodIds = { egg }, TimeZone = Sydney });
        Assert.Equal(["client_id"], (await api.RefusedAsync(HttpMethod.Post, "servings", new CreateServingsRequest { BabyId = second, ClientId = once, FoodIds = { egg }, TimeZone = Sydney })).Keys);
        await api.PostAsync<Conversation>("lumen:ask", new AskRequest { BabyId = 1, ClientId = once, Text = "How many?", TimeZone = Sydney });
        Assert.Equal(["client_id"], (await api.RefusedAsync(HttpMethod.Post, "lumen:ask", new AskRequest { BabyId = second, ClientId = once, Text = "How many?", TimeZone = Sydney })).Keys);
    }

    /// <summary>Where a mistake is dangerous: what one child was given says nothing about the other.</summary>
    [Fact]
    public async Task Medicines_reactions_sleep_and_formula_go_by_one_childs_records()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var second = await SecondAsync(api);
        var medicine = await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        var drops = await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", new Medicine { Name = "Vitamin D", IntervalHours = 20, Active = true });
        var egg = (await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Egg", Tier = FoodTier.Ingredient, Allergen = true })).Id;
        await api.PostAsync<Dose>("doses?baby_id=1", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(1) });
        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Formula = true, FormulaMl = 90, VitaminD = true });
        await api.PostAsync<Measurement>("measurements?baby_id=1", new Measurement { WeightKg = 6 });
        await api.PostAsync<Reaction>("reactions?time_zone=UTC&baby_id=1", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg } });
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { BabyId = 1 });
        await api.PutAsync<FormulaSettings>("formula-guide/settings?baby_id=1", new FormulaSettings { FeedsPerDay = 5, RoundToMl = 10 });

        foreach (var (baby, theirs) in new[] { (1, true), (second, false), (1, true) })
        {
            var today = await api.GetAsync<GetTodayResponse>($"today?time_zone=UTC&baby_id={baby}");
            var state = theirs ? MedicineState.Waiting : MedicineState.Safe;
            Assert.Equal((theirs, theirs, theirs ? 1 : 0), (today.VitaminD, today.CurrentSleep is not null, today.Feeds));
            Assert.All(today.Medicines, m => Assert.Equal(state, m.Status.State));
            Assert.All((await api.GetAsync<ListMedicinesResponse>($"medicines?baby_id={baby}")).Medicines, m => Assert.Equal(state, m.Status.State));
            Assert.Equal(state, (await api.GetAsync<Medicine>($"medicines/{medicine.Id}?baby_id={baby}")).Status.State);
            foreach (var id in (int[])[medicine.Id, drops.Id]) Assert.Equal(!theirs, (await api.GetAsync<GetDoseCheckResponse>($"doses:check?medicine_id={id}&baby_id={baby}")).Fine);
            Assert.Equal(theirs, (await api.GetAsync<Food>($"foods/{egg}?time_zone=UTC&baby_id={baby}")).State == FoodState.Reacted);
            Assert.Equal(theirs, (await api.GetAsync<ListFoodsResponse>($"foods?time_zone=UTC&baby_id={baby}")).Foods.Single(f => f.Id == egg).State == FoodState.Reacted);
            var guide = await api.GetAsync<FormulaGuide>($"formula-guide?baby_id={baby}");
            Assert.Equal((theirs ? 6d : 0, theirs), (guide.WeightKg, guide.Settings.FeedsPerDay == 5));
            Assert.Equal(theirs ? 1 : 0, (await api.GetAsync<GetGrowthResponse>($"charts/growth?time_zone=UTC&baby_id={baby}")).Points.Count);
        }

        // The other's own dose is theirs alone, and only their sleep ends.
        await api.PostAsync<Dose>($"doses?only_if_due=true&baby_id={second}", new Dose { MedicineId = medicine.Id });
        Assert.Equal(1, (await api.GetAsync<Medicine>($"medicines/{medicine.Id}?baby_id={second}")).Status.DosesInPeriod);
        Assert.Equal(1, (await api.GetAsync<Medicine>($"medicines/{medicine.Id}?baby_id=1")).Status.DosesInPeriod);
        var nap = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { BabyId = second });
        await api.PostAsync<Sleep>($"sleeps/{nap.Id}:end?baby_id={second}");
        Assert.NotNull((await api.GetAsync<GetTodayResponse>("today?time_zone=UTC&baby_id=1")).CurrentSleep);
        Assert.Null((await api.GetAsync<GetTodayResponse>($"today?time_zone=UTC&baby_id={second}")).CurrentSleep);
    }

    [Fact]
    public async Task There_is_always_a_child_and_one_with_records_is_put_away_not_deleted()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Delete, "babies/1"));
        Assert.Equal(["name"], (await api.RefusedAsync(HttpMethod.Post, "babies", new Baby())).Keys);
        var sent = new Baby { Name = "Second", ClientId = Rest.NewId(), BirthDate = DateTime.UtcNow.AddDays(-9).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
        var second = await api.PostAsync<Baby>("babies", sent);
        Assert.Equal(second.Id, (await api.PostAsync<Baby>("babies", sent)).Id);
        // Someone else's details can't be saved over theirs.
        Assert.Equal(["id"], (await api.RefusedAsync(HttpMethod.Put, "baby?baby_id=1", second)).Keys);
        await api.SendAsync<DeleteBabyResponse>(HttpMethod.Delete, $"babies/{second.Id}");
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"feeds?baby_id={second.Id}"));
        // With one left there's nothing to say again.
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true });
        Assert.Contains((await api.GetAsync<ListBabiesResponse>("babies?show_deleted=true")).Babies, b => b.Id == second.Id && b.Deleted);
        await api.PostAsync<Baby>($"babies/{second.Id}:restore");
        // Deleted records count: they can be restored.
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{feed.Id}?baby_id=1");
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Delete, "babies/1"));
        var first = await api.GetAsync<Baby>("baby?baby_id=1");
        first.PutAway = true;
        await api.PutAsync<Baby>("baby?baby_id=1", first);
        // And now the other is the only one shown, and stays.
        var last = await api.GetAsync<Baby>($"baby?baby_id={second.Id}");
        last.PutAway = true;
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Put, $"baby?baby_id={second.Id}", last));
    }

    /// <summary>A form for a child is on its way while someone else deletes them: it's refused, and not kept where nobody sees it.</summary>
    /// <summary>The name is all there is to tell them apart by.</summary>
    [Fact]
    public async Task Two_children_cant_have_one_name()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var refused = await api.RefusedAsync(HttpMethod.Post, "babies", new Baby { Name = " wREN  ", ClientId = Rest.NewId() });
        Assert.Contains("already a child called Wren", refused["name"], StringComparison.Ordinal);
        var second = await SecondAsync(api, "Jay");
        var jay = await api.GetAsync<Baby>($"baby?baby_id={second}");
        jay.Name = "Wren";
        Assert.Equal(["name"], (await api.RefusedAsync(HttpMethod.Put, $"baby?baby_id={second}", jay)).Keys);
        // Its own name is no other's, and one that's deleted has left theirs free, but isn't brought back to share it.
        (jay.Name, jay.Notes) = ("Jay", "Eczema");
        await api.PutAsync<Baby>($"baby?baby_id={second}", jay);
        await api.SendAsync<DeleteBabyResponse>(HttpMethod.Delete, $"babies/{second}");
        await SecondAsync(api, "Jay");
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Post, $"babies/{second}:restore"));
    }

    [Fact]
    public async Task Nothing_is_recorded_of_a_child_being_deleted()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await SecondAsync(api);
        await using var data = NpgsqlDataSource.Create(app.Tables);
        await using var other = await data.OpenConnectionAsync(Ct);
        await using var deleting = await other.BeginTransactionAsync(Ct);
        // As DeleteBaby does, between finding no records and being done.
        await using (var gone = new NpgsqlCommand($"SELECT 1 FROM \"Babies\" WHERE \"Id\" = {second} FOR UPDATE; UPDATE \"Babies\" SET \"IsDeleted\" = true WHERE \"Id\" = {second}", other, deleting)) await gone.ExecuteNonQueryAsync(Ct);
        var sent = api.StatusAsync(HttpMethod.Post, $"feeds?baby_id={second}", new Feed { Breast = true });
        // Until it waits for that.
        await using var waits = data.CreateCommand("SELECT count(*) FROM pg_locks l JOIN pg_stat_activity a USING (pid) WHERE NOT l.granted AND a.datname = current_database()");
        for (var tries = 0; !sent.IsCompleted && (long)(await waits.ExecuteScalarAsync(Ct))! == 0; tries++)
        {
            Assert.True(tries < 200, "It never came to the child.");
            await Task.Delay(50, Ct);
        }

        Assert.False(sent.IsCompleted);
        await deleting.CommitAsync(Ct);
        Assert.Equal(HttpStatusCode.NotFound, await sent);
        await using var kept = data.CreateCommand($"SELECT count(*) FROM \"FeedingEntries\" WHERE \"BabyId\" = {second}");
        Assert.Equal(0L, await kept.ExecuteScalarAsync(Ct));
    }

    /// <summary>Told apart, or a brother's illness would be this child's.</summary>
    [Fact]
    public async Task Lumen_can_tell_another_child_from_the_baby()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wrenlock" });
        await SecondAsync(api, "Jaybird");
        await api.PostAsync<Event>("events?baby_id=1", new Event { Title = "Jaybird had a seizure, Wrenlock is fine", Category = EventCategory.Medical });
        model.Uses("get_events", new { }).Says("No.").Says("No.");
        var id = (await api.PostAsync<Conversation>("lumen:ask", new AskRequest { BabyId = 1, TimeZone = Sydney, ClientId = Rest.NewId(), Text = "Did the baby have a seizure?" })).Summary.Id;
        while ((await api.GetAsync<Conversation>($"lumen/conversations/{id}?time_zone={Sydney}&baby_id=1")).Answering is not null) await Task.Delay(100, Ct);
        var sent = string.Concat(model.Asked.Select(a => a.ToJsonString()));
        Assert.Contains("another child had a seizure, the baby is fine", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("the baby had a seizure", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("Jaybird", sent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Wrenlock", sent, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Written out of any request, side by side: each is told of its own child, and neither of the other's name.</summary>
    [Fact]
    public async Task Lumen_answers_about_two_children_at_once()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wrenlock" });
        var second = await SecondAsync(api, "Jaybird");
        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Formula = true, FormulaMl = 111 });
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, FormulaMl = 222 });
        model.Says("One.").Says("Two.");
        var asked = await Task.WhenAll(new[] { 1, second }.Select(async baby => (Baby: baby, (await api.PostAsync<Conversation>("lumen:ask", new AskRequest { BabyId = baby, TimeZone = Sydney, ClientId = Rest.NewId(), Text = $"About {(baby == 1 ? 111 : 222)}: do Wrenlock and Jaybird eat enough?", Subject = new() { Range = LumenRange.Week } })).Summary.Id)));
        foreach (var (baby, id) in asked)
        {
            Conversation now;
            do
            {
                await Task.Delay(100, Ct);
                now = await api.GetAsync<Conversation>($"lumen/conversations/{id}?time_zone={Sydney}&baby_id={baby}");
            }
            while (now.Answering is not null);
            Assert.False(now.Unfinished);
            Assert.Equal(2, now.Messages.Count);
            Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"lumen/conversations/{id}?time_zone={Sydney}&baby_id={(baby == 1 ? second : 1)}"));
            Assert.Equal(id, Assert.Single((await api.GetAsync<ListConversationsResponse>($"lumen/conversations?baby_id={baby}")).Conversations).Id);
        }

        foreach (var sent in model.Asked.Select(a => a.ToJsonString()))
        {
            Assert.DoesNotContain("Wrenlock", sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Jaybird", sent, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<string> FileAsync(HttpClient api, string more) => await api.GetStringAsync($"feeding/v1/files/export?kind={(int)FileKind.Everything}&time_zone=UTC{more}", Ct);

    private static async Task<(HttpStatusCode Status, string Text)> BringAsync(HttpClient api, string file, string more = "")
    {
        using var content = new StringContent(file, Encoding.UTF8, "application/json");
        using var response = await api.PostAsync($"feeding/v1/files:import?save=true{more}", content, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_file_of_everything_has_every_child_and_is_brought_back_to_the_right_one()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await SecondAsync(api);
        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Formula = true, FormulaMl = 111 });
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, FormulaMl = 222 });
        var file = await FileAsync(api, "&baby_id=1");
        Assert.Equal(2, JsonNode.Parse(file)!["babies"]!.AsArray().Count);
        Assert.Contains("111", file);
        Assert.Contains("222", file);
        // A table is one child's.
        var table = await api.GetStringAsync($"feeding/v1/files/export?kind={(int)FileKind.Feeds}&time_zone=UTC&baby_id={second}", Ct);
        Assert.Contains("222", table);
        Assert.DoesNotContain("111", table);
        // Brought back, nothing is there twice, and nothing changes sides.
        foreach (var baby in (int[])[1, second])
        {
            var (status, text) = await BringAsync(api, file, $"&baby_id={baby}");
            Assert.True(status == HttpStatusCode.OK, text);
            Assert.Equal(baby == 1 ? 111 : 222, Assert.Single((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={baby}")).Feeds).FormulaMl);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await BringAsync(api, file)).Status);

        // One in it that doesn't say whose it is isn't anybody's, and nothing of it is brought in quietly.
        var unsaid = JsonNode.Parse(file)!;
        unsaid["feedingEntries"]!.AsArray().Add(JsonNode.Parse("""{"DateTime":"2026-12-20T14:30:00Z","IsIF":true,"AmountFormula":"60"}"""));
        Assert.Contains("of another child", (await BringAsync(api, unsaid.ToJsonString(), "&baby_id=1")).Text, StringComparison.Ordinal);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1&show_deleted=true")).Feeds);

        // Nor is one of the other's that can't be read said to be this one's, or one that was deleted said at all.
        var broken = JsonNode.Parse(file)!;
        broken["feedingEntries"]!.AsArray().Add(JsonNode.Parse($$"""{"DateTime":"someday","BabyId":{{second}}}"""));
        broken["feedingEntries"]!.AsArray().Add(JsonNode.Parse("""{"DateTime":"someday","BabyId":1,"IsDeleted":true}"""));
        Assert.DoesNotContain("can't be read", (await BringAsync(api, broken.ToJsonString(), "&baby_id=1")).Text, StringComparison.Ordinal);
        var wrong = Assert.Single(Google.Protobuf.JsonParser.Default.Parse<ImportRecordsResponse>((await BringAsync(api, broken.ToJsonString(), $"&baby_id={second}")).Text).Problems);
        Assert.Equal(("Feeds and nappies", "Something in it can't be read"), (wrong.Table, wrong.Reason));
    }

    /// <summary>From before there were several children it doesn't say whose it is, but the numbers of its records may.</summary>
    [Fact]
    public async Task A_file_of_another_child_here_is_refused_though_it_doesnt_say_so()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { ClientId = Rest.NewId(), Formula = true, FormulaMl = 111 });
        await api.PostAsync<Measurement>("measurements", new Measurement { ClientId = Rest.NewId(), WeightKg = 6 });
        var file = JsonNode.Parse(await FileAsync(api, ""))!.AsObject();
        file.Remove("babies");
        foreach (var row in file.Where(p => p.Value is JsonArray).SelectMany(p => p.Value!.AsArray()).OfType<JsonObject>()) row.Remove("BabyId");
        var second = await SecondAsync(api);
        foreach (var save in (string[])["false", "true"])
        {
            using var answer = await api.PostAsync($"feeding/v1/files:import?save={save}&baby_id={second}", new StringContent(file.ToJsonString(), Encoding.UTF8, "application/json"), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            Assert.Contains("about another child here", await answer.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Empty((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);
        Assert.Equal(0, (await api.GetAsync<FormulaGuide>($"formula-guide?baby_id={second}")).WeightKg);
        var (status, text) = await BringAsync(api, file.ToJsonString(), "&baby_id=1");
        Assert.True(status == HttpStatusCode.OK, text);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds);
    }

    [Fact]
    public async Task A_child_added_without_a_number_gets_one_and_their_own_file_is_theirs()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await api.PostAsync<Baby>("babies", new Baby { Name = "Second" });
        Assert.True(Guid.TryParse(second.ClientId, out _), second.ClientId);
        await api.PostAsync<Feed>($"feeds?baby_id={second.Id}", new Feed { Breast = true });
        var (status, text) = await BringAsync(api, await FileAsync(api, $"&baby_id={second.Id}"), $"&baby_id={second.Id}");
        Assert.True(status == HttpStatusCode.OK, text);
        Assert.Single((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second.Id}")).Feeds);
    }

    /// <summary>What's shared is held by every child's records, whoever asks: what another ate mustn't go.</summary>
    [Fact]
    public async Task Clearing_out_looks_at_every_childs_records()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.GiveAsync("feeding.clear");
        var second = await SecondAsync(api);
        var day = DateTime.UtcNow.AddDays(-90);
        using (WhoseRecords.Of(second))
        {
            await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
            var gone = DateTime.UtcNow.AddDays(-40);
            db.Add(new Models.Solids.SolidFoodLog { Food = new() { Name = "Fig", IsDeleted = true, DeletedAt = gone }, LogDate = DateOnly.FromDateTime(day), LoggedAt = day });
            db.Add(new Models.FeedingEntry { DateTime = day, IsBF = true, IsDeleted = true, DeletedAt = gone });
            await db.SaveChangesAsync(Ct);
        }

        // Both are asked about no child, and answer for them all.
        var kept = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        var kinds = kept.Kinds.ToDictionary(k => k.Name);
        Assert.Equal((0, 1), (kinds["Foods"].Clearable, kinds["Foods"].Held));
        Assert.Equal(1, kinds["Foods eaten"].Kept);
        Assert.Equal(1, kinds["Feeds and nappies"].Clearable);
        var cleared = await api.PostAsync<ClearDeletedResponse>("files:clearDeleted", new ClearDeletedRequest { Confirm = "DELETE", DeletedBefore = kept.DeletedBefore });
        Assert.Equal(("Feeds and nappies", 1), Assert.Single(cleared.Kinds) is var only ? (only.Name, only.Cleared) : default);
        Assert.Equal("Fig", Assert.Single((await api.GetAsync<ListServingsResponse>($"servings?first={day:yyyy-MM-dd}&last={day:yyyy-MM-dd}&baby_id={second}")).Servings).Name);
    }

    [Fact]
    public async Task Clearing_out_asks_whose_and_leaves_the_others()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = await SecondAsync(api, "Jay");
        var (day, gone) = (DateTime.UtcNow.AddDays(-90), DateTime.UtcNow.AddDays(-40));
        async Task<int> LeftAsync(int baby)
        {
            using var _ = WhoseRecords.Of(baby);
            await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
            return await db.FeedingEntries.IgnoreQueryFilters([FeedingContext.Deleted]).CountAsync(Ct);
        }

        foreach (var baby in (int[])[1, second])
        {
            using var _ = WhoseRecords.Of(baby);
            await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
            db.Add(new Models.FeedingEntry { DateTime = day, IsBF = true, IsDeleted = true, DeletedAt = gone });
            if (baby == 1) db.Add(new Models.Solids.SolidFood { Name = "Fig", IsDeleted = true, DeletedAt = gone });
            await db.SaveChangesAsync(Ct);
        }

        var browser = await app.SignInAsync("sam");
        await app.GiveAsync("feeding.clear", "sam");
        const string Page = "/feeding/files/clear";
        // Nothing can be pressed until it's said.
        var asks = await browser.PageAsync($"{Page}?baby=1");
        Assert.Contains("Whose?", Browsing.Words(asks), StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"confirm\"", asks, StringComparison.Ordinal);
        var theirs = await browser.PageAsync($"{Page}?whose={second}&baby=1");
        Assert.DoesNotMatch("Foods\\s+1 to clear out", Browsing.Words(theirs));
        using var done = await browser.SubmitAsync(theirs, "clear", ("confirm", "DELETE"));
        Assert.Contains("1 cleared out for good", Browsing.Words(await browser.PageAsync(done.Headers.Location!.ToString())), StringComparison.Ordinal);
        Assert.Equal((1, 0), (await LeftAsync(1), await LeftAsync(second)));
        Assert.Matches("by sam, Jay only", Browsing.Words(await browser.PageAsync($"{Page}?baby=1")).Replace("Sam", "sam", StringComparison.Ordinal));
        var all = await browser.PageAsync($"{Page}?whose=0&baby=1");
        Assert.Matches("Foods\\s+1 to clear out", Browsing.Words(all));
        using var rest = await browser.SubmitAsync(all, "clear", ("confirm", "DELETE"));
        Assert.Contains("2 cleared out for good", Browsing.Words(await browser.PageAsync(rest.Headers.Location!.ToString())), StringComparison.Ordinal);
        Assert.Equal(0, await LeftAsync(1));
    }

    /// <summary>Another child's doses would count towards this one's limits, and could only be taken away one at a time.</summary>
    [Fact]
    public async Task A_table_says_whose_it_is_and_is_refused_for_another()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(5) });
        async Task<byte[]> TakeAsync(FileKind kind, int baby) => await api.GetByteArrayAsync($"feeding/v1/files/export?kind={(int)kind}&time_zone=UTC&baby_id={baby}", Ct);
        async Task<(HttpStatusCode Status, string Text)> ToAsync(byte[] file, int baby)
        {
            using var sent = new ByteArrayContent(file) { Headers = { ContentType = new("application/octet-stream") } };
            using var answer = await api.PostAsync($"feeding/v1/files:import?save=true&time_zone=UTC&baby_id={baby}", sent, Ct);
            return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Ct));
        }

        var before = await TakeAsync(FileKind.Doses, 1);
        Assert.DoesNotContain("Child", System.Text.Encoding.UTF8.GetString(before), StringComparison.Ordinal);
        var second = await SecondAsync(api, "Jay");
        foreach (var kind in (FileKind[])[FileKind.Doses, FileKind.Workbook])
        {
            var (status, text) = await ToAsync(await TakeAsync(kind, 1), second);
            Assert.True(status == HttpStatusCode.BadRequest && text.Contains("another child", StringComparison.Ordinal), $"{kind}: {status} {text}");
            (status, text) = await ToAsync(await TakeAsync(kind, 1), 1);
            Assert.True(status == HttpStatusCode.OK && !text.Contains("whose", StringComparison.Ordinal), $"{kind}: {status} {text}");
        }

        Assert.Empty((await api.GetAsync<ListDosesResponse>($"doses?baby_id={second}")).Doses);
        // One from before there were two doesn't say, so they're told who it would be for.
        var (fine, said) = await ToAsync(before, second);
        Assert.Equal(HttpStatusCode.OK, fine);
        Assert.Contains("doesn't say whose", said.Replace("\\u0027", "'", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("Jay", said, StringComparison.Ordinal);

        // The file is called by their name too, and so are a chart's figures.
        var browser = await app.SignInAsync("sam");
        foreach (var path in (string[])["/feeding/files/export?kind=Doses&", "/feeding/charts/intake/figures?"])
        {
            using var file = await browser.GetAsync($"{path}baby={second}", Ct);
            Assert.Contains("Jay", file.Content.Headers.ContentDisposition!.FileNameStar ?? file.Content.Headers.ContentDisposition.FileName, StringComparison.Ordinal);
        }

        Assert.Matches("data-picture=\"feeding-intake-Jay-", await browser.PageAsync($"/feeding/charts/intake?baby={second}"));
    }

    /// <summary>Foods and meals are the household's, so what's put in one is given to whoever it's planned for.</summary>
    [Fact]
    public async Task Changing_a_shared_meal_or_food_asks_about_every_childs_reactions()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = await SecondAsync(api, "Jay");
        var (egg, pear, nut) = (await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Egg", Tier = FoodTier.Ingredient }), await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Pear", Tier = FoodTier.Ingredient }),
            await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Peanut", Tier = FoodTier.Ingredient }));
        await api.PostAsync<Reaction>($"reactions?time_zone=UTC&baby_id={second}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id }, Time = Rest.Ago(1) });
        await api.PostAsync<Reaction>("reactions?time_zone=UTC&baby_id=1", new Reaction { Description = "Rash", Severity = ReactionSeverity.Mild, FoodIds = { nut.Id }, Time = Rest.Ago(1) });
        var fritters = await api.PostAsync<Meal>("meals?baby_id=1", new Meal { Name = "Fritters", Foods = { new MealFood { FoodId = pear.Id } } });
        fritters.Foods.Add(new MealFood { FoodId = egg.Id });
        fritters.Foods.Add(new MealFood { FoodId = nut.Id });
        var asked = await api.RefusedAsync(HttpMethod.Put, $"meals/{fritters.Id}?baby_id=1", fritters);
        Assert.Contains("Jay: A reaction to Egg is recorded", asked["foods"], StringComparison.Ordinal);
        Assert.Contains("Wren: A reaction to Peanut is recorded", asked["foods"], StringComparison.Ordinal);
        // By the food alone it's nobody's yes, and one for one child is none for the other.
        Assert.Equal($"1-{nut.Id},{second}-{egg.Id}", asked["also_if_reacted"]);
        Assert.DoesNotContain("even_if_reacted", asked.Keys);
        fritters.EvenIfReacted.Add([egg.Id, nut.Id]);
        Assert.Contains("foods", (await api.RefusedAsync(HttpMethod.Put, $"meals/{fritters.Id}?baby_id=1", fritters)).Keys);
        fritters.AlsoIfReacted.Add([$"{second}-{egg.Id}", $"1-{egg.Id}"]);
        Assert.Equal($"1-{nut.Id},{second}-{egg.Id}", (await api.RefusedAsync(HttpMethod.Put, $"meals/{fritters.Id}?baby_id=1", fritters))["also_if_reacted"]);
        fritters.AlsoIfReacted.Remove($"1-{egg.Id}");
        fritters.AlsoIfReacted.Add($"1-{nut.Id}");
        // Read about Jay's egg. Wren has reacted to it since, and nobody has said yes to that.
        var since = await api.PostAsync<Reaction>("reactions?time_zone=UTC&baby_id=1", new Reaction { Description = "Rash", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id }, Time = Rest.Ago(1) });
        asked = await api.RefusedAsync(HttpMethod.Put, $"meals/{fritters.Id}?baby_id=1", fritters);
        Assert.Contains("Wren: A reaction to Egg, Peanut is recorded", asked["foods"], StringComparison.Ordinal);
        Assert.Equal($"1-{egg.Id},1-{nut.Id},{second}-{egg.Id}", asked["also_if_reacted"]);
        await api.SendAsync<DeleteReactionResponse>(HttpMethod.Delete, $"reactions/{since.Id}?baby_id=1");
        var made = await api.PutAsync<Meal>($"meals/{fritters.Id}?baby_id=1", fritters);
        Assert.Equal((3, 0, 0), (made.Foods.Count, made.EvenIfReacted.Count, made.AlsoIfReacted.Count));

        var called = new Food { Name = "Scrambled egg", Tier = FoodTier.Food, EvenIfReacted = { egg.Id } };
        asked = await api.RefusedAsync(HttpMethod.Post, "foods?baby_id=1", called);
        Assert.Contains("Jay: The name has Egg in it.", asked["name"], StringComparison.Ordinal);
        Assert.Equal($"{second}-{egg.Id}", asked["also_if_reacted"]);
        called.AlsoIfReacted.Add($"{second}-{egg.Id}");
        Assert.Empty((await api.PostAsync<Food>("foods?baby_id=1", called)).AlsoIfReacted);
        // Nobody is asked about one who's put away.
        await PutAwayAsync(api, second);
        await api.PostAsync<Food>("foods?baby_id=1", new Food { Name = "Boiled egg", Tier = FoodTier.Food });
    }

    /// <summary>One from before there were two says nothing of whose it is: it's for whoever was chosen, and what's another's isn't there already.</summary>
    [Fact]
    public async Task A_table_is_brought_in_for_the_child_chosen_and_counts_are_one_childs()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 111, Time = Rest.Ago(5) });
        var table = await api.GetStringAsync($"feeding/v1/files/export?kind={(int)FileKind.Feeds}&time_zone=UTC", Ct);
        var second = await SecondAsync(api);
        for (var turn = 0; turn < 2; turn++)
        {
            foreach (var baby in (int[])[1, second])
            {
                var (status, text) = await BringAsync(api, table, $"&time_zone=UTC&baby_id={baby}");
                Assert.True(status == HttpStatusCode.OK, text);
                Assert.Equal(111, Assert.Single((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={baby}")).Feeds).FormulaMl);
            }
        }

        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Breast = true });
        Assert.Equal(1, (await api.GetAsync<GetExportCountsResponse>("files/counts?baby_id=1")).Entries);
        Assert.Equal(2, (await api.GetAsync<GetExportCountsResponse>($"files/counts?baby_id={second}")).Entries);
        Assert.Equal(3, (await api.GetAsync<GetRecordsKeptResponse>("files/kept")).Kinds.Sum(k => k.Kept));
        Assert.True(Assert.Single((await api.GetAsync<ListFeedsResponse>($"feeds?latest=1&baby_id={second}")).Feeds).Breast);
        Assert.Equal(111, Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?latest=1&baby_id=1")).Feeds).FormulaMl);
    }
}
