using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;

namespace Feeding.Module.Tests;

/// <summary>What the pages, forms and safety checks are like with something turned off (Switches.cs).</summary>
public class FeaturesOffTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> LaterAsync(HttpClient browser, string action, Dictionary<string, string> fields) =>
        await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, action) { Headers = { { "X-Foyer-Change", Rest.NewId() } }, Content = new FormUrlEncodedContent(fields) }, Ct);

    [Theory, InlineData(false), InlineData(true)]
    public async Task Off_for_one_child_its_gone_from_their_pages_alone_and_is_back_when_its_on(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var medicine = await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        foreach (var baby in (int[])[1, second])
        {
            await api.PostAsync<Dose>($"doses?baby_id={baby}", new Dose { MedicineId = medicine.Id });
            await api.PostAsync<Feed>($"feeds?baby_id={baby}", new Feed { Breast = true, BreastMinutes = 12, VitaminD = true });
        }

        var browser = await app.SignInAsync("sam");
        var before = await browser.PageAsync("/feeding/today?baby=1");
        await app.TurnAsync(Switches.Medicines, false, second);
        await app.TurnAsync(Switches.VitaminD, false, second);
        await app.TurnAsync(Switches.Solids, false, second);

        var theirs = Browsing.Words(Browsing.Inside(await browser.PageAsync($"/feeding/today?baby={second}")));
        foreach (var gone in (string[])["Paracetamol", "Vitamin D", "Vit D", "Allergens", "Solids", "Medicine", "Reaction"]) Assert.DoesNotContain(gone, theirs, StringComparison.Ordinal);
        Assert.Contains("Last feed", theirs, StringComparison.Ordinal);
        var more = Browsing.Words(Browsing.Inside(await browser.PageAsync($"/feeding/more?baby={second}")));
        foreach (var gone in (string[])["Medicines", "Vitamin D", "Reactions", "Foods and meals", "Plan"]) Assert.DoesNotContain(gone, more, StringComparison.Ordinal);
        Assert.Contains("Formula guide", more, StringComparison.Ordinal);
        Assert.DoesNotContain("/feeding/charts/solids", Browsing.Inside(await browser.PageAsync($"/feeding/charts?baby={second}")), StringComparison.Ordinal);
        Assert.DoesNotContain("/feeding/log/dose", Browsing.Inside(await browser.PageAsync($"/feeding/log?baby={second}")), StringComparison.Ordinal);
        Assert.DoesNotContain("/feeding/log/dose", await browser.PageAsync($"/feeding/more?baby={second}"), StringComparison.Ordinal);
        var day = $"{DateTime.UtcNow:yyyy-MM-dd}";
        var lines = await api.GetAsync<ListTimelineResponse>($"timeline?from={day}&to={day}&time_zone=UTC&baby_id={second}");
        Assert.Equal([EntryKind.Feed], lines.Entries.Select(e => e.Kind));
        Assert.DoesNotContain("Vit D", lines.Entries[0].Detail, StringComparison.Ordinal);
        Assert.Equal([Switches.Medicines, Switches.VitaminD, Switches.Solids], lines.TurnedOff);
        Assert.Contains("0 of 5", Browsing.Words(await browser.PageAsync($"/feeding/timeline?baby={second}&kind=0")), StringComparison.Ordinal);

        // The other's are as they were: the same words, and the same figures.
        var first = Browsing.Words(Browsing.Inside(await browser.PageAsync("/feeding/today?baby=1")));
        foreach (var there in (string[])["Paracetamol", "Vitamin D", "Allergens", "1 of 6"]) Assert.Equal(Browsing.Words(before).Contains(there, StringComparison.Ordinal), first.Contains(there, StringComparison.Ordinal));
        Assert.Contains("Paracetamol", first, StringComparison.Ordinal);
        Assert.NotNull((await api.GetAsync<GetTodayResponse>("today?time_zone=UTC&baby_id=1")).Medicines.Single(m => m.Id == medicine.Id).Status.LastDoseTime);

        // What's recorded can still be taken out, and is all back.
        Assert.Contains("Paracetamol", await browser.GetStringAsync($"/feeding/files/export?kind=Doses&baby={second}", Ct), StringComparison.Ordinal);
        await app.TurnAsync(Switches.Medicines, true, second);
        Assert.NotNull((await api.GetAsync<GetTodayResponse>($"today?time_zone=UTC&baby_id={second}")).Medicines.Single(m => m.Id == medicine.Id).Status.LastDoseTime);
        Assert.Contains("Paracetamol", Browsing.Words(await browser.PageAsync($"/feeding/today?baby={second}")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_log_sheet_is_right_with_two_kinds_left_with_one_and_with_none()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        foreach (var off in (string[])[Switches.Nappies, Switches.Sleep, Switches.Medicines, Switches.Solids, Switches.Measurements]) await app.TurnAsync(off, false);
        await TilesAsync("feed", "event");
        Assert.Contains("Last feed", Browsing.Words(await browser.PageAsync("/feeding/today")), StringComparison.Ordinal);
        await app.TurnAsync(Switches.Events, false);
        await TilesAsync("feed");
        await app.TurnAsync(Switches.Feeds, false);
        await TilesAsync();
        foreach (var page in (string[])["/feeding/log", "/feeding/today", "/feeding/timeline"]) Assert.Contains("turned off", Browsing.Words(Browsing.Inside(await browser.PageAsync(page))), StringComparison.Ordinal);
        foreach (var page in (string[])["/", "/attention", "/feeding/more", "/feeding/charts", "/feeding/baby"]) await browser.PageAsync(page);
        Assert.Equal("", (await browser.GetStringAsync("/feeding/_parts/card", Ct)).Trim());
        Assert.Equal("[]", await browser.GetStringAsync("/feeding/_parts/attention", Ct));

        async Task TilesAsync(params string[] kinds)
        {
            using var sheet = await browser.PieceAsync(HttpMethod.Get, "/feeding/log/panel", "/feeding/today");
            foreach (var html in (string[])[await sheet.Content.ReadAsStringAsync(Ct), Browsing.Inside(await browser.PageAsync("/feeding/log")), await browser.PageAsync("/feeding/more")])
                Assert.Equal(kinds, System.Text.RegularExpressions.Regex.Matches(html, "href=\"/feeding/log/([a-z]+)\"").Select(m => m.Groups[1].Value));
        }
    }

    [Theory, InlineData(false, false), InlineData(true, false), InlineData(false, true), InlineData(true, true)]
    public async Task A_form_a_phone_kept_from_before_is_told_why_and_stays_in_its_queue(bool household, bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var browser = await app.SignInAsync("sam");
        var (action, nappy) = Browsing.Form(await browser.PageAsync($"/feeding/log/nappy?baby={second}"), "log-nappy", ("wet", "2"));
        var (at, vitamin) = Browsing.Form(await browser.PageAsync($"/feeding/log/feed?baby={second}"), "log-feed", ("vitamin_d", "true"));
        var formula = new Dictionary<string, string>(vitamin) { ["formula"] = "true", ["client_id"] = Rest.NewId() };
        formula.Remove("vitamin_d");
        foreach (var off in (string[])[Switches.Nappies, Switches.VitaminD, Switches.Formula]) await app.TurnAsync(off, false, household ? null : second);

        await KeptAsync(action, nappy, "Nappies is turned off");
        await KeptAsync(at, vitamin, "Vitamin D is turned off");
        await KeptAsync(at, formula, "Formula is turned off");
        foreach (var on in (string[])[Switches.Nappies, Switches.VitaminD, Switches.Formula]) await app.TurnAsync(on, true, household ? null : second);
        Assert.Empty((await api.GetAsync<ListNappiesResponse>($"nappies?baby_id={second}")).Nappies);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);

        // Tried again, as the queue does, it's saved.
        using var saved = await LaterAsync(browser, action, nappy);
        Assert.DoesNotContain("error=", saved.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Single((await api.GetAsync<ListNappiesResponse>($"nappies?baby_id={second}")).Nappies);

        async Task KeptAsync(string to, Dictionary<string, string> fields, string why)
        {
            using var answer = await LaterAsync(browser, to, fields);
            Assert.True(answer.StatusCode == HttpStatusCode.Redirect, $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync(Ct)}");
            var where = Uri.UnescapeDataString(answer.Headers.Location!.ToString());
            Assert.Contains("error=" + why, where, StringComparison.Ordinal);
            Assert.Contains("keep=1", where, StringComparison.Ordinal);
            // Read by the queue at the end of the way there, so that page has to be there.
            await browser.PageAsync(answer.Headers.Location!.ToString());
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_form_open_when_its_turned_off_says_so_and_keeps_what_was_typed(bool household)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var medicine = await api.PostAsync<Medicine>("medicines?baby_id=" + second, new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync($"/feeding/log/dose?baby={second}&medicine={medicine.Id}"), "log-dose", ("notes", "Half of it came back"));
        await app.TurnAsync(Switches.Medicines, false, household ? null : second);

        using var page = await browser.PostAsync(action, new FormUrlEncodedContent(fields), Ct);
        using var sheet = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/dose/panel", "/feeding/today", fields);
        foreach (var answer in (HttpResponseMessage[])[page, sheet])
        {
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            var html = await answer.Content.ReadAsStringAsync(Ct);
            Assert.Contains("Medicines is turned off", Browsing.Words(html), StringComparison.Ordinal);
            Assert.Contains("Nothing was saved", Browsing.Words(html), StringComparison.Ordinal);
            Assert.Equal(("Half of it came back", fields["client_id"], $"{second}"), (Browsing.Form(html, "log-dose").Fields["notes"], Browsing.Form(html, "log-dose").Fields["client_id"], Browsing.Form(html, "log-dose").Fields["baby"]));
        }

        await app.TurnAsync(Switches.Medicines, true, household ? null : second);
        using var saved = await browser.SubmitAsync(await page.Content.ReadAsStringAsync(Ct), "log-dose");
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal("Half of it came back", Assert.Single((await api.GetAsync<ListDosesResponse>($"doses?baby_id={second}")).Doses).Notes);
    }

    [Fact]
    public async Task Vitamin_D_too_soon_is_asked_about_though_medicines_are_off_and_counts_though_its_off_itself()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var drops = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Vitamin D", Active = true, IntervalHours = 20 });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = drops.Id, Time = Rest.Ago(1) });
        await app.TurnAsync(Switches.Medicines, false);
        Assert.Contains("only_if_due", (await api.RefusedAsync(HttpMethod.Post, "feeds?only_if_due=true", new Feed { Breast = true, VitaminD = true })).Keys);
        Assert.False((await api.GetAsync<GetDoseCheckResponse>("doses:check?vitamin_d=true")).Fine);
        var browser = await app.SignInAsync("sam");
        using var asked = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/feed"), "log-feed", ("vitamin_d", "true"));
        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        Assert.Contains("Vitamin D was given", Browsing.Words(await asked.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.Contains("log a feed", Browsing.Words(await browser.PageAsync("/feeding/vitamin-d")), StringComparison.OrdinalIgnoreCase);

        // Ticked on a feed, then turned off: the medicine still can't be given too soon, and the feed keeps it.
        await app.TurnAsync(Switches.Medicines, true);
        await api.SendAsync<DeleteDoseResponse>(HttpMethod.Delete, $"doses/{(await api.GetAsync<ListDosesResponse>("doses")).Doses[0].Id}");
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Formula = true, FormulaMl = 60, VitaminD = true });
        await app.TurnAsync(Switches.VitaminD, false);
        await app.TurnAsync(Switches.Formula, false);
        await app.TurnAsync(Switches.Feeds, false);
        Assert.Equal(MedicineState.Waiting, (await api.GetAsync<GetTodayResponse>("today?time_zone=UTC")).Medicines.Single().Status.State);
        Assert.False((await api.GetAsync<GetDoseCheckResponse>($"doses:check?medicine_id={drops.Id}")).Fine);
        Assert.Contains("With a feed", Browsing.Words(await browser.PageAsync("/feeding/medicines")), StringComparison.Ordinal);
        await app.TurnAsync(Switches.Feeds, true);
        feed.Notes = "Settled well";
        var changed = await api.PutAsync<Feed>($"feeds/{feed.Id}", feed);
        Assert.Equal((true, 60, "Settled well"), (changed.VitaminD, changed.FormulaMl, changed.Notes));
        using var kept = await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/feed/{feed.Id}"), $"log-feed", ("notes", "Slept after"));
        Assert.Equal(HttpStatusCode.Redirect, kept.StatusCode);
        var after = await api.GetAsync<Feed>($"feeds/{feed.Id}");
        Assert.Equal((true, 60, "Slept after"), (after.VitaminD, after.FormulaMl, after.Notes));
        // But a new one isn't offered either, nor taken.
        var fresh = Browsing.Inside(await browser.PageAsync("/feeding/log/feed"));
        Assert.DoesNotContain("name=\"vitamin_d\"", fresh, StringComparison.Ordinal);
        Assert.DoesNotContain("formula", fresh, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["breast", "vitamin_d"], (await api.RefusedAsync(HttpMethod.Post, "feeds", new Feed { Formula = true, VitaminD = true })).Keys.Order());
    }

    [Fact]
    public async Task A_sleep_under_way_is_ended_by_the_next_nappy_and_is_never_lost()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var asleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1), ClientId = Rest.NewId() });
        await app.TurnAsync(Switches.Sleep, false);
        var today = await api.GetAsync<GetTodayResponse>("today?time_zone=UTC");
        Assert.Null(today.CurrentSleep);
        Assert.Contains(Switches.Sleep, today.TurnedOff);
        var browser = await app.SignInAsync("sam");
        Assert.DoesNotContain("Asleep", Browsing.Words(await browser.PageAsync("/feeding/today")), StringComparison.Ordinal);
        await app.TurnAsync(Switches.Sleep, true);
        Assert.Equal(asleep.Id, (await api.GetAsync<GetTodayResponse>("today?time_zone=UTC")).CurrentSleep.Id);
        await app.TurnAsync(Switches.Sleep, false);
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small });
        await app.TurnAsync(Switches.Sleep, true);
        Assert.NotNull((await api.GetAsync<Sleep>($"sleeps/{asleep.Id}")).EndTime);
    }

    [Fact]
    public async Task Nothing_of_whats_off_is_brought_in_from_a_file_and_whats_here_already_is_no_matter()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true });
        var file = await (await api.GetAsync($"/feeding/v1/files/export?kind={(int)FileKind.Everything}&time_zone=UTC", Ct)).Content.ReadAsByteArrayAsync(Ct);
        await app.TurnAsync(Switches.Nappies, false);
        var again = await BringAsync(file);
        Assert.True(again.Code == HttpStatusCode.OK, again.Said);
        await using var other = await FeedingApp.StartAsync(containers);
        using var there = await other.ApiAsync();
        await other.TurnAsync(Switches.Nappies, false);
        var (code, said) = await BringAsync(file, there);
        Assert.Equal(HttpStatusCode.BadRequest, code);
        Assert.Contains("Nappies is turned off", said, StringComparison.Ordinal);
        Assert.Empty((await there.GetAsync<ListFeedsResponse>("feeds")).Feeds);

        async Task<(HttpStatusCode Code, string Said)> BringAsync(byte[] sent, HttpClient? to = null)
        {
            using var answer = await (to ?? api).PostAsync("/feeding/v1/files:import?save=true&time_zone=UTC", new ByteArrayContent(sent) { Headers = { ContentType = new("application/json") } }, Ct);
            return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task What_a_child_reacted_to_is_still_asked_about_and_another_without_solids_isnt_offered()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        await api.PostAsync<Reaction>($"reactions?time_zone=UTC&baby_id={second}", new Reaction { Description = "Rash", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id } });
        await app.TurnAsync(Switches.Solids, false, 1);
        Assert.NotEmpty(await api.RefusedAsync(HttpMethod.Put, $"plans?baby_id={second}", new PlannedMeal { Date = $"{DateTime.UtcNow.AddDays(1):yyyy-MM-dd}", MealOfDay = MealOfDay.Lunch, Items = { new PlannedItem { FoodId = egg.Id } } }));
        var browser = await app.SignInAsync("sam");
        Assert.DoesNotContain("Also for", Browsing.Words(Browsing.Inside(await browser.PageAsync($"/feeding/log/solids?baby={second}"))), StringComparison.Ordinal);
        Assert.Contains("also_for", (await api.RefusedAsync(HttpMethod.Post, "servings", new CreateServingsRequest { BabyId = second, TimeZone = "UTC", NewFoods = { new NewFood { Name = "Pear" } }, AlsoFor = { 1 } })).Keys);
        Assert.Empty((await api.GetAsync<ListServingsResponse>($"servings?first={DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}&baby_id={second}")).Servings);
    }

    [Fact]
    public async Task Another_childs_page_is_offered_and_kept_only_where_they_have_it()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        await app.TurnAsync(Switches.Solids, false, second);
        var browser = await app.SignInAsync("sam");
        async Task<string> ToJayAsync(string from) => WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(await browser.PageAsync(from), $"<a href=\"([^\"]*)\" data-child=\"{second}\"").Groups[1].Value);
        foreach (var gone in (string[])["foods", "solids", "reactions", "log/solids", "charts/solids"]) Assert.Equal($"/feeding/today?baby={second}", await ToJayAsync($"/feeding/{gone}?baby=1"));
        foreach (var there in (string[])["medicines", "log/dose", "charts/sleep", "timeline", "more"]) Assert.Equal($"/feeding/{there}?baby={second}", await ToJayAsync($"/feeding/{there}?baby=1"));
        var saves = JsonNode.Parse(await browser.GetStringAsync("/feeding/offline/data", Ct))!["saves"]!.AsArray().Select(s => (string)s!["url"]!).ToList();
        Assert.Equal(["/feeding/log/reaction?baby=1", "/feeding/log/solids?baby=1"], saves.Where(u => (u.Contains("solids", StringComparison.Ordinal) || u.Contains("reaction", StringComparison.Ordinal)) && u.Contains('?', StringComparison.Ordinal)).Order());
        Assert.Contains($"/feeding/log/dose?baby={second}", saves);
        await app.TurnAsync(Switches.Solids, false);
        Assert.DoesNotContain("solids", await browser.GetStringAsync("/feeding/offline/data", Ct), StringComparison.Ordinal);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_childs_page_has_their_own_switches_and_with_one_child_only_the_way_to_foyers(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        using var api = await app.ApiAsync();
        var adult = await app.SignInAsync("sam");
        var alone = Browsing.Inside(await adult.PageAsync("/feeding/baby"));
        Assert.DoesNotContain("role=\"switch\"", alone, StringComparison.Ordinal);
        Assert.Contains("Foyer's settings", Browsing.Words(alone), StringComparison.Ordinal);
        Assert.DoesNotContain(Switches.Solids + "-1", await adult.PageAsync("/settings/apps/feeding"), StringComparison.Ordinal);

        var second = await ChildrenTests.SecondAsync(api, "Jay");
        await app.TurnAsync(Switches.Events, false);
        var page = Browsing.Inside(await adult.PageAsync($"/feeding/baby?baby={second}"));
        var words = Browsing.Words(page);
        Assert.Contains("You won't see when a dose is due or was last given.", words, StringComparison.Ordinal);
        Assert.Contains("You won't see warnings about foods there's been a reaction to.", words, StringComparison.Ordinal);
        Assert.Contains("Off for every child, in Foyer's settings : other milk and events", words, StringComparison.Ordinal);
        Assert.Equal(Switches.All.Count(f => f.ForEach) - 2, System.Text.RegularExpressions.Regex.Count(page, "role=\"switch\""));
        var from = page.IndexOf($"value=\"{Switches.Solids}\"", StringComparison.Ordinal);
        var form = page[page.LastIndexOf("<form", from, StringComparison.Ordinal)..];
        var (action, fields) = Browsing.Form(form[..(form.IndexOf("</form>", StringComparison.Ordinal) + 7)], "feature", ("on", "false"));
        Assert.Equal($"{second}", fields["baby"]);
        using (var turned = await adult.PostAsync(action, new FormUrlEncodedContent(fields), Ct)) Assert.Contains($"/feeding/baby?done=feature&baby={second}", turned.Headers.Location!.ToString(), StringComparison.Ordinal);
        await UntilAsync(HttpStatusCode.NotFound);

        // Chosen for them, there's a way back to what everyone has. Not when something else was chosen since the page was shown.
        page = Browsing.Inside(await adult.PageAsync($"/feeding/baby?baby={second}"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "Same as everyone</button>"));
        var back = new Dictionary<string, string>(fields) { ["seen"] = "true" };
        using (var newer = await adult.PostAsync(action + "/reset", new FormUrlEncodedContent(back), Ct)) 
        {
            // It says which wasn't changed, and that's where it leads: in the row itself, as in Foyer's own settings.
            var why = newer.Headers.Location!.ToString();
            Assert.Contains("done=feature-not&refused=on-solids&", why, StringComparison.Ordinal);
            Assert.EndsWith("#on-solids-wrong", why, StringComparison.Ordinal);
            var refused = Browsing.Inside(await adult.PageAsync(why));
            Assert.Matches("(?s)value=\"feeding.solids\"(?:(?!</form>).)*<p class=\"wrong\" id=\"on-solids-wrong\">That wasn.{1,6}t changed. Try again.</p>(?:(?!</form>).)*aria-describedby=\"on-solids-about on-solids-wrong\"", refused);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(refused, "That wasn.{1,6}t changed"));
        }


        back["seen"] = "false";
        using (var same = await adult.PostAsync(action + "/reset", new FormUrlEncodedContent(back), Ct)) Assert.Contains("done=feature&", same.Headers.Location!.ToString(), StringComparison.Ordinal);
        await UntilAsync(HttpStatusCode.OK);
        Assert.DoesNotContain("Same as everyone", await adult.PageAsync($"/feeding/baby?baby={second}"), StringComparison.Ordinal);
        using (var again = await adult.PostAsync(action, new FormUrlEncodedContent(fields), Ct)) Assert.Contains("done=feature&", again.Headers.Location!.ToString(), StringComparison.Ordinal);
        await UntilAsync(HttpStatusCode.NotFound);

        await adult.PageAsync("/feeding/solids?baby=1");
        // Without a child it's nobody's, and never the household's.
        fields.Remove("baby");
        back.Remove("baby");
        using (var nobodys = await adult.PostAsync(action + "/reset", new FormUrlEncodedContent(back), Ct)) Assert.Contains("done=feature-not", nobodys.Headers.Location!.ToString(), StringComparison.Ordinal);
        using (var nobody = await adult.PostAsync(action, new FormUrlEncodedContent(fields), Ct)) Assert.Contains("done=feature-not", nobody.Headers.Location!.ToString(), StringComparison.Ordinal);
        await Task.Delay(2500, Ct);
        await adult.PageAsync("/feeding/solids?baby=1");

        // Left alone with it, they have their switches still, or nothing would say why it's gone.
        await api.SendAsync<DeleteBabyResponse>(HttpMethod.Delete, "babies/1");
        Assert.Contains("role=\"switch\"", Browsing.Inside(await adult.PageAsync("/feeding/baby")), StringComparison.Ordinal);

        async Task UntilAsync(HttpStatusCode solids)
        {
            for (var tries = 0; (await adult.GetAsync($"/feeding/solids?baby={second}", Ct)).StatusCode != solids; tries++)
            {
                Assert.True(tries < 60, $"Solids never answered {solids}.");
                await Task.Delay(100, Ct);
            }
        }
    }

    [Fact]
    public async Task Home_what_needs_a_look_and_search_leave_out_whats_off_for_each_child()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren", UpdateTime = (await api.GetAsync<Baby>("baby")).UpdateTime });
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        foreach (var baby in (int[])[1, second]) await api.PostAsync<Event>($"events?baby_id={baby}", new Event { Title = "Zoo visit", Category = EventCategory.Other });
        await app.TurnAsync(Switches.VitaminD, false, second);
        await app.TurnAsync(Switches.Events, false, second);
        await app.TurnAsync(Switches.Feeds, false, 1);
        var browser = await app.SignInAsync("sam");
        var look = JsonNode.Parse(await browser.GetStringAsync("/feeding/_parts/attention", Ct))!.AsArray();
        // On feeds it can't be ticked, so the way is to its own page.
        Assert.Equal(["Vitamin D for Wren, not given yet"], look.Select(i => (string)i!["title"]!));
        Assert.Contains("/feeding/vitamin-d", look[0]!.ToJsonString(), StringComparison.Ordinal);
        using var search = await browser.SubmitAsync(await browser.PageAsync("/search"), "search", ("q", "Zoo"));
        var found = Browsing.Words(await search.Content.ReadAsStringAsync(Ct));
        // Too slow an answer is left out, and would look like nothing found.
        Assert.DoesNotContain("isn't available just now", found, StringComparison.Ordinal);
        Assert.Contains("Wren: Event", found, StringComparison.Ordinal);
        Assert.DoesNotContain("Jay: Event", found, StringComparison.Ordinal);
        await browser.PageAsync("/feeding/today?baby=1");
        Assert.DoesNotContain("Last feed", Browsing.Words(await browser.GetStringAsync("/feeding/_parts/card", Ct)), StringComparison.Ordinal);
    }
}
