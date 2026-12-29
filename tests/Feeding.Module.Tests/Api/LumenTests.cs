using Feeding.Module.Tests.Web;
using System.Net;
using System.Net.Http.Json;
using Feeding.Contracts.V1;
using Npgsql;

namespace Feeding.Module.Tests.Api;

public class LumenTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AskRequest Question(string text, int conversation = 0, LumenSubject? subject = null) => new() { ConversationId = conversation, Text = text, Subject = subject, TimeZone = Sydney, ClientId = Rest.NewId() };

    private static Task<Conversation> GetAsync(HttpClient api, int id) => api.GetAsync<Conversation>($"lumen/conversations/{id}?time_zone={Sydney}");

    private static async Task<Conversation> UntilAsync(HttpClient api, int id, Func<Conversation, bool> so)
    {
        for (var i = 0; i < 100; i++)
        {
            var now = await GetAsync(api, id);
            if (so(now)) return now;
            await Task.Delay(100, Ct);
        }

        throw new Xunit.Sdk.XunitException($"It never came to that: {await GetAsync(api, id)}");
    }

    private static async Task<Conversation> AnsweredAsync(HttpClient api, AskRequest question) => await UntilAsync(api, (await api.PostAsync<Conversation>("lumen:ask", question)).Summary.Id, c => c.Answering is null);

    private static async Task RunAsync(FeedingApp app, string sql)
    {
        await using var data = NpgsqlDataSource.Create(app.Tables);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_question_is_answered_from_the_records_and_kept()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(1) });
        Assert.True((await api.GetAsync<GetLumenResponse>("lumen")).On);
        var preview = await api.GetAsync<GetLumenPreviewResponse>($"lumen/preview?time_zone={Sydney}&subject.range=LUMEN_RANGE_WEEK");
        Assert.Equal(("last 7 days", 1), (preview.Range, preview.Totals.Single(c => c.Name == "feeds").Amount));
        Assert.Contains("90 mL", Assert.Single(preview.Lines));

        model.Uses("get_feeds", new { }).Says("One bottle, 90 mL.").Says("**One** feed", ", of 90 mL.");
        var done = await AnsweredAsync(api, Question("How many feeds?", subject: new() { Range = LumenRange.Week, Label = "Milk chart" }));
        Assert.Equal(("How many feeds?", "Milk chart", 2), (done.Summary.Title, done.Summary.Label, done.Summary.Messages));
        Assert.False(done.Unfinished);
        var (asked, answer) = (done.Messages[0], done.Messages[1]);
        Assert.True(asked is { Question: true, Text: "How many feeds?", Html: "" } && asked.From.Length > 0);
        Assert.Equal((false, "", "**One** feed, of 90 mL."), (answer.Question, answer.From, answer.Text));
        Assert.Contains("<strong>One</strong> feed", answer.Html);
        Assert.Contains("One bottle, 90 mL.", answer.Steps);
        // What it was told is what was shown.
        var told = model.Asked[0]!["messages"]![0]!["content"]!.ToString();
        Assert.Contains(preview.Lines[0], told);
        Assert.Contains("Milk chart", told);

        model.Says("Yes.");
        var more = await AnsweredAsync(api, Question("Is that all?", done.Summary.Id));
        Assert.Equal(4, more.Messages.Count);
        Assert.Contains("How many feeds?", model.Asked[^1]!["messages"]!.ToJsonString());
        Assert.Equal("How many feeds?", Assert.Single((await api.GetAsync<ListConversationsResponse>("lumen/conversations?query=bottle")).Conversations.Concat((await api.GetAsync<ListConversationsResponse>("lumen/conversations?query=90")).Conversations).DistinctBy(c => c.Id)).Title);
        Assert.Empty((await api.GetAsync<ListConversationsResponse>("lumen/conversations?query=zebra")).Conversations);
    }

    [Fact]
    public async Task The_baby_isnt_named_to_the_model()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        using var named = await api.PutAsJsonAsync("/feeding/v1/baby", new { name = "Wilhelmina", birthDate = DateTime.UtcNow.AddMonths(-7).ToString("yyyy-MM-dd") }, Ct);
        Assert.True(named.IsSuccessStatusCode, await named.Content.ReadAsStringAsync(Ct));
        model.Uses("get_status", new { }).Says("Seven months.").Says("Seven months old.");
        await AnsweredAsync(api, Question("How old?"));
        var sent = string.Concat(model.Asked.Select(a => a.ToJsonString()));
        Assert.Contains("the baby is 7", sent);
        Assert.Contains("Profile", sent);
        Assert.DoesNotContain("Wilhelmina", sent);
    }

    [Fact]
    public async Task Nor_by_what_was_said_or_written_before()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        using var named = await api.PutAsJsonAsync("/feeding/v1/baby", new { name = "Wilhelmina", birthDate = DateTime.UtcNow.AddMonths(-7).ToString("yyyy-MM-dd") }, Ct);
        await api.PostAsync<Event>("events", new Event { Title = "Wilhelmina's first crawl", Category = EventCategory.Milestone });
        // As a conversation brought over from the old app holds it.
        model.Says("Wilhelmina slept well.").Says("Wilhelmina slept well.");
        var first = await AnsweredAsync(api, Question("How did wilhelmina sleep?"));
        model.Uses("get_events", new { }).Says("Fine.").Says("Fine.");
        var next = Question("And WILHELMINA’s crawling?");
        next.ConversationId = first.Summary.Id;
        await AnsweredAsync(api, next);
        var sent = string.Concat(model.Asked.Select(a => a.ToJsonString()));
        Assert.Contains("the baby slept well", sent);
        Assert.Contains("first crawl", sent);
        Assert.DoesNotContain("wilhelmina", sent, StringComparison.OrdinalIgnoreCase);
        // What was written stays as it was.
        Assert.Contains("wilhelmina", (await api.GetAsync<Conversation>($"lumen/conversations/{first.Summary.Id}?time_zone={Sydney}")).ToString());
    }

    private static async Task NamedAsync(HttpClient api, string name)
    {
        using var named = await api.PutAsJsonAsync("/feeding/v1/baby", new { name, birthDate = DateTime.UtcNow.AddMonths(-7).ToString("yyyy-MM-dd") }, Ct);
        Assert.True(named.IsSuccessStatusCode, await named.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>All the words the model was sent, as it reads them: a tool's answer is JSON inside JSON.</summary>
    private static string Read(ModelGateway model)
    {
        var words = new System.Text.StringBuilder();
        void Take(System.Text.Json.Nodes.JsonNode? node)
        {
            if (node is System.Text.Json.Nodes.JsonObject o) foreach (var (key, value) in o) { words.Append(key).Append(' '); Take(value); }
            else if (node is System.Text.Json.Nodes.JsonArray a) foreach (var one in a) Take(one);
            else if (node?.GetValueKind() == System.Text.Json.JsonValueKind.String)
            {
                var text = node.GetValue<string>();
                System.Text.Json.Nodes.JsonNode? inside = null;
                if (text.StartsWith('{')) try { inside = System.Text.Json.Nodes.JsonNode.Parse(text); } catch (System.Text.Json.JsonException) { }
                if (inside is null) words.AppendLine(text); else Take(inside);
            }
        }

        foreach (var asked in model.Asked) Take(asked["messages"]);
        return words.ToString();
    }

    [Fact]
    public async Task Nor_by_any_part_of_the_name_however_a_note_holds_it()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Mia Zoë Smith");
        await api.PostAsync<Event>("events", new Event { Title = "Rolled over", Category = EventCategory.Milestone, Notes = "slept\nMia woke. \"Mia\" and Zoë, Mia Smith\tZOË Zoe\u0308 mia-zoë" });
        model.Uses("get_events", new { }).Says("Fine.").Says("Fine.");
        await AnsweredAsync(api, Question("How did zoe do? Was Mia Smith well? And miaow, Smithfield?"));
        var sent = Read(model).Normalize();
        Assert.Contains("the baby woke", sent);
        Assert.Contains("miaow, Smithfield", sent);
        Assert.DoesNotMatch("(?i)\\b(mia|zoë|zoe|smith)\\b", sent);
        Assert.DoesNotContain("the baby the baby", sent);
    }

    [Theory]
    [InlineData("Al", "Al had al dente pasta", "the baby had al dente pasta")]
    [InlineData("Van", "VAN slept in the van", "the baby slept in the van")]
    [InlineData("D'Arcy", "D’Arcy slept, D'Arcy's nap", "the baby slept, the baby's nap")]
    [InlineData("小美", "小美今天吐了", "the baby今天吐了")]
    [InlineData("美", "美吐了", "the baby吐了")]
    [InlineData("지민", "지민이가 잤다", "the baby이가 잤다")]
    [InlineData("Mia — Rose", "Mia — asleep, e.g. now", "the baby — asleep, e.g. now")]
    [InlineData("Mia van Dyk", "Mia van Dyk and the van", "the baby van the baby and the van")]
    public void The_name_goes_however_its_written(string name, string said, string sent) =>
        Assert.Equal(sent, Feeding.Services.Lumen.BabyNames.Of(name, [])!.Without(said));

    [Theory]
    [InlineData("Wren", "Jay", "Jay had a seizure, Wren is fine", "another child had a seizure, the baby is fine")]
    [InlineData("Wren", "Jay", "Wren Jay's nap", "the baby another child's nap")]
    [InlineData("Mia Smith", "Tom Smith", "Mia Smith and Tom Smith, Smith Tom, TOM", "the baby and another child, another child, another child")]
    [InlineData("Mia Smith", "Tom Smith", "Smith had it", "one of the children had it")]
    [InlineData("Zoë", "Al", "Zoe saw Al eat al dente", "the baby saw another child eat al dente")]
    [InlineData("Wren", "Wren", "Wren slept", "the baby slept")]
    [InlineData("", "D'Arcy", "D’Arcy slept", "another child slept")]
    [InlineData("小美", "美玲", "小美吐了,美玲没有", "the baby吐了,another child没有")]
    public void Another_childs_name_goes_and_isnt_the_babys(string name, string other, string said, string sent) =>
        Assert.Equal(sent, Feeding.Services.Lumen.BabyNames.Of(name, [], [other])!.Without(said));

    /// <summary>What's shown to Lumen is cut short, and the cut may fall in the middle of an emoji.</summary>
    [Fact]
    public async Task A_note_cut_in_the_middle_of_an_emoji_doesnt_stop_the_answer()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Mia");
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = new string('a', 39) + "😀 Mia", Severity = ReactionSeverity.Mild });
        model.Says("Fine.").Says("Fine.");
        await AnsweredAsync(api, Question("How is Mia?"));
        Assert.Contains(new string('a', 39), Read(model));
        Assert.DoesNotContain("Mia", Read(model));
    }

    [Fact]
    public async Task Olive_oil_is_still_olive_oil()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Olive");
        var oil = await api.FoodAsync("Olive oil", allergen: true);
        await api.FoodAsync("Olive");
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Olive leaf", IntervalHours = 4, Active = true });
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Olive had hives", Severity = ReactionSeverity.Mild, FoodIds = { oil.Id } });
        model.Uses("get_catalog", new { }).Uses("get_food_introductions", new { }).Uses("get_reactions", new { }).Says("Fine.").Says("Fine.");
        await AnsweredAsync(api, Question("Olive liked olive bread. OLIVE had Olive oil and Olive leaf"));
        var sent = Read(model);
        Assert.Contains("the baby liked olive bread. the baby had Olive oil and Olive leaf", sent);
        Assert.Contains("the baby had hives", sent);
        Assert.DoesNotContain("the baby oil", sent);
        Assert.DoesNotMatch("Olive (?!oil|leaf)\\w", sent);
        // The food by itself, as the tools name it.
        Assert.Matches("(?m) Olive\\r?$", sent);
    }

    /// <summary>The model knows it without the name, and what it plans is still that food: one with a reaction is still left out.</summary>
    [Theory]
    [InlineData("'")]
    [InlineData("’")]
    public async Task A_food_called_after_the_baby_can_be_planned_and_is_known_when_it_was_reacted_to(string apostrophe)
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await NamedAsync(api, "Mia");
        await api.FoodAsync($"Mia{apostrophe}s mash");
        var bad = await api.FoodAsync($"Mia{apostrophe}s custard", allergen: true);
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { bad.Id } });
        var day = $"{DateTime.UtcNow.AddDays(3):yyyy-MM-dd}";
        model.Uses("get_catalog", new { }).Uses("propose_meal_plan", new { entries = new[] { new { date = day, meal = "Lunch", item = "the baby's mash" }, new { date = day, meal = "Dinner", item = "The baby's custard" } } });
        var draft = (await AnsweredAsync(api, Question("Plan it"))).Messages[^1].Draft;
        Assert.Contains($"the baby{apostrophe}s mash", Read(model));
        Assert.DoesNotContain("Mia", Read(model));
        var good = Assert.Single(draft.Rows, r => r.Chosen);
        Assert.Equal($"Mia{apostrophe}s mash", good.Name);
        Assert.DoesNotContain("New", good.About);
        Assert.Contains(draft.Notes, n => n.Contains($"Mia{apostrophe}s custard", StringComparison.Ordinal) && n.Contains("reaction", StringComparison.Ordinal));
    }

    [Theory, InlineData("BABY_SEX_FEMALE", true), InlineData("BABY_SEX_MALE", true), InlineData("BABY_SEX_UNSPECIFIED", false)]
    public async Task Percentiles_are_for_this_babys_sex_and_age_or_not_given(string sex, bool given)
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        using var set = await api.PutAsJsonAsync("/feeding/v1/baby", new { sex, birthDate = DateTime.UtcNow.AddDays(-183).ToString("yyyy-MM-dd") }, Ct);
        Assert.True(set.IsSuccessStatusCode, await set.Content.ReadAsStringAsync(Ct));
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 5.8, Time = Rest.Ago(1) });
        model.Uses("get_growth_percentiles", new { }).Says("Yes.").Says("Yes.");
        await AnsweredAsync(api, Question("How is the weight?"));
        var said = model.Asked[^1]!["messages"]!.AsArray().Select(m => (string?)m!["content"] ?? "").Single(c => c.Contains("5.8", StringComparison.Ordinal) && c.Contains("kg", StringComparison.Ordinal) && c.StartsWith('{'));
        var growth = await api.GetAsync<GetGrowthResponse>($"charts/growth?time_zone={Sydney}");
        if (!given) Assert.Contains("\"percentile\":null", said);
        else Assert.Contains($"\"percentile\":{Math.Round(Assert.Single(growth.Points).Percentile)}", said);
    }

    [Fact]
    public async Task A_sleep_never_ended_isnt_said_to_be_under_way()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(2) });
        sleep.StartTime = Rest.Ago(50);
        await api.PutAsync<Sleep>($"sleeps/{sleep.Id}", sleep);
        model.Uses("get_status", new { }).Says("Awake.").Says("Awake.");
        await AnsweredAsync(api, Question("Asleep?"));
        Assert.DoesNotContain("asleep since", string.Concat(model.Asked.Select(a => a!["messages"]!.ToJsonString())), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_weight_and_length_taken_together_are_the_latest_it_is_told()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 6.11, Time = Rest.Ago(5) });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.25, LengthCm = 66.5, HeadCm = 43.2, Time = Rest.Ago(1) });
        model.Uses("get_growth_percentiles", new { }).Uses("get_measurements", new { }).Uses("get_status", new { }).Says("7.25 kg.").Says("7.25 kg.");
        await AnsweredAsync(api, Question("What's the latest weight?"));
        var results = model.Asked[^1]!["messages"]!.AsArray().Where(m => (string?)m!["role"] == "tool").Select(m => (string)m!["content"]!).ToList();
        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.Contains("7.25", r));
        Assert.All(results.Take(2), r => Assert.Contains("66.5", r));
        Assert.Contains("43.2", results[0]);
        Assert.Contains("6.11", results[1]);
        Assert.DoesNotContain("6.11", results[0]);
    }

    [Fact]
    public async Task One_question_at_a_time_and_a_question_sent_twice_is_asked_once()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [.. model.Settings, "--Lumen:LiteLlm:DefaultModel=plain"]);
        using var api = await app.ApiAsync();
        var go = new TaskCompletionSource();
        model.Waits("Well, ", go.Task, "yes.");
        var question = Question("Is it?");
        var first = await api.PostAsync<Conversation>("lumen:ask", question);
        var half = await UntilAsync(api, first.Summary.Id, c => c.Answering?.Text.Length > 0);
        Assert.Equal("Well,", half.Answering.Text.Trim());
        Assert.False(half.Unfinished);
        Assert.Equal(first.Summary.Id, (await api.PostAsync<Conversation>("lumen:ask", question)).Summary.Id);
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Post, "lumen:ask", Question("And this?", first.Summary.Id)));
        go.SetResult();
        var done = await UntilAsync(api, first.Summary.Id, c => c.Answering is null);
        Assert.Equal(["Is it?", "Well, yes."], done.Messages.Select(m => m.Text));
        Assert.Equal(done, await api.PostAsync<Conversation>("lumen:ask", question));
        Assert.Single(model.Asked);
        Assert.Single((await api.GetAsync<ListConversationsResponse>("lumen/conversations")).Conversations);
    }

    [Fact]
    public async Task An_answer_that_never_came_can_be_asked_for_again()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        model.Fails().Says("Better now.");
        var failed = await AnsweredAsync(api, Question("Well?"));
        Assert.True(failed.Unfinished);
        Assert.Single(failed.Messages);
        var again = new AskRequest { ConversationId = failed.Summary.Id, Again = true, TimeZone = Sydney };
        var done = await AnsweredAsync(api, again);
        Assert.Equal(["Well?", "Better now."], done.Messages.Select(m => m.Text));
        Assert.False(done.Unfinished);
        // There's nothing to ask again now.
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Post, "lumen:ask", again));
        Assert.Equal(2, model.Asked.Count);
    }

    [Fact]
    public async Task A_draft_is_recorded_once_and_only_what_was_chosen()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await api.PostAsync<Event>("events", new Event { Title = "First laugh", Category = EventCategory.Milestone, Time = Rest.Ago(20) });
        model.Uses("propose_event", new { events = new[] { new { category = "Milestone", title = "First laugh" }, new { category = "Health", title = "Fever" }, new { category = "Medical", title = "Needles" } } });
        var asked = await AnsweredAsync(api, Question("Log these"));
        var draft = asked.Messages[^1].Draft;
        Assert.Equal((3, "feeding.log", null), (draft.Rows.Count, draft.Permission, draft.ConfirmTime));
        Assert.Equal([false, true, true], draft.Rows.Select(r => r.Chosen));
        Assert.Contains("First laugh", draft.Rows[0].Warning);
        Assert.Single((await api.GetAsync<ListEventsResponse>("events")).Events);

        Assert.Contains("rows", (await api.RefusedAsync(HttpMethod.Post, $"lumen/drafts/{draft.Id}:confirm", new ConfirmDraftRequest { TimeZone = Sydney })).Keys);
        Assert.Contains("rows", (await api.RefusedAsync(HttpMethod.Post, $"lumen/drafts/{draft.Id}:confirm", new ConfirmDraftRequest { Rows = { 3 }, TimeZone = Sydney })).Keys);
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => api.PostAsync<LumenDraft>($"lumen/drafts/{draft.Id}:confirm", new ConfirmDraftRequest { Rows = { 1 }, TimeZone = Sydney })));
        Assert.All(both, d => Assert.NotNull(d.ConfirmTime));
        var after = await api.PostAsync<LumenDraft>($"lumen/drafts/{draft.Id}:confirm", new ConfirmDraftRequest { Rows = { 2 }, TimeZone = Sydney });
        Assert.Equal("Logged 1 event.", after.Outcome);
        Assert.True(after.ConfirmedBy.Length > 0);
        Assert.Equal(["Fever", "First laugh"], (await api.GetAsync<ListEventsResponse>("events")).Events.Select(e => e.Title).Order());
        Assert.Equal(after, (await GetAsync(api, asked.Summary.Id)).Messages[^1].Draft);
    }

    [Fact]
    public async Task Each_kind_of_draft_says_what_it_would_do()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        var pear = await api.FoodAsync("Pear");
        var egg = await api.FoodAsync("Egg", allergen: true);
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id } });
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3));

        model.Uses("propose_event", new { category = "Milestone", title = "First crawl", occurredAt = "2026-12-20T09:30" });
        var one = (await AnsweredAsync(api, Question("Log it"))).Messages[^1].Draft;
        Assert.Equal(("First crawl", "Milestone, 20/12/2026 09:30", true), (one.Rows.Single().Name, one.Rows.Single().About, one.Rows.Single().Chosen));
        await api.PostAsync<LumenDraft>($"lumen/drafts/{one.Id}:confirm", new ConfirmDraftRequest { Rows = { 0 }, TimeZone = Sydney });
        Assert.Equal(Rest.At("2026-12-19T22:30Z"), Assert.Single((await api.GetAsync<ListEventsResponse>("events?query=crawl")).Events).Time);

        model.Uses("propose_catalog_change", new { mealName = "Mash", ingredients = new[] { new { name = "Pears" }, new { name = "Swede" } } });
        var meal = (await AnsweredAsync(api, Question("Add it"))).Messages[^1].Draft;
        Assert.Equal(("feeding.food", "Pear", "Swede"), (meal.Permission, meal.Rows[0].Name, meal.Rows[1].Name));
        Assert.Contains("Mash", meal.Title);
        Assert.Contains("New", meal.Rows[1].About);
        await api.PostAsync<LumenDraft>($"lumen/drafts/{meal.Id}:confirm", new ConfirmDraftRequest { Rows = { 0, 1 }, TimeZone = Sydney });
        Assert.Equal(["Pear", "Swede"], Assert.Single((await api.GetAsync<ListMealsResponse>("meals")).Meals).Foods.Select(f => f.Name).Order());

        model.Uses("propose_meal_plan", new { replaceExisting = true, entries = new[] { new { date = $"{day:yyyy-MM-dd}", meal = "Lunch", item = "Pear" }, new { date = $"{day:yyyy-MM-dd}", meal = "Dinner", item = "Egg" } }, clearSlots = new[] { new { date = $"{day:yyyy-MM-dd}", meal = "Breakfast" } } });
        var plan = (await AnsweredAsync(api, Question("Plan it"))).Messages[^1].Draft;
        Assert.Equal(2, plan.Rows.Count);
        Assert.Contains(plan.Rows, r => r.Name == "Pear" && r.About.Contains($"{day:dd/MM/yyyy}, lunch", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.Contains("Egg", StringComparison.Ordinal) && n.Contains("reaction", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.Contains("replace", StringComparison.OrdinalIgnoreCase));
        await api.PostAsync<LumenDraft>($"lumen/drafts/{plan.Id}:confirm", new ConfirmDraftRequest { Rows = { plan.Rows.IndexOf(plan.Rows.Single(r => r.Name == "Pear")) }, TimeZone = Sydney });
        Assert.Equal(pear.Id, Assert.Single(Assert.Single((await api.GetAsync<ListPlannedMealsResponse>($"plans?first={day:yyyy-MM-dd}&last={day:yyyy-MM-dd}")).PlannedMeals).Items).FoodId);
    }

    [Fact]
    public async Task Saving_that_was_cut_off_is_never_called_done()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        model.Uses("propose_event", new { category = "Milestone", title = "First crawl" });
        var asked = await AnsweredAsync(api, Question("Log it"));
        // As a restart in the middle leaves it.
        await RunAsync(app, "UPDATE \"ChatMessages\" SET \"DraftConfirmedAt\" = now(), \"DraftConfirmedBy\" = 'Sam' WHERE \"ToolResultJson\" IS NOT NULL");
        Assert.Equal("Being saved.", (await GetAsync(api, asked.Summary.Id)).Messages[^1].Draft.Outcome);
        await RunAsync(app, "UPDATE \"ChatMessages\" SET \"DraftConfirmedAt\" = now() - interval '2 minutes' WHERE \"ToolResultJson\" IS NOT NULL");
        Assert.Contains("didn't finish", (await GetAsync(api, asked.Summary.Id)).Messages[^1].Draft.Outcome);
        var page = Browsing.Words(await (await app.SignInAsync("sam")).PageAsync($"/feeding/lumen/{asked.Summary.Id}"));
        Assert.Contains("didn't finish", page);
        Assert.DoesNotContain("Confirmed.", page);
    }

    [Fact]
    public async Task How_bad_a_reaction_was_is_said_to_the_model_in_our_words()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg", allergen: true);
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Swollen face", Severity = ReactionSeverity.Severe, FoodIds = { egg.Id } });
        foreach (var tool in (string[])["get_reactions", "get_food_introductions", "get_health_summary"])
        {
            model.Uses(tool, new { }).Says("Yes.");
            var said = await AnsweredAsync(api, Question("Any reactions?"));
            Assert.Contains("Severe", model.Asked[^1].ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_day_old_draft_is_only_to_look_at()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        model.Uses("propose_event", new { category = "Milestone", title = "First crawl" });
        var asked = await AnsweredAsync(api, Question("Log it"));
        await RunAsync(app, "UPDATE \"ChatMessages\" SET \"CreatedAt\" = \"CreatedAt\" - interval '25 hours'");
        var draft = (await GetAsync(api, asked.Summary.Id)).Messages[^1].Draft;
        Assert.True(draft.Stale);
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Post, $"lumen/drafts/{draft.Id}:confirm", new ConfirmDraftRequest { Rows = { 0 }, TimeZone = Sydney }));
        Assert.Empty((await api.GetAsync<ListEventsResponse>("events")).Events);
    }

    [Fact]
    public async Task Conversations_are_pinned_deleted_and_restored()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        var one = (await AnsweredAsync(api, Question("One"))).Summary.Id;
        await AnsweredAsync(api, Question("Two"));
        async Task<string[]> TitlesAsync() => [.. (await api.GetAsync<ListConversationsResponse>("lumen/conversations")).Conversations.Select(c => c.Title)];
        Assert.Equal(["Two", "One"], await TitlesAsync());
        await api.PostAsync<PinConversationResponse>($"lumen/conversations/{one}:pin", new PinConversationRequest { Pinned = true });
        Assert.Equal(["One", "Two"], await TitlesAsync());
        await api.PostAsync<PinConversationResponse>($"lumen/conversations/{one}:pin", new PinConversationRequest());
        Assert.Equal(["Two", "One"], await TitlesAsync());
        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(HttpMethod.Delete, $"lumen/conversations/{one}"));
        Assert.Equal(["Two"], await TitlesAsync());
        foreach (var (method, path) in (ValueTuple<HttpMethod, string>[])[(HttpMethod.Get, ""), (HttpMethod.Delete, ""), (HttpMethod.Post, ":pin")]) Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(method, $"lumen/conversations/{one}{path}", path == ":pin" ? new PinConversationRequest() : null));
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Post, "lumen:ask", Question("More", one)));
        await api.PostAsync<RestoreConversationResponse>($"lumen/conversations/{one}:restore");
        Assert.Equal(["Two", "One"], await TitlesAsync());
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Post, "lumen/conversations/9999:restore"));
    }

    [Fact]
    public async Task What_cant_be_asked_is_refused_in_words()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        Assert.Contains("text", (await api.RefusedAsync(HttpMethod.Post, "lumen:ask", Question("  "))).Keys);
        Assert.Contains("text", (await api.RefusedAsync(HttpMethod.Post, "lumen:ask", Question(new string('a', 4001)))).Keys);
        Assert.Contains("subject.day", (await api.RefusedAsync(HttpMethod.Post, "lumen:ask", Question("Hm", subject: new() { Day = "27/12/2026" }))).Keys);
        Assert.Contains("subject.label", (await api.RefusedAsync(HttpMethod.Post, "lumen:ask", Question("Hm", subject: new() { Label = new string('a', 121) }))).Keys);
        Assert.Contains("time_zone", (await api.RefusedAsync(HttpMethod.Post, "lumen:ask", new AskRequest { Text = "Hm", TimeZone = "Mars/Base" })).Keys);
        Assert.Empty(model.Asked);
        Assert.Empty((await api.GetAsync<ListConversationsResponse>("lumen/conversations")).Conversations);
    }

    /// <summary>Off, or with no model to ask, what was said before can still be read.</summary>
    [Theory, InlineData("--Feeding:Lumen:Enabled=false"), InlineData("--Lumen:LiteLlm:BaseUrl=")]
    public async Task Switched_off_it_says_why_and_sends_nothing(string off)
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [.. model.Settings, off]);
        using var api = await app.ApiAsync();
        var lumen = await api.GetAsync<GetLumenResponse>("lumen");
        Assert.False(lumen.On);
        Assert.NotEmpty(lumen.Why);
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Post, "lumen:ask", Question("Hello?")));
        Assert.Empty(model.Asked);
        Assert.Empty((await api.GetAsync<ListConversationsResponse>("lumen/conversations")).Conversations);
    }

    [Fact]
    public async Task It_drafts_only_what_the_household_lets_it()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [.. model.Settings, "--Feeding:Lumen:Events=false", "--Feeding:Lumen:Plan=false"]);
        using var api = await app.ApiAsync();
        // The model may name a tool it wasn't offered.
        model.Uses("propose_event", new { category = "Milestone", title = "First crawl" }).Says("I can't.").Says("I can't log that.");
        var done = await AnsweredAsync(api, Question("Log it"));
        var offered = model.Asked[0]!["tools"]!.AsArray().Select(t => t!["function"]!["name"]!.ToString()).ToList();
        Assert.Contains("propose_catalog_change", offered);
        Assert.DoesNotContain("propose_event", offered);
        Assert.DoesNotContain("propose_meal_plan", offered);
        Assert.All(done.Messages, m => Assert.Null(m.Draft));
    }

    [Fact]
    public async Task An_answer_is_told_the_familys_own_dates()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, model.Settings);
        using var api = await app.ApiAsync();
        await AnsweredAsync(api, Question("Today?", subject: new() { Range = LumenRange.Today }));
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));
        Assert.Contains($"(00:00 {now:dd/MM} to ", model.Asked[0]!["messages"]![0]!["content"]!.ToString());
    }
}
