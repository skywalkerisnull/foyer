using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Tests.Web;

/// <summary>A page shows one child's records, and what's sent from it is theirs, whatever has been looked at since.</summary>
public class ChildrenPagesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Baby(string html, string form) => Browsing.Form(html, form).Fields.GetValueOrDefault("baby") ?? "none";

    [Fact]
    public async Task With_one_child_a_form_says_whose_it_is_and_nothing_else_does()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var browser = await app.SignInAsync("sam");
        var home = await browser.PageAsync("/feeding/today");
        Assert.DoesNotContain("?baby=", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Wren", await browser.PageAsync("/"), StringComparison.Ordinal);
        var page = await browser.PageAsync("/feeding/log/feed");
        Assert.Equal("1", Baby(page, "log-feed"));
        // One kept on a phone from before a second was added is still the first's.
        var second = await ChildrenTests.SecondAsync(api);
        using var late = await browser.SubmitAsync(page, "log-feed", ("breast_minutes", "12"));
        Assert.Equal(HttpStatusCode.Redirect, late.StatusCode);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);
    }

    [Fact]
    public async Task What_a_form_carries_counts_and_not_what_was_looked_at_last()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var browser = await app.SignInAsync("sam");
        // Nothing said yet: the first.
        Assert.Equal("1", Baby(await browser.PageAsync("/feeding/log/feed"), "log-feed"));
        var theirs = await browser.PageAsync($"/feeding/log/feed?baby={second}");
        Assert.Equal($"{second}", Baby(theirs, "log-feed"));
        // Remembered.
        Assert.Equal($"{second}", Baby(await browser.PageAsync("/feeding/log/feed"), "log-feed"));
        // Another tab goes back to the first, and then this one's form is sent.
        await browser.PageAsync("/feeding/today?baby=1");
        using var saved = await browser.SubmitAsync(theirs, "log-feed", ("breast_minutes", "12"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Single((await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds);
        Assert.Empty((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds);

        // One that carries none is refused, whatever its address and the cookie say.
        var (_, fields) = Browsing.Form(theirs, "log-feed", ("breast_minutes", "17"), ("baby", null));
        using var refused = await browser.PostAsync("/feeding/log/feed?baby=1", new FormUrlEncodedContent(fields), Ct);
        var again = await browser.PageAsync(refused.Headers.Location!.ToString());
        Assert.Contains("nothing was saved", Browsing.Words(again), StringComparison.Ordinal);
        Assert.Contains($"/feeding/log/feed?baby={second}", again, StringComparison.Ordinal);
        // From a phone's queue it's said in the address, which is where the queue looks.
        using var late = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/feeding/log/feed") { Headers = { { "X-Foyer-Change", Rest.NewId() } }, Content = new FormUrlEncodedContent(fields) }, Ct);
        Assert.Contains("error=", late.Headers.Location!.ToString(), StringComparison.Ordinal);
        using var panel = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/feed/panel", "/feeding/today", fields);
        Assert.False(panel.Headers.Contains("HX-Redirect"));
        Assert.Equal(1, (await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds.Count + (await api.GetAsync<ListFeedsResponse>($"feeds?baby_id={second}")).Feeds.Count);
    }

    [Fact]
    public async Task A_page_keeping_itself_up_to_date_isnt_someone_choosing()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, FormulaMl = 222 });
        var browser = await app.SignInAsync("sam");
        Assert.Contains("data-baby=\"1\"", await browser.PageAsync("/feeding/today?baby=1"), StringComparison.Ordinal);
        using var live = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/feeding/today?baby={second}") { Headers = { { "X-Foyer-Live", "1" } } }, Ct);
        Assert.Matches(@"(?<![0-9a-f])222(?![0-9a-f])", await live.Content.ReadAsStringAsync(Ct));
        var after = await browser.PageAsync("/feeding/today");
        Assert.Contains("data-baby=\"1\"", after, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?<![0-9a-f])222(?![0-9a-f])", after);
        // What opens from a page is for the page's child.
        Assert.Contains($"/feeding/log/feed/panel?baby={second}", await browser.PageAsync($"/feeding/today?baby={second}"), StringComparison.Ordinal);
        // One that isn't there isn't quietly another.
        using var nobody = await browser.GetAsync("/feeding/today?baby=99", Ct);
        Assert.Equal(HttpStatusCode.NotFound, nobody.StatusCode);
    }

    [Fact]
    public async Task What_needs_a_look_goes_child_by_child()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var browser = await app.SignInAsync("sam");
        Assert.Contains("Vitamin D, not given yet", Browsing.Words(await browser.PageAsync("/")), StringComparison.Ordinal);
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        // Both at once, each of them their own.
        var both = await browser.PageAsync("/");
        // The card is about one of them, though these go through both as it's made.
        Assert.Contains("Feeding, Wren", Browsing.Words(both), StringComparison.Ordinal);
        foreach (var (name, id) in new[] { ("Wren", 1), ("Jay", second) })
        {
            Assert.Contains($"Vitamin D for {name}, not given yet", Browsing.Words(both), StringComparison.Ordinal);
            Assert.Contains($"/feeding/log/feed?baby={id}", both, StringComparison.Ordinal);
        }

        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Breast = true, VitaminD = true });
        var one = Browsing.Words(await browser.PageAsync("/"));
        Assert.DoesNotContain("Vitamin D for Wren", one, StringComparison.Ordinal);
        Assert.Contains("Vitamin D for Jay", one, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_put_away_is_shown_only_when_asked_for_and_then_by_name()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, FormulaMl = 222 });
        var browser = await app.SignInAsync("sam");
        // With two, each page says whose it is.
        Assert.Contains("Jay", Browsing.Words(await browser.PageAsync($"/feeding/today?baby={second}")), StringComparison.Ordinal);
        await ChildrenTests.PutAwayAsync(api, second);

        // This browser last looked at the one who's now put away.
        Assert.DoesNotMatch(@"(?<![0-9a-f])222(?![0-9a-f])", await browser.PageAsync("/"));
        var today = await browser.PageAsync("/feeding/today");
        Assert.Contains("data-baby=\"1\"", today, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?<![0-9a-f])222(?![0-9a-f])", today);
        Assert.Equal("1", Baby(await browser.PageAsync("/feeding/log/feed"), "log-feed"));

        // Asked for, it's them, and it says so. What's opened from there is theirs too.
        var theirs = await browser.PageAsync($"/feeding/today?baby={second}");
        Assert.Matches(@"(?<![0-9a-f])222(?![0-9a-f])", theirs);
        Assert.Contains("Jay, put away", Browsing.Words(theirs), StringComparison.Ordinal);
        Assert.Contains($"/feeding/log/feed?baby={second}", theirs, StringComparison.Ordinal);
        foreach (var path in (string[])["log/feed", "log/dose", "log/feed/panel", "timeline", "medicines", "charts/intake"])
            Assert.Contains("Jay, put away", Browsing.Words(await browser.PageAsync($"/feeding/{path}?baby={second}")), StringComparison.Ordinal);
        Assert.Contains("data-baby=\"1\"", await browser.PageAsync("/feeding/today"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_phone_sends_later_isnt_someone_choosing()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync("/feeding/log/feed?baby=1"), "log-feed", ("breast_minutes", "12"));
        await browser.PageAsync($"/feeding/today?baby={second}");
        using var late = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, action) { Headers = { { "X-Foyer-Change", Rest.NewId() } }, Content = new FormUrlEncodedContent(fields) }, Ct);
        Assert.DoesNotContain("error=", late.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds);
        Assert.Equal($"{second}", Baby(await browser.PageAsync("/feeding/log/feed"), "log-feed"));
    }

    /// <summary>Another tab went on to the first since. "Saved" over the first's page would look as if it were theirs.</summary>
    [Fact]
    public async Task What_was_done_is_said_on_the_page_of_the_child_it_was_done_for()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var whose = $"baby={second}";
        var pear = await api.PostAsync<Food>($"foods?baby_id={second}", new Food { Name = "Pear", Tier = FoodTier.Ingredient });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { BabyId = second, FoodIds = { pear.Id }, TimeZone = "Australia/Brisbane" });
        var medicine = await api.PostAsync<Medicine>($"medicines?baby_id={second}", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 4, PeriodHours = 24, Active = true });
        var browser = await app.SignInAsync("sam");
        var sitting = Regex.Match(await browser.PageAsync($"/feeding/solids?{whose}"), "href=\"(/feeding/solids/sitting/[a-z0-9-]+)").Groups[1].Value;
        string? gone = null;
        foreach (var (path, form) in new[] { ($"/feeding/medicines/{medicine.Id}", "medicine"), ("/feeding/formula", "formula"), (sitting, "sitting"), (sitting, "delete"), ($"/feeding/medicines/{medicine.Id}", "delete") })
        {
            var page = await browser.PageAsync($"{path}?{whose}");
            await browser.PageAsync("/feeding/today?baby=1");
            using var sent = await browser.SubmitAsync(page, form);
            gone = sent.Headers.Location?.ToString() ?? "";
            Assert.True(gone.Contains("done=", StringComparison.Ordinal) && Regex.IsMatch(gone, $"[?&]{whose}(&|$)"), $"{path} {form}: {sent.StatusCode} {gone}");
        }

        // And so is the way back.
        await browser.PageAsync("/feeding/today?baby=1");
        var back = await browser.PageAsync(gone!);
        await browser.PageAsync("/feeding/today?baby=1");
        var undo = WebUtility.HtmlDecode(Regex.Match(back, "action=\"(/feeding/medicines/[0-9]+/restore[^\"]*)\"").Groups[1].Value);
        using var restored = await browser.PostAsync(undo, new FormUrlEncodedContent(Browsing.Form(back, $"{second}").Fields), Ct);
        Assert.EndsWith(whose, restored.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Another tab may have gone on to another child since.</summary>
    [Fact]
    public async Task Moving_about_a_chart_or_the_timeline_stays_with_the_child()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds?baby_id=1", new Feed { Formula = true, FormulaMl = 111 });
        string[] pages = ["/feeding/charts/intake", "/feeding/charts/sleep", "/feeding/timeline?view=list&days=30"];
        var browser = await app.SignInAsync("sam");
        foreach (var path in pages) Assert.DoesNotMatch("[?;]baby=|<form [^>]*method=\"get\"[^>]*>\\s*<input type=\"hidden\" name=\"baby\"", await browser.PageAsync(path));
        var second = await ChildrenTests.SecondAsync(api);
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, FormulaMl = 222 });
        await browser.PageAsync($"/feeding/today?baby={second}");
        List<string> links = [];
        foreach (var path in pages)
        {
            var html = await browser.PageAsync(path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "baby=1");
            // But for the switcher, which is the way to another.
            var main = Regex.Replace(html[html.IndexOf("<div class=\"wrap", StringComparison.Ordinal)..], "<nav class=\"seg mini kids\".*?</nav>", "", RegexOptions.Singleline);
            links.AddRange(Regex.Matches(main, "href=\"(/feeding/(?:charts|timeline|lumen)[^\"]*)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)));
            if (path.Contains("timeline", StringComparison.Ordinal)) Assert.Matches("<form [^>]*method=\"get\"[^>]*>\\s*<input type=\"hidden\" name=\"baby\" value=\"1\"", main);
        }

        Assert.True(links.Count > 15, $"{links.Count}");
        Assert.All(links, l => Assert.Contains("baby=1", l, StringComparison.Ordinal));
        await browser.PageAsync($"/feeding/today?baby={second}");
        var figures = await browser.PageAsync(links.Single(l => l.StartsWith("/feeding/charts/intake/figures", StringComparison.Ordinal)));
        Assert.Matches(@"(?<![0-9a-f])111(?![0-9a-f])", figures);
        Assert.DoesNotMatch(@"(?<![0-9a-f])222(?![0-9a-f])", figures);
    }

    /// <summary>Whatever another tab has gone on to, and for one who's put away, who is only shown when the address says so.</summary>
    [Fact]
    public async Task Every_way_on_from_a_page_stays_with_its_child()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren", BirthDate = "2026-05-01" });
        var egg = await api.FoodAsync("Egg", allergen: true);
        var cake = await api.PostAsync<Food>("foods", new Food { Name = "Cake", Tier = FoodTier.Food, MadeFrom = { egg.Id } });
        var pear = await api.FoodAsync("Pear");
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = pear.Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { egg.Id, pear.Id }, TimeZone = "Australia/Brisbane" });
        await api.PostAsync<Reaction>("reactions?time_zone=UTC", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id }, Time = Rest.Ago(1) });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 7.1 });
        await api.PostAsync<Event>("events", new Event { Title = "Rolled over", Category = EventCategory.Other });
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var browser = await app.SignInAsync("sam");
        await browser.PageAsync($"/feeding/today?baby={second}");
        List<string> lost = [];
        var ways = 0;
        foreach (var path in (string[])["today", "timeline", "timeline?view=list", "more", "solids", "solids/plan", "foods", "foods?view=table", "foods?view=tree", "foods?view=graph", $"foods/{egg.Id}", $"foods/{pear.Id}", $"foods/{cake.Id}", $"meals/{meal.Id}", "reactions",
            "events", "observations", "observations?kind=weight", "medicines", $"medicines/{medicine.Id}", "vitamin-d", "formula", "sleep", "charts", "charts/growth", "charts/medicines?range=own&from=2026-12-01", "files", "baby", "log", "log/dose", "log/solids"])
        {
            using var got = await browser.GetAsync($"/feeding/{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}baby=1", Ct);
            if (got.StatusCode == HttpStatusCode.NotFound) { lost.Add($"{path} isn't there"); continue; }
            var html = await got.Content.ReadAsStringAsync(Ct);
            var main = html[html.IndexOf("id=\"main\"", StringComparison.Ordinal)..];
            // The next asks for no child, whatever this page did.
            await browser.PageAsync($"/feeding/today?baby={second}");
            foreach (Match m in Regex.Matches(main, " href=\"(/feeding/[^\"]*)\""))
            {
                var to = WebUtility.HtmlDecode(m.Groups[1].Value);
                ways++;
                if (!Regex.IsMatch(to, $"[?&]baby=(1|{second})(&|#|$)")) lost.Add($"{path}: {to}");
            }

            foreach (Match m in Regex.Matches(main, "<form [^>]*method=\"get\".*?</form>", RegexOptions.Singleline)) if (!m.Value.Contains("name=\"baby\" value=\"1\"", StringComparison.Ordinal)) lost.Add($"{path}: a form");
        }

        Assert.True(ways > 150, $"{ways}");
        Assert.True(lost.Count == 0, string.Join('\n', lost.Distinct()));
    }

    /// <summary>The page and what's round it are drawn at the same time, and each finds out whose page it is. Only one may write that down.</summary>
    [Fact]
    public async Task Going_back_and_forth_between_children_always_works()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var browser = await app.SignInAsync("sam");
        List<string> failed = [];
        for (var turn = 0; turn < 150; turn++)
        {
            var baby = turn % 2 == 0 ? second : 1;
            using var got = await browser.GetAsync($"/feeding/{(turn % 3 == 0 ? "charts" : "today")}?baby={baby}", Ct);
            if (got.StatusCode != HttpStatusCode.OK) failed.Add($"{turn}: {(int)got.StatusCode}");
            else if (Regex.Count(await got.Content.ReadAsStringAsync(Ct), "class=\"fd round\"|class=\"whose\"") != 2) failed.Add($"{turn}: without what's round it");
            else if (got.Headers.TryGetValues("Set-Cookie", out var set) is false || set.Count(c => c.StartsWith("feeding_baby=", StringComparison.Ordinal)) != 1) failed.Add($"{turn}: not remembered once");
        }

        Assert.True(failed.Count == 0, string.Join(", ", failed));
    }

    /// <summary>A food's page is one child's: what they reacted to, and a button that records it at once.</summary>
    [Fact]
    public async Task A_foods_page_and_what_was_logged_from_it_say_whose()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var pear = await api.FoodAsync("Pear");
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = pear.Id } } });
        var browser = await app.SignInAsync("sam");
        const string Lead = "<a [^>]*aria-current=\"page\"[^>]*>(<svg.*?</svg>)?{0}</a>";
        Assert.DoesNotMatch(string.Format(System.Globalization.CultureInfo.InvariantCulture, Lead, "Wren"), await browser.PageAsync($"/feeding/foods/{pear.Id}"));
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        foreach (var path in (string[])[$"foods/{pear.Id}", $"meals/{meal.Id}"])
        {
            var page = await browser.PageAsync($"/feeding/{path}?baby={second}");
            Assert.Contains($"data-baby=\"{second}\"", page[page.IndexOf("id=\"main\"", StringComparison.Ordinal)..], StringComparison.Ordinal);
            Assert.Matches(string.Format(System.Globalization.CultureInfo.InvariantCulture, Lead, "Jay"), page);
            var what = Regex.Match(page, "form=\"log-now\"[^>]*name=\"what\" value=\"([^\"]+)\"|name=\"what\" value=\"([^\"]+)\"[^>]*form=\"log-now\"");
            Assert.True(what.Success);
            using var logged = await browser.SubmitAsync(page, "log-now", ("what", what.Groups[1].Value + what.Groups[2].Value));
            Assert.Matches("recorded for Jay", Browsing.Words(await browser.PageAsync(logged.Headers.Location!.ToString())));
        }
    }

    [Fact]
    public async Task The_last_feed_over_a_page_is_its_childs_and_says_so()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var browser = await app.SignInAsync("sam");
        static string Row(string html) => Regex.Match(html, "<div class=\"fd round\".*?</p>", RegexOptions.Singleline).Value;
        Assert.DoesNotContain("Wren", Row(await browser.PageAsync("/feeding/today")), StringComparison.Ordinal);
        await ChildrenTests.SecondAsync(api, "Jay");
        var said = 0;
        for (var turn = 0; turn < 10; turn++)
        {
            // On a busy machine it may be empty, for the page to ask again, but it's always there to be filled in.
            var row = Row(await browser.PageAsync("/feeding/today?baby=1"));
            Assert.Contains("id=\"live-round\"", row, StringComparison.Ordinal);
            Assert.DoesNotContain("Jay", row, StringComparison.Ordinal);
            if (row.Contains("data-baby=\"1\"", StringComparison.Ordinal) && row.Contains("Wren", StringComparison.Ordinal)) said++;
        }

        Assert.True(said > 0, "Never said whose last feed it is.");
    }

    /// <summary>A form that comes back is still its child's page, with what's round it, whoever was looked at last.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_round_a_form_that_comes_back_is_its_childs(bool several)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Logging:LogLevel:Foyer.Host.Parts=Error");
        using var heard = new Heard();
        app.Own.GetRequiredService<ILoggerFactory>().AddProvider(heard);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var (baby, name, other) = several ? (await ChildrenTests.SecondAsync(api, "Jay"), "Jay", "Wren") : (1, "Wren", "Jay");
        var medicine = await api.PostAsync<Medicine>($"medicines?baby_id={baby}", new Medicine { Name = "Panadol", IntervalHours = 6, Active = true });
        await api.PostAsync<Dose>($"doses?baby_id={baby}", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(5) });
        await api.PostAsync<Feed>($"feeds?baby_id={baby}", new Feed { Breast = true, BreastMinutes = 12, Time = Rest.Ago(3) });
        var browser = await app.SignInAsync("sam");
        var (dose, files) = (await browser.PageAsync($"/feeding/log/dose?medicine={medicine.Id}&baby={baby}"), await browser.PageAsync($"/feeding/files?baby={baby}"));

        async Task<string> TooSoonAsync()
        {
            using var asked = await browser.SubmitAsync(dose, "log-dose");
            var html = await asked.Content.ReadAsStringAsync(Ct);
            Assert.Contains("needs 6h between doses", Browsing.Words(html), StringComparison.Ordinal);
            return html;
        }

        async Task<string> WrongFileAsync()
        {
            using var form = new MultipartFormDataContent();
            foreach (var (field, value) in Browsing.Form(files, "check").Fields.Where(f => f.Key != "file")) form.Add(new StringContent(value), field);
            form.Add(new StringContent("not one of ours"), "file", "notes.txt");
            using var asked = await browser.PostAsync("/feeding/files", form, Ct);
            var html = await asked.Content.ReadAsStringAsync(Ct);
            Assert.Matches("id=\"file-error\"[^>]*>[^<]", html);
            return html;
        }

        foreach (var send in (Func<Task<string>>[])[TooSoonAsync, WrongFileAsync])
        {
            var (above, beside) = (false, false);
            // On a busy machine either may be left out, but it's never the other's.
            for (var turn = 0; turn < 10 && !(above && beside); turn++)
            {
                if (several) await browser.PageAsync("/feeding/today?baby=1");
                var html = await send();
                var row = Regex.Match(html, "<div class=\"fd round\".*?</p>", RegexOptions.Singleline).Value;
                var side = Regex.Match(html, "<a class=\"whose\".*?</a>", RegexOptions.Singleline).Value;
                Assert.DoesNotContain(other, row + side, StringComparison.Ordinal);
                above |= row.Contains($"data-baby=\"{baby}\"", StringComparison.Ordinal) && Browsing.Words(row).Contains(several ? "Jay: last feed" : "Last feed", StringComparison.Ordinal);
                beside |= side.Contains(name, StringComparison.Ordinal);
            }

            Assert.True(above && beside, $"{send.Method.Name}: above {above}, beside {beside}. {heard}");
        }

        Assert.Equal("", heard.ToString());
        if (!several) return;

        // The form's child, whoever its address says.
        var upload = Browsing.Form(files, "check").Fields;
        var (action, fields) = Browsing.Form(dose, "log-dose");
        Assert.Equal($"{baby}", fields["baby"]);
        await RoundAsync($"{action}?baby=1", fields, name);
        // One that says no child, as from before there were several, and one whose child has been removed since: nobody's.
        await RoundAsync("/feeding/files", upload.Where(f => f.Key != "baby"), null);
        var gone = await ChildrenTests.SecondAsync(api, "Robin");
        await api.SendAsync<DeleteBabyResponse>(HttpMethod.Delete, $"babies/{gone}");
        upload["baby"] = $"{gone}";
        await RoundAsync("/feeding/files", upload, null, HttpStatusCode.NotFound);
        Assert.Equal("", heard.ToString());

        async Task RoundAsync(string to, IEnumerable<KeyValuePair<string, string>> sent, string? whose, HttpStatusCode status = HttpStatusCode.OK)
        {
            await browser.PageAsync("/feeding/today?baby=1");
            var (row, side) = ("", "");
            for (var turn = 0; turn < (status == HttpStatusCode.OK ? 10 : 1) && (row.Length == 0 || whose is not null && !(row.Contains(whose, StringComparison.Ordinal) && side.Contains(whose, StringComparison.Ordinal))); turn++)
            {
                using var got = await browser.PostAsync(to, new FormUrlEncodedContent(sent), Ct);
                var html = await got.Content.ReadAsStringAsync(Ct);
                Assert.True(got.StatusCode == status, $"{to}: {(int)got.StatusCode}");
                (row, side) = (Regex.Match(html, "<div class=\"fd round\".*?</nav>", RegexOptions.Singleline).Value, Regex.Match(html, "<a class=\"whose\".*?</a>", RegexOptions.Singleline).Value);
                Assert.DoesNotContain("Wren", row + side, StringComparison.Ordinal);
            }

            // A page that isn't there may have nothing round it.
            if (status == HttpStatusCode.OK) Assert.NotEqual("", row);
            if (whose is not null)
            {
                Assert.Contains(whose, row, StringComparison.Ordinal);
                Assert.Contains(whose, side, StringComparison.Ordinal);
                return;
            }

            // Nor anything for the page to ask again about, which would be given whoever was looked at last.
            Assert.DoesNotMatch("Jay|Robin", row + side);
            Assert.DoesNotContain("live-round", row, StringComparison.Ordinal);
            Assert.Equal("", side);
        }
    }

    private sealed class Heard : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> said = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { if (IsEnabled(logLevel)) said.Enqueue($"{formatter(state, exception)} {exception?.GetType().Name}"); }
        public override string ToString() => string.Join('\n', said);
        public void Dispose() { }
    }

    /// <summary>The list is the household's. Whether each child is given one, and any limits of their own, are theirs.</summary>
    [Fact]
    public async Task A_medicines_page_says_whats_for_every_child_and_stops_it_for_one()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var id = (await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true })).Id;
        var browser = await app.SignInAsync("sam");
        string[] pages = ["/feeding/medicines", $"/feeding/medicines/{id}", "/feeding/medicines/new"];
        foreach (var path in pages) Assert.DoesNotMatch("every child|own limits|Wren|Only for", Browsing.Words(Browsing.Inside(await browser.PageAsync(path))));
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        foreach (var path in pages) Assert.Contains("for every child", Browsing.Words(await browser.PageAsync(path + "?baby=1")), StringComparison.Ordinal);
        // Deleting is for them all too, and is said where it's pressed.
        Assert.Matches("Delete it It goes for every child", Browsing.Words(await browser.PageAsync($"/feeding/medicines/{id}?baby=1")));

        // Nobody has said the second has it, so there's nothing to give, and it isn't called stopped.
        var list = await browser.PageAsync($"/feeding/medicines?baby={second}");
        Assert.Contains("Nobody has said Jay has it", Browsing.Words(list), StringComparison.Ordinal);
        Assert.DoesNotMatch("May be given now|No longer given", Browsing.Words(list));
        Assert.DoesNotContain($"/feeding/log/dose?medicine={id}", list, StringComparison.Ordinal);
        var form = Browsing.Words(await browser.PageAsync($"/feeding/log/dose?medicine={id}&baby={second}"));
        Assert.DoesNotContain("Panadol", form, StringComparison.Ordinal);
        Assert.Contains("No medicine is given to Jay yet", form, StringComparison.Ordinal);

        async Task<string> PressAsync(int baby, string says)
        {
            var page = await browser.PageAsync($"/feeding/medicines?baby={baby}");
            Assert.Matches(says, Browsing.Words(page));
            var button = Regex.Match(page, "<button[^>]*form=\"given\"[^>]*>").Value;
            // Another tab goes on to the other child first.
            await browser.PageAsync($"/feeding/today?baby={(baby == 1 ? second : 1)}");
            using var sent = await browser.PostAsync(Regex.Match(button, "formaction=\"([^\"]+)\"").Groups[1].Value, new FormUrlEncodedContent(Browsing.Form(page, "given", ("given", Regex.Match(button, " value=\"([^\"]+)\"").Groups[1].Value)).Fields), Ct);
            return Browsing.Words(await browser.PageAsync(sent.Headers.Location!.ToString()));
        }

        async Task<(bool, bool)> GivenAsync() => ((await api.GetAsync<Medicine>($"medicines/{id}?baby_id=1")).Active, (await api.GetAsync<Medicine>($"medicines/{id}?baby_id={second}")).Active);
        Assert.Contains("May be given now", await PressAsync(second, "Jay has it\\s*: Panadol"), StringComparison.Ordinal);
        Assert.Equal((true, true), await GivenAsync());
        Assert.Contains("No longer given", await PressAsync(1, "Stop\\s+giving Panadol\\s+for Wren"), StringComparison.Ordinal);
        Assert.Equal((false, true), await GivenAsync());
        Assert.Matches("Start giving it to Wren again", Browsing.Words(await browser.PageAsync($"/feeding/medicines/{id}?baby=1")));
        Assert.Matches("Stop giving it to Jay", Browsing.Words(await browser.PageAsync($"/feeding/medicines/{id}?baby={second}")));
        await PressAsync(1, "Start again\\s+giving Panadol\\s+for Wren");
        Assert.Equal((true, true), await GivenAsync());
    }

    [Fact]
    public async Task A_childs_own_limits_are_typed_on_their_page_and_a_new_medicine_asks_about_the_others()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        await ChildrenTests.SecondAsync(api, "Robin");
        var browser = await app.SignInAsync("sam");
        var blank = await browser.PageAsync("/feeding/medicines/new?baby=1");
        // Asked, and never assumed.
        Assert.Matches($"<input(?![^>]*checked)[^>]*name=\"also_baby_ids\"[^>]*value=\"{second}\"", blank);
        Assert.Contains("Who else has it? Jay Robin", Browsing.Words(blank), StringComparison.Ordinal);
        // Its answer stays ticked when something else is wrong.
        using var refused = await browser.SubmitAsync(blank, "medicine", ("name", ""), ("interval_hours", "4"), ("also_baby_ids", $"{second}"));
        var again = await refused.Content.ReadAsStringAsync(Ct);
        using (await browser.SubmitAsync(again, "medicine", ("name", "Panadol"))) { }
        async Task<Medicine> OfAsync(int baby) => Assert.Single((await api.GetAsync<ListMedicinesResponse>($"medicines?baby_id={baby}")).Medicines);
        Assert.Equal((true, true, false), ((await OfAsync(1)).Active, (await OfAsync(second)).Active, (await OfAsync(second + 1)).ForBaby.Said));

        var at = $"/feeding/medicines/{(await OfAsync(1)).Id}";
        var page = await browser.PageAsync($"{at}?baby={second}");
        Assert.Contains("Only for Jay", Browsing.Words(page), StringComparison.Ordinal);
        using (var wrong = await browser.SubmitAsync(page, "medicine", ("own_interval_hours", "0"), ("own_max_doses", "2")))
        {
            var html = await wrong.Content.ReadAsStringAsync(Ct);
            Assert.Matches("id=\"own_interval_hours-error\"[^>]*>Use 1 to 744", html);
            Assert.Matches("id=\"own_period_hours-error\"[^>]*>Say in how many hours", html);
        }

        using (await browser.SubmitAsync(page, "medicine", ("own_interval_hours", "6"), ("own_notes", "Half a dose"))) { }
        var (mine, theirs) = (await OfAsync(1), await OfAsync(second));
        Assert.Equal((4, 4, 6, "Half a dose"), (mine.ForBaby.Limits.IntervalHours, theirs.IntervalHours, theirs.ForBaby.Limits.IntervalHours, theirs.ForBaby.Notes));
        var words = Browsing.Words(await browser.PageAsync($"/feeding/medicines?baby={second}"));
        Assert.Contains("At least 6h apart, no most set. These are Jay's own limits. Usually: At least 4h apart", words, StringComparison.Ordinal);
        Assert.Contains("Half a dose", words, StringComparison.Ordinal);
        Assert.DoesNotMatch("6h apart|Half a dose", Browsing.Words(await browser.PageAsync("/feeding/medicines?baby=1")));

        // Too soon by theirs: the question says whose it is, and which limit.
        await api.PostAsync<Dose>($"doses?baby_id={second}", new Dose { MedicineId = mine.Id, Time = Rest.Ago(5) });
        using var asked = await browser.SubmitAsync(await browser.PageAsync($"/feeding/log/dose?medicine={mine.Id}&baby={second}"), "log-dose");
        words = Browsing.Words(await asked.Content.ReadAsStringAsync(Ct));
        Assert.Contains("For Jay: There's another dose at", words, StringComparison.Ordinal);
        Assert.Contains("needs 6h between doses", words, StringComparison.Ordinal);
        Assert.Contains("It was given to Jay. Record it anyway", words, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_and_a_late_dose_say_whose()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var medicine = await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Medicine>("medicines?baby_id=1", new Medicine { Name = "Panadol night", IntervalHours = 4, Active = true });
        var (once, early) = (Rest.NewId(), Rest.NewId());
        await api.PostAsync<Dose>("doses?baby_id=1", new Dose { MedicineId = medicine.Id, ClientId = once, Time = Rest.Ago(1) });
        await api.PostAsync<Dose>("doses?baby_id=1", new Dose { MedicineId = medicine.Id, ClientId = early });
        await api.PostAsync<Event>($"events?baby_id={second}", new Event { Title = "Panadol spat out", Category = EventCategory.Other });
        var browser = await app.SignInAsync("sam");
        using var answer = await browser.SubmitAsync(await browser.PageAsync("/search"), "search", ("q", "panadol"));
        var found = await answer.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Wren: Medicine, last given", Browsing.Words(found), StringComparison.Ordinal);
        Assert.Contains("Jay: Medicine, never given", Browsing.Words(found), StringComparison.Ordinal);
        Assert.Contains("Jay: Medicine, nobody has said they have it", Browsing.Words(found), StringComparison.Ordinal);
        Assert.Contains("Jay: Event", Browsing.Words(found), StringComparison.Ordinal);
        Assert.DoesNotContain("Wren: Event", Browsing.Words(found), StringComparison.Ordinal);
        Assert.Contains($"/feeding/log/dose?medicine={medicine.Id}&baby={second}", WebUtility.HtmlDecode(found), StringComparison.Ordinal);

        // Whichever child is being looked at when it's sent.
        await browser.PageAsync($"/feeding/today?baby={second}");
        Assert.Contains("Wren: Panadol at", Browsing.Words(await browser.PageAsync($"/feeding/doses/late?id={early}")), StringComparison.Ordinal);
        // The same medicine for the other isn't early.
        var theirs = Rest.NewId();
        await api.PostAsync<Dose>($"doses?baby_id={second}", new Dose { MedicineId = medicine.Id, ClientId = theirs });
        Assert.DoesNotContain("Panadol", await browser.PageAsync($"/feeding/doses/late?id={theirs}"), StringComparison.Ordinal);
    }

    /// <summary>In the sheet there's no switcher to go by, nor in the few words after saving.</summary>
    [Fact]
    public async Task The_sheet_and_what_is_said_after_saving_name_the_child()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1) });
        var egg = await api.FoodAsync("Egg");
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { egg.Id, (await api.FoodAsync("Pear")).Id }, TimeZone = "UTC" });
        var browser = await app.SignInAsync("sam");
        var sitting = Regex.Match(await browser.PageAsync("/feeding/solids"), "href=\"(/feeding/solids/sitting/[a-z0-9-]+)").Groups[1].Value;
        string[] sheets = [$"/feeding/timeline/feed/{feed.Id}/panel?baby=1", sitting + "/panel?baby=1"];
        async Task<string> SheetAsync(string at)
        {
            using var answer = await browser.PieceAsync(HttpMethod.Get, at, "/feeding/timeline");
            return Browsing.Words(await answer.Content.ReadAsStringAsync(Ct));
        }

        async Task<string> SavedAsync(string form, params (string, string?)[] with)
        {
            var kind = form.Split('-')[1];
            var (_, fields) = Browsing.Form(await browser.PageAsync($"/feeding/log/{kind}?baby=1"), form, with);
            using var sent = await browser.PieceAsync(HttpMethod.Post, $"/feeding/log/{kind}/panel", "/feeding/today", fields);
            return Assert.Single(sent.Headers.GetValues("HX-Trigger"));
        }

        // One child's sheets say whose they are too, by the name over them (ADR 25), though what's said after saving needn't.
        foreach (var sheet in sheets) Assert.Contains("Wren", await SheetAsync(sheet), StringComparison.Ordinal);
        Assert.Contains("\"Nappy recorded, ", await SavedAsync("log-nappy", ("wet", "1")), StringComparison.Ordinal);
        await ChildrenTests.SecondAsync(api, "Jay");
        foreach (var sheet in sheets) Assert.Contains("Wren", await SheetAsync(sheet), StringComparison.Ordinal);
        Assert.Contains("\"Wren: Nappy recorded, ", await SavedAsync("log-nappy", ("wet", "1")), StringComparison.Ordinal);
        Assert.Contains("\"Wren: Panadol recorded, ", await SavedAsync("log-dose", ("medicine_id", $"{medicine.Id}")), StringComparison.Ordinal);

        // Stopped from the list, by the address and in place.
        var list = await browser.PageAsync("/feeding/medicines?baby=1");
        var stop = Browsing.Form(list, "given", ("given", "false")).Fields;
        using var placed = await browser.PieceAsync(HttpMethod.Post, $"/feeding/medicines/{medicine.Id}/given", "/feeding/medicines", stop);
        Assert.Contains("\"Wren: Panadol: no longer given", Assert.Single(placed.Headers.GetValues("HX-Trigger")), StringComparison.Ordinal);
        Assert.Contains("Wren: No longer given", Browsing.Words(await browser.PageAsync("/feeding/medicines?done=stopped&baby=1")), StringComparison.Ordinal);
        // Deleting was for them all.
        Assert.DoesNotContain("Wren: Medicine deleted", Browsing.Words(await browser.PageAsync("/feeding/medicines?done=deleted-medicine-1&baby=1")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_without_a_name_is_still_told_apart()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var medicine = await api.PostAsync<Medicine>($"medicines?baby_id=1&also_baby_ids={second}", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        var early = Rest.NewId();
        await api.PostAsync<Dose>("doses?baby_id=1", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(1) });
        await api.PostAsync<Dose>("doses?baby_id=1", new Dose { MedicineId = medicine.Id, ClientId = early });
        var browser = await app.SignInAsync("sam");
        Assert.Contains("Child 1: Panadol at", Browsing.Words(await browser.PageAsync($"/feeding/doses/late?id={early}")), StringComparison.Ordinal);
    }

    /// <summary>Foyer's Home is about nobody in particular, and a file and a picture are looked at away from the page.</summary>
    [Fact]
    public async Task Home_has_every_childs_last_feed_and_a_charts_figures_say_whose()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 111, Time = Rest.Ago(1) });
        var browser = await app.SignInAsync("sam");
        async Task<string[]> FiguresAsync()
        {
            using var file = await browser.GetAsync("/feeding/charts/intake/figures?baby=1", Ct);
            return (await file.Content.ReadAsStringAsync(Ct)).TrimStart('\uFEFF').Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }

        Assert.DoesNotContain("Child", (await FiguresAsync())[0], StringComparison.Ordinal);
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        await api.PostAsync<Feed>($"feeds?baby_id={second}", new Feed { Formula = true, FormulaMl = 222, Time = Rest.Ago(2) });
        var home = await browser.PageAsync("/");
        Assert.Contains("111 mL", Browsing.Words(home), StringComparison.Ordinal);
        Assert.Matches("Jay last feed .* ago", Browsing.Words(home));
        Assert.Contains($"href=\"/feeding/today?baby={second}\"", home, StringComparison.Ordinal);
        var figures = await FiguresAsync();
        Assert.StartsWith("Child,", figures[0], StringComparison.Ordinal);
        Assert.All(figures.Skip(1), row => Assert.StartsWith("Wren,", row, StringComparison.Ordinal));
        Assert.Contains("data-whose=\"Wren\"", await browser.PageAsync("/feeding/charts/intake?baby=1"), StringComparison.Ordinal);
    }

    private static IReadOnlyList<(string Href, string Name, bool Here)> Switcher(string html) => [.. Regex.Matches(Regex.Match(Browsing.Inside(html), "<nav class=\"seg mini kids\".*?</nav>", RegexOptions.Singleline).Value, "<a href=\"([^\"]*)\"([^>]*)>(.*?)</a>", RegexOptions.Singleline)
        .Select(m => (WebUtility.HtmlDecode(m.Groups[1].Value), Browsing.Words(m.Groups[3].Value).Trim(), m.Groups[2].Value.Contains("aria-current=\"page\"", StringComparison.Ordinal)))];

    [Fact]
    public async Task The_switcher_goes_to_the_same_page_and_takes_along_only_what_is_shown()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var pear = await api.FoodAsync("Pear");
        var browser = await app.SignInAsync("sam");
        foreach (var path in (string[])["today", "timeline", "more", "log/feed", "baby"]) Assert.Empty(Switcher(await browser.PageAsync("/feeding/" + path)));
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var third = await ChildrenTests.SecondAsync(api, "Ash");
        foreach (var (path, goes) in new (string, string)[]
        {
            ("/feeding/today?done=feed", "/feeding/today?"), ("/feeding/more", "/feeding/more?"), ("/feeding/baby", "/feeding/baby?"), ("/feeding/log", "/feeding/log?"), ("/feeding/charts", "/feeding/charts?"),
            // Chosen for one of them, on the way or by hand.
            ($"/feeding/log/solids?food={pear.Id}&date=2026-12-01&time=07%3A00", "/feeding/log/solids?"), ("/feeding/formula?weight_kg=7.1&age_months=6", "/feeding/formula?"),
            ("/feeding/timeline?view=list&days=30&kind=1&kind=2&filter=open", "/feeding/timeline?view=list&days=30&kind=1&kind=2&"), ("/feeding/charts/intake?range=month&off=milk", "/feeding/charts/intake?range=month&off=milk&"),
            ("/feeding/foods?view=list&show=had", "/feeding/foods?view=list&show=had&"), ("/feeding/events?category=1", "/feeding/events?category=1&"), ($"/feeding/foods/{pear.Id}", $"/feeding/foods/{pear.Id}?"),
            ("/feeding/solids", "/feeding/solids?"), ("/feeding/solids/plan", "/feeding/solids/plan?"), ("/feeding/medicines", "/feeding/medicines?"), ("/feeding/sleep", "/feeding/sleep?"), ("/feeding/files", "/feeding/files?"),
            ("/feeding/observations", "/feeding/observations?"), ("/feeding/reactions", "/feeding/reactions?"), ("/feeding/vitamin-d", "/feeding/vitamin-d?"),
        })
        {
            var all = Switcher(await browser.PageAsync($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}baby=1"));
            Assert.Equal([("Wren", true), ("Jay", false), ("Ash", false)], all.Select(c => (c.Name, c.Here)));
            Assert.Equal([$"{goes}baby=1", $"{goes}baby={second}", $"{goes}baby={third}"], all.Select(c => c.Href));
            Assert.Equal((true, "Jay"), Switcher(await browser.PageAsync(all[1].Href)).Where(c => c.Here).Select(c => (c.Here, c.Name)).Single());
        }

        // The sheet is for the child it was opened for.
        foreach (var path in (string[])["log/panel", "log/dose/panel"])
        {
            var panel = await browser.PageAsync($"/feeding/{path}?baby={second}");
            Assert.DoesNotContain("<nav class=\"seg mini kids\"", panel, StringComparison.Ordinal);
            Assert.Contains("Jay", Browsing.Words(panel), StringComparison.Ordinal);
        }

        // One who's put away isn't offered, but is there while it's them who's shown.
        await ChildrenTests.PutAwayAsync(api, second);
        Assert.Equal(["Wren", "Ash"], Switcher(await browser.PageAsync("/feeding/today?baby=1")).Select(c => c.Name));
        Assert.Equal([("Wren", false), ("Jay, put away", true), ("Ash", false)], Switcher(await browser.PageAsync($"/feeding/today?baby={second}")).Select(c => (c.Name, c.Here)));
        await ChildrenTests.PutAwayAsync(api, third);
        // Nobody else to go to, and still said whose it is.
        var alone = await browser.PageAsync("/feeding/today?baby=1");
        Assert.Empty(Switcher(alone));
        Assert.Matches("<p class=\"lead\"[^>]*>Wren</p>", alone);
    }

    [Fact]
    public async Task From_one_childs_record_the_switcher_goes_to_the_list_it_is_in()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        var (egg, pear) = (await api.FoodAsync("Egg"), await api.FoodAsync("Pear"));
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { egg.Id, pear.Id }, TimeZone = "Australia/Brisbane" });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 111 });
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var browser = await app.SignInAsync("sam");
        var sitting = Regex.Match(await browser.PageAsync("/feeding/solids?baby=1"), "href=\"(/feeding/solids/sitting/[a-z0-9-]+)").Groups[1].Value;
        foreach (var (path, list) in new[] { ($"/feeding/timeline/feed/{feed.Id}?view=list", "/feeding/timeline?view=list"), ($"/feeding/timeline/feed/{feed.Id}?back=today", "/feeding/today?"), (sitting + "?", "/feeding/solids?") })
        {
            var jay = Switcher(await browser.PageAsync($"{path}&baby=1")).Single(c => c.Name == "Jay").Href;
            Assert.StartsWith(list, jay, StringComparison.Ordinal);
            Assert.Matches($"[?&]baby={second}$", jay);
            Assert.DoesNotContain("baby=1", jay, StringComparison.Ordinal);
            Assert.Contains($"data-baby=\"{second}\"", Browsing.Inside(await browser.PageAsync(jay)), StringComparison.Ordinal);
            // As it would be without: that one isn't theirs.
            using var not = await browser.GetAsync($"{path}&baby={second}", Ct);
            Assert.Equal(HttpStatusCode.NotFound, not.StatusCode);
        }
    }

    [Fact]
    public async Task A_phone_keeps_each_childs_pages_and_that_isnt_someone_choosing()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        async Task<string[]> SavesAsync() => [.. System.Text.Json.JsonDocument.Parse(await browser.PageAsync("/feeding/offline/data")).RootElement.GetProperty("saves").EnumerateArray().Select(s => s.GetProperty("url").GetString()!)];
        Assert.Empty(await SavesAsync());
        var second = await ChildrenTests.SecondAsync(api, "Jay");
        var saves = await SavesAsync();
        Assert.Equal(20, saves.Length);
        foreach (var url in saves)
        {
            // As the worker asks for them.
            using var kept = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Get, url) { Headers = { { "Accept", "*/*" } } }, Ct);
            Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
            Assert.Single(Switcher(await kept.Content.ReadAsStringAsync(Ct)), c => c.Here && c.Href.EndsWith(url[url.IndexOf("baby=", StringComparison.Ordinal)..], StringComparison.Ordinal));
        }

        Assert.Contains("data-baby=\"1\"", Browsing.Inside(await browser.PageAsync("/feeding/today")), StringComparison.Ordinal);
        // A browser going there is.
        using var there = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/feeding/today?baby={second}") { Headers = { { "Accept", "text/html,*/*;q=0.8" } } }, Ct);
        Assert.Contains($"data-baby=\"{second}\"", Browsing.Inside(await browser.PageAsync("/feeding/today")), StringComparison.Ordinal);
        await ChildrenTests.PutAwayAsync(api, second);
        Assert.DoesNotContain(await SavesAsync(), u => u.EndsWith($"baby={second}", StringComparison.Ordinal));
    }

    /// <summary>One that forgot would be refused as soon as there are two, or be another's.</summary>
    [Fact]
    public void Every_form_thats_sent_carries_the_child()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "buf.yaml"))) root = Path.GetDirectoryName(root)!;
        var web = Path.Combine(root, "src/Modules/Feeding.Module/Web");
        var forms = Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories).SelectMany(f => Regex.Matches(File.ReadAllText(f), "<form [^>]*method=\"post\".*?</form>", RegexOptions.Singleline).Select(m => (File: Path.GetFileName(f), m.Value))).ToList();
        Assert.True(forms.Count >= 15, $"{forms.Count}");
        // But for the empty one that's never sent out: it stands for one that came without saying whose, and saves nothing.
        var nobodys = Assert.Single(forms, f => f.Value == """<form method="post" @formname="@nobodys" @onsubmit="SaveAsync"></form>""");
        Assert.Equal("Log.razor", nobodys.File);
        Assert.All(forms.Where(f => f != nobodys), f => Assert.True(f.Value.Contains("<Whose />", StringComparison.Ordinal), f.File));
    }
}
