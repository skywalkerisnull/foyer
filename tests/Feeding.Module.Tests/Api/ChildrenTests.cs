using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Feeding.Contracts.V1;
using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace Feeding.Module.Tests.Api;

/// <summary>Whose a record is, by the API: known, or refused, and never another's.</summary>
public class ChildrenTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The first child, and one added after.</summary>
    internal static async Task<int> SecondAsync(HttpClient api, string name = "Second") => (await api.PostAsync<Baby>("babies", new Baby { Name = name, ClientId = Rest.NewId() })).Id;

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
        // One put away isn't one to choose between, and can still be asked about.
        var away = await api.GetAsync<Baby>($"baby?baby_id={second}");
        away.PutAway = true;
        Assert.True((await api.PutAsync<Baby>($"baby?baby_id={second}", away)).PutAway);
        Assert.Equal(feed.Id, Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds).Id);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);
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
        var medicine = await api.PostAsync<Medicine>("medicines?baby_id=1", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        var drops = await api.PostAsync<Medicine>("medicines?baby_id=1", new Medicine { Name = "Vitamin D", IntervalHours = 20, Active = true });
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
        // And now the other is the only one, and stays.
        var last = await api.GetAsync<Baby>("baby");
        Assert.Equal(second.Id, last.Id);
        last.PutAway = true;
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Put, "baby", last));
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
    }
}
