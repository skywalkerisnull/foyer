using System.Net;
using System.Text;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;
using Google.Protobuf;

namespace Feeding.Module.Tests;

/// <summary>Which milks are offered, short logging, another milk as the food it is, and milk with the food.</summary>
public class MilkTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(int Milk, string Name)> CowsAsync(HttpClient api)
    {
        var milks = await api.GetAsync<ListMilksResponse>("milks");
        var cows = milks.Milks.SingleOrDefault(m => m.FoodId == milks.UsualFoodId);
        if (cows is not null) return (cows.FoodId, cows.Name);
        var made = await api.FoodAsync("Cow's Milk");
        return (made.Id, made.Name);
    }

    [Theory, InlineData(Switches.Breast, false), InlineData(Switches.Expressed, false), InlineData(Switches.OtherMilk, true), InlineData(Switches.Breast, true)]
    public async Task What_is_off_is_not_offered_and_the_past_stays(string off, bool child)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (cows, _) = await CowsAsync(api);
        await app.TurnAsync(Switches.OtherMilk, true);
        var past = await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(3), Breast = true, Ebm = true, OtherMilkFoodId = cows, BreastMinutes = 9 });
        var second = await ChildrenTests.SecondAsync(api);
        await app.TurnAsync(off, false, child ? 1 : null);
        var name = off == Switches.Breast ? "breast" : off == Switches.Expressed ? "ebm" : "other";
        var browser = await app.SignInAsync("sam");
        Assert.DoesNotContain($"name=\"{name}\"", Browsing.Inside(await browser.PageAsync("/feeding/log/feed?baby=1")), StringComparison.Ordinal);
        Assert.Equal(child, (await browser.PageAsync($"/feeding/log/feed?baby={second}")).Contains($"name=\"{name}\"", StringComparison.Ordinal));
        // The one already recorded has it still, can be changed, and is counted.
        Assert.Contains($"name=\"{name}\"", await browser.PageAsync($"/feeding/timeline/feed/{past.Id}?baby=1"), StringComparison.Ordinal);
        past.Notes = "Seen";
        Assert.Equal("Seen", (await api.PutAsync<Feed>($"feeds/{past.Id}?baby_id=1", past)).Notes);
        var today = await api.GetAsync<GetTodayResponse>("today?time_zone=UTC&baby_id=1");
        Assert.NotNull(today.LastFeed);
    }

    [Fact]
    public async Task One_milk_is_no_question()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        foreach (var off in (string[])[Switches.Breast, Switches.Expressed]) await app.TurnAsync(off, false);
        var page = await (await app.SignInAsync("sam")).PageAsync("/feeding/log/feed");
        Assert.Matches("<fieldset[^>]*hidden", page);
        Assert.Matches("name=\"formula\" value=\"true\" checked", page);
    }

    [Fact]
    public async Task The_basic_form_fills_in_no_amount_and_keeps_what_it_has_no_box_for()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var full = await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(3), Breast = true, BreastMinutes = 14, Attachment = "B" });
        await app.SetAsync("feeding.feeds_logged", "basic");
        var browser = await app.SignInAsync("sam");
        var form = await browser.PageAsync("/feeding/log/feed");
        foreach (var box in (string[])["breast_minutes", "name=\"attachment\""]) Assert.DoesNotContain(box, Browsing.Inside(form), StringComparison.Ordinal);
        using (var saved = await browser.SubmitAsync(form, "log-feed", ("formula", "true"), ("breast", null))) Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var made = (await api.GetAsync<ListFeedsResponse>("feeds")).Feeds[0];
        Assert.Equal((true, false, false), (made.Formula, made.HasFormulaMl, made.HasBreastMinutes));
        Assert.Equal(1, (await api.GetAsync<GetTodayResponse>("today?time_zone=UTC")).UnmeasuredFeeds);
        var opened = await browser.PageAsync($"/feeding/timeline/feed/{full.Id}");
        Assert.Contains("14 min at the breast", Browsing.Words(opened), StringComparison.Ordinal);
        using (var saved = await browser.SubmitAsync(opened, "log-feed", ("notes", "Checked"))) Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var kept = await api.GetAsync<Feed>($"feeds/{full.Id}");
        Assert.Equal((14, "B", "Checked"), (kept.BreastMinutes, kept.Attachment, kept.Notes));
    }

    [Fact]
    public async Task Other_milk_is_that_food_had_and_is_never_formula()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var (cows, name) = await CowsAsync(api);
        await app.TurnAsync(Switches.OtherMilk, true);
        var made = await api.PostAsync<Feed>("feeds", new Feed { OtherMilkFoodId = cows, OtherMilkMl = 100 });
        Assert.Equal(name, made.OtherMilk);
        var food = await FoodAsync();
        Assert.Equal((1, $"{made.Time.ToDateTime():yyyy-MM-dd}"), (food.TimesGiven, food.LastHad));
        var today = await api.GetAsync<GetTodayResponse>("today?time_zone=UTC");
        Assert.Equal((100, 0, 0), (today.OtherMilkMl, today.FormulaMl, today.EbmMl));
        var day = $"{made.Time.ToDateTime():yyyy-MM-dd}";
        // Listed once, as the feed.
        Assert.Empty((await api.GetAsync<ListServingsResponse>($"servings?first={day}&last={day}")).Servings);
        var timeline = await api.GetAsync<ListTimelineResponse>($"timeline?from={day}&to={day}&time_zone=UTC");
        Assert.Equal(EntryKind.Feed, Assert.Single(timeline.Entries).Kind);

        // Changed, deleted and restored together.
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{made.Id}");
        Assert.Equal(0, (await FoodAsync()).TimesGiven);
        await api.PostAsync<Feed>($"feeds/{made.Id}:restore");
        Assert.Equal(1, (await FoodAsync()).TimesGiven);
        var again = await api.GetAsync<Feed>($"feeds/{made.Id}");
        again.ClearOtherMilkFoodId();
        again.ClearOtherMilkMl();
        again.Formula = true;
        await api.PutAsync<Feed>($"feeds/{made.Id}", again);
        Assert.Equal(0, (await FoodAsync()).TimesGiven);

        async Task<Food> FoodAsync() => (await api.GetAsync<ListFoodsResponse>("foods?time_zone=UTC")).Foods.Single(f => f.Id == cows);
    }

    [Fact]
    public async Task A_reaction_to_the_milk_is_said_where_its_chosen()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (cows, _) = await CowsAsync(api);
        await app.TurnAsync(Switches.OtherMilk, true);
        await api.PostAsync<Reaction>("reactions?time_zone=UTC", new Reaction { Description = "Rash", Severity = ReactionSeverity.Mild, FoodIds = { cows } });
        Assert.Equal("reaction recorded", (await api.GetAsync<ListMilksResponse>("milks")).Milks.Single(m => m.FoodId == cows).Warning);
        Assert.Contains("reaction recorded", await (await app.SignInAsync("sam")).PageAsync("/feeding/log/feed"), StringComparison.Ordinal);
        // With Solids off no food rule is shown, and it's still logged.
        await app.TurnAsync(Switches.Solids, false);
        Assert.Equal("", (await api.GetAsync<ListMilksResponse>("milks")).Milks.Single(m => m.FoodId == cows).Warning);
        await api.PostAsync<Feed>("feeds", new Feed { OtherMilkFoodId = cows });
    }

    [Fact]
    public async Task Files_taken_out_and_brought_in_again_keep_the_milk_by_its_name()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (cows, _) = await CowsAsync(api);
        await app.TurnAsync(Switches.OtherMilk, true);
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.At("2026-12-20T15:00Z"), OtherMilkFoodId = cows, OtherMilkMl = 90 });
        foreach (var kind in (FileKind[])[FileKind.Feeds, FileKind.Workbook, FileKind.Everything])
        {
            var file = await api.GetByteArrayAsync($"/feeding/v1/files/export?kind={(int)kind}&time_zone=UTC", Ct);
            if (kind == FileKind.Feeds) Assert.Contains(",Cow's Milk,90", Encoding.UTF8.GetString(file), StringComparison.Ordinal);
            Assert.All((await BringAsync(api, file)).Kinds, k => Assert.Equal(0, k.Added));
            await using var other = await FeedingApp.StartAsync(containers);
            using var there = await other.ApiAsync();
            var (theirs, _) = await CowsAsync(there);
            await BringAsync(there, file);
            var feed = Assert.Single((await there.GetAsync<ListFeedsResponse>("feeds?from=2026-12-20T00:00:00Z&to=2026-12-21T00:00:00Z")).Feeds);
            Assert.Equal((theirs, 90), (feed.OtherMilkFoodId, feed.OtherMilkMl));
        }

        static async Task<ImportRecordsResponse> BringAsync(HttpClient to, byte[] file)
        {
            using var content = new ByteArrayContent(file) { Headers = { ContentType = new("application/octet-stream") } };
            using var answer = await to.PostAsync("/feeding/v1/files:import?save=true&time_zone=UTC", content, Ct);
            var text = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, text);
            return JsonParser.Default.Parse<ImportRecordsResponse>(text);
        }
    }

    [Fact]
    public async Task Food_and_milk_are_saved_together_or_not_at_all()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var pear = await api.FoodAsync("Pear");
        await app.SetAsync("feeding.feeds_logged", "food");
        var request = new CreateServingsRequest { ClientId = Rest.NewId(), TimeZone = "UTC", FoodIds = { pear.Id }, Milk = new Feed { Formula = true, FormulaMl = 5000 } };
        Assert.Contains("formula_ml", (await api.RefusedAsync(HttpMethod.Post, "servings", request)).Keys);
        var day = $"{DateTime.UtcNow:yyyy-MM-dd}";
        Assert.Empty((await api.GetAsync<ListServingsResponse>($"servings?first={day}&last={day}")).Servings);
        request.Milk.FormulaMl = 90;
        var made = await api.PostAsync<CreateServingsResponse>("servings", request);
        Assert.Equal(made.Milk.Id, (await api.PostAsync<CreateServingsResponse>("servings", request)).Milk.Id);
        var feed = Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
        Assert.Equal(made.Servings[0].Time, feed.Time);
        var browser = await app.SignInAsync("sam");
        var today = await browser.PageAsync("/feeding/today");
        Assert.Matches("Pear, Formula 90 mL", Browsing.Words(today));
        Assert.DoesNotContain("/feeding/log/feed", Browsing.Inside(today), StringComparison.Ordinal);
        // Off, Solids leaves it as Basic.
        await app.TurnAsync(Switches.Solids, false);
        Assert.Contains("/feeding/log/feed", await browser.PageAsync("/feeding/today"), StringComparison.Ordinal);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task The_food_form_saves_milk_alone_or_with_food(bool food)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var pear = await api.FoodAsync("Pear");
        await app.SetAsync("feeding.feeds_logged", "food");
        var browser = await app.SignInAsync("sam");
        var form = await browser.PageAsync("/feeding/log/solids" + (food ? $"?food={pear.Id}" : ""));
        using (var saved = await browser.SubmitAsync(form, "log-solids", ("formula", "true"), ("formula_ml", "75"))) Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(75, Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds).FormulaMl);
    }

    /// <summary>A feed kept on a phone from before a milk stopped being offered is taken as it was.</summary>
    [Fact]
    public async Task A_queued_feed_is_taken_though_its_milk_is_no_longer_offered()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync("/feeding/log/feed"), "log-feed");
        // As the script fills it in when Save is pressed (waits.js).
        fields["pressed"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        await app.TurnAsync(Switches.Breast, false);
        using var answer = await browser.SendAsync(new(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } }, Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.True(Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds).Breast);
    }
}
