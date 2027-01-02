using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server;
using Prospera.Server.Data;

namespace Prospera.IntegrationTests;

/// <summary>Prospera beside Foyer in one server, and in a server of its own behind it: the same either way, and only for adults.</summary>
[Collection(ArrangementCollection.Name)]
public class ArrangementTests(Services services)
{
    private const string Name = "ZQGROCERIES";

    private const string Waiting = "1 transaction has no category";

    /// <summary>On its card on Home.</summary>
    private const string Card = "Net worth <strong>";

    /// <summary>What is searched for: a page repeats that, but not the rest of the name.</summary>
    private const string Part = "ZQGROC";

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static readonly string[] Reads =
    [
        "/prospera", "/prospera/overview", "/prospera/week", "/prospera/accounts", "/prospera/people", "/prospera/people/add", "/prospera/choose", "/prospera/search", "/prospera/attention",
        "/prospera/attention/count", "/prospera/export/everything", "/prospera/export/transactions", "/prospera/whole?page=/prospera/week",
        "/prospera/profile/start-again", "/prospera/_parts/card", "/prospera/_parts/attention", "/prospera/_parts/dates?first=2026-12-01&last=2026-12-31",
    ];

    private Task<Arrangement> StartAsync(bool split) => Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], s => s.OpenProsperaToAdults());

    /// <summary>An adult with something to find and something that needs a look.</summary>
    private static async Task<HttpClient> SetUpAsync(Arrangement foyer)
    {
        using var api = await foyer.ApiAsync("parent");
        var alex = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex" });
        var sam = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = Name });
        using var home = new Household { Client = api, Alex = alex, Sam = sam };
        await home.SpendAsync(await home.AddAsync(), Household.Day(2026, 12, 1), -12_00);
        return await foyer.SignInAsync("alex");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_adult_has_its_pages_api_card_search_and_files(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var adult = await SetUpAsync(foyer);

        using var unlinked = await adult.GetAsync("/prospera/week?view=month", Ct);
        Assert.Equal("/prospera/choose?return=%2Fprospera%2Fweek%3Fview%3Dmonth", unlinked.Headers.Location?.OriginalString);
        var choose = await adult.ReadPageAsync("/prospera/choose");
        using var chosen = await adult.SendAsync(Pages.FormRequest(choose, "/prospera/choose/link", ("person_id", "new"), ("new_display_name", "Robin")), Ct);
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);

        foreach (var page in (string[])["/prospera/overview", "/prospera/week", "/prospera/people"]) await adult.ReadPageAsync(page);
        Assert.Contains(Name, await adult.ReadPageAsync("/prospera/people"), StringComparison.Ordinal);
        var home = await adult.GetStringAsync("/", Ct);
        Assert.Contains(Card, home, StringComparison.Ordinal);
        Assert.Contains(Waiting, home, StringComparison.Ordinal);
        Assert.Contains(Name, await FoundAsync(adult), StringComparison.Ordinal);
        foreach (var file in (string[])[.. new ProsperaModule().Info.Stylesheets!, .. new ProsperaModule().Info.Scripts!])
        {
            using var answer = await adult.GetAsync(file, Ct);
            Assert.True(answer.IsSuccessStatusCode, file);
        }
    }

    /// <summary>As it starts: not there for any adult until they're let in, and not again once they're put out.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_adult_who_is_not_let_in_gets_nothing_from_any_of_it(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], null);
        using var alex = await foyer.SignInAsync("alex");
        using var gran = await foyer.SignInAsync("gran");
        using var api = await foyer.ApiAsync("parent");
        await RefusedAsync(alex, api, "to begin with", HttpStatusCode.NotFound);
        await NotMentionedAsync(alex);

        await using var db = NpgsqlDataSource.Create(foyer.Database);
        await SayAsync("INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'prospera', true, now() FROM home.people WHERE name = 'alex'");
        var choose = await alex.ReadPageAsync("/prospera/choose");
        using var chosen = await alex.SendAsync(Pages.FormRequest(choose, "/prospera/choose/link", ("person_id", "new"), ("new_display_name", Name)), Ct);
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        Assert.Contains(Name, await alex.ReadPageAsync("/prospera/people"), StringComparison.Ordinal);
        Assert.Contains(Name, await FoundAsync(alex), StringComparison.Ordinal);

        // With something there to find, and just read by someone who may.
        await RefusedAsync(gran, api, "once another is in", HttpStatusCode.NotFound);
        await NotMentionedAsync(gran);

        await SayAsync("UPDATE home.person_access SET allowed = false WHERE what = 'prospera'");
        await RefusedAsync(alex, api, "once put out", HttpStatusCode.NotFound);
        await NotMentionedAsync(alex);

        async Task SayAsync(string sql)
        {
            await using var say = db.CreateCommand(sql);
            Assert.Equal(1, await say.ExecuteNonQueryAsync(Ct));
            await Arrangement.SettleAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_child_gets_nothing_from_any_of_it(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var adult = await SetUpAsync(foyer);
        using var child = await foyer.SignInAsync("child-robin");
        using var api = await foyer.ApiAsync("child");

        await RefusedAsync(child, api, "closed", HttpStatusCode.NotFound);
        await NotMentionedAsync(child);

        // Even if the table says it opens to everyone: it says itself that it has nothing for children.
        await using (var db = NpgsqlDataSource.Create(foyer.Database))
        {
            await using var open = db.CreateCommand("UPDATE home.parts SET adults_only = false WHERE id = 'prospera'");
            Assert.Equal(1, await open.ExecuteNonQueryAsync(Ct));
        }

        await Arrangement.SettleAsync();
        await RefusedAsync(child, api, "opened", HttpStatusCode.NotFound);
        Assert.DoesNotContain(Name, await FoundAsync(child), StringComparison.Ordinal);
        var home = await child.GetStringAsync("/", Ct);
        Assert.DoesNotContain(Card, home, StringComparison.Ordinal);
        Assert.DoesNotContain(Waiting, home, StringComparison.Ordinal);
    }

    /// <summary>Foyer knows where each person is, and tells a part in a server of its own too. It is always a later date in Kiritimati than in Pago Pago.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_person_reads_what_is_due_by_the_date_where_they_are(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var alex = await SetUpAsync(foyer);
        using var robin = await foyer.SignInAsync("robin");
        foreach (var (browser, zone) in new[] { (alex, "Pacific/Pago_Pago"), (robin, "Pacific/Kiritimati") })
        {
            using var linked = await browser.SendAsync(Pages.FormRequest(await browser.ReadPageAsync("/prospera/choose"), "/prospera/choose/link", ("person_id", "new"), ("new_display_name", zone[^6..])), Ct);
            using var set = await browser.SendAsync(Pages.FormRequest(await browser.GetStringAsync("/time-zone", Ct), "/time-zone", ("zone", zone)), Ct);
            Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (linked.StatusCode, set.StatusCode));
        }

        using (var api = await foyer.ApiAsync("parent"))
        {
            var home = await api.CallAsync<ListAccountsResponse>(HttpMethod.Get, "/prospera/v1/accounts");
            var bills = await api.CallAsync<Category>(HttpMethod.Post, "/prospera/v1/categories", new CreateCategoryRequest { Name = "Phone", Group = "Bills", Kind = CategoryKind.Spending });
            await api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = "Phone", Kind = RecurringKind.Bill, AccountId = home.Accounts[0].Id, CategoryId = bills.Id, AmountCents = -10_00, Frequency = Frequency.Yearly, FirstDue = TodayIn("Pacific/Pago_Pago").ToProto(), MatchText = "PHONE",
            });
        }

        // Where somebody is, is a setting, and every container reads those again within two seconds.
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);

        Assert.Contains("Due today", await alex.ReadPageAsync("/prospera/recurring"), StringComparison.Ordinal);
        Assert.Contains("Late, ", await robin.ReadPageAsync("/prospera/recurring"), StringComparison.Ordinal);
        Assert.DoesNotContain("Phone hasn", await alex.ReadPageAsync("/prospera/attention"), StringComparison.Ordinal);
        Assert.Contains("Phone hasn", await robin.ReadPageAsync("/prospera/attention"), StringComparison.Ordinal);
        // Foyer's own Home asks the part for the same.
        Assert.DoesNotContain("Phone hasn", await alex.GetStringAsync("/", Ct), StringComparison.Ordinal);
        Assert.Contains("Phone hasn", await robin.GetStringAsync("/", Ct), StringComparison.Ordinal);

        // Cleared from Foyer's list, though Prospera remembers what it found and goes on saying so in its own.
        var before = await robin.GetStringAsync("/attention", Ct);
        var key = System.Text.RegularExpressions.Regex.Match(before, "name=\"key\" value=\"([^\"]+)\"[^>]*><button class=\"clear\" aria-label=\"Clear: Phone hasn").Groups[1].Value;
        var token = System.Text.RegularExpressions.Regex.Match(before, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var bell = await robin.GetStringAsync("/attention/count", Ct);
        using (var cleared = await robin.PostAsync("/attention/clear", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("key", key)]), Ct)) Assert.Equal(HttpStatusCode.Redirect, cleared.StatusCode);
        Assert.NotEqual(bell, await robin.GetStringAsync("/attention/count", Ct));
        Assert.DoesNotContain("Phone hasn", await robin.GetStringAsync("/attention", Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("Phone hasn", await robin.GetStringAsync("/", Ct), StringComparison.Ordinal);
        Assert.Contains("Phone hasn", await robin.ReadPageAsync("/prospera/attention"), StringComparison.Ordinal);
        var week = $"/calendar?from={TodayIn("Pacific/Pago_Pago"):yyyy-MM-dd}";
        Assert.Contains("Bill · Due today", WebUtility.HtmlDecode(await alex.GetStringAsync(week, Ct)), StringComparison.Ordinal);
        Assert.Contains("Bill · Late, ", WebUtility.HtmlDecode(await robin.GetStringAsync(week, Ct)), StringComparison.Ordinal);
        Assert.Contains($"value=\"{TodayIn("Pacific/Kiritimati"):yyyy-MM-dd}\"", await robin.ReadPageAsync("/prospera/transactions/add"), StringComparison.Ordinal);

        static DateOnly TodayIn(string zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
    }

    /// <summary>What is due is on Foyer's calendar by name, for those who are in. No amount is, for anyone.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_due_is_on_the_calendar_for_those_who_are_in_and_no_amount_for_anyone(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], null);
        using var alex = await foyer.SignInAsync("alex");
        using var gran = await foyer.SignInAsync("gran");
        using var robin = await foyer.SignInAsync("child-robin");
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).DateTime);
        string Entries(DateOnly from, int days) => $"/v1/calendar?first_day={from:yyyy-MM-dd}&last_day={from.AddDays(days):yyyy-MM-dd}";
        const string Amount = @"4,321|4321\.09|432109"; // $4,321.09, however it's written
        var addresses = new[] { "/calendar", Entries(today.AddDays(-3), 30) };
        (await api.GetAsync("/v1/time-zone", Ct)).EnsureSuccessStatusCode(); // which makes them a person of Foyer's
        // Nobody is in but these two, and a child whom somebody let in all the same.
        await SayAsync("INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'prospera', true, now() FROM home.people WHERE name NOT LIKE 'gran%'");

        var me = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Tests" });
        using var home = new Household { Client = api, Alex = me, Sam = me };
        var (account, bills) = (await home.AddAsync(), await home.AddCategoryAsync());
        var due = new List<RecurringItem>();
        foreach (var name in new[] { Name, "ZQPAID", "ZQSKIPPED" })
        {
            due.Add(await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = name, Kind = RecurringKind.Bill, AccountId = account.Id, CategoryId = bills.Id, AmountCents = -4321_09, Frequency = Frequency.Weekly, FirstDue = today.ToProto(), MatchText = name,
            }));
        }

        await home.SpendAsync(account, today.ToProto(), -4321_09, "ZQPAID", bills.Id);
        await home.PostAsync<Occurrence>($"/prospera/v1/recurring/{due[2].Id}:skip", new SkipOccurrenceRequest { Id = due[2].Id, Due = today.ToProto() });

        // Let in, but nobody of the household yet.
        await NothingAsync("not linked", (alex, addresses[0]));
        using (var linked = await alex.SendAsync(Pages.FormRequest(await alex.ReadPageAsync("/prospera/choose"), "/prospera/choose/link", ("person_id", "new"), ("new_display_name", "Alex")), Ct)) Assert.Equal(HttpStatusCode.Redirect, linked.StatusCode);

        foreach (var read in new[] { await alex.GetStringAsync("/calendar", Ct), await api.GetStringAsync(addresses[1], Ct) })
        {
            var said = WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Unescape(read));
            foreach (var part in new[] { Name, "Bill · Due today", "Bill · Paid", "Bill · Skipped", $"/prospera/recurring/{due[0].Id}/{today:yyyy-MM-dd}" }) Assert.Contains(part, said, StringComparison.Ordinal);
            Assert.DoesNotMatch(Amount, said);
        }

        await NothingAsync("not in", (gran, addresses[0]), (robin, addresses[0]), (child, addresses[1]));

        // Every date shown opens, however far ahead, and past what can be planned there are none.
        var far = today.AddDays(7 * 30);
        Assert.Contains($"/prospera/recurring/{due[0].Id}/{far:yyyy-MM-dd}", await api.GetStringAsync(Entries(far, 0), Ct), StringComparison.Ordinal);
        Assert.Contains(Name, await alex.ReadPageAsync($"/prospera/recurring/{due[0].Id}/{far:yyyy-MM-dd}"), StringComparison.Ordinal);
        var never = await api.GetStringAsync(Entries(today.AddYears(20), 30), Ct);
        Assert.DoesNotContain("prospera", never, StringComparison.Ordinal);
        foreach (var no in new[] { $"{today.AddYears(20):yyyy-MM-dd}", $"{today.AddDays(1):yyyy-MM-dd}", "nonsense" })
        {
            using var gone = await alex.GetAsync($"/prospera/recurring/{due[0].Id}/{no}", Ct);
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }

        await SayAsync("UPDATE home.person_access SET allowed = false WHERE what = 'prospera'");
        await NothingAsync("put out", (alex, addresses[0]), (api, addresses[1]), (robin, addresses[0]));

        async Task NothingAsync(string who, params (HttpClient Client, string Address)[] asked)
        {
            foreach (var (client, address) in asked)
            {
                var read = await client.GetStringAsync(address, Ct);
                // Whole words, since a form's token can have any few letters in it.
                Assert.Equal((who, address, ""), (who, address, System.Text.RegularExpressions.Regex.Match(read, $"ZQGROCERIES|ZQPAID|ZQSKIPPED|/prospera/recurring|{Amount}").Value));
            }
        }

        async Task SayAsync(string sql)
        {
            await using var say = db.CreateCommand(sql);
            Assert.NotEqual(0, await say.ExecuteNonQueryAsync(Ct));
            await Arrangement.SettleAsync();
        }
    }

    /// <summary>Who to tell of a move, from its bills: a name for those who are in, and nothing for anyone else, before it's in the list or after.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Who_sends_the_bills_is_offered_when_moving_and_only_to_those_who_are_in(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], null);
        using var gran = await foyer.SignInAsync("gran");
        using var api = await foyer.ApiAsync("parent");
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).DateTime);
        string Day(int days) => today.AddDays(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        (await api.GetAsync("/v1/time-zone", Ct)).EnsureSuccessStatusCode(); // which makes them a person of Foyer's
        await SayAsync("INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'prospera', true, now() FROM home.people WHERE name NOT LIKE 'gran%'");
        var me = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Tests" });
        using var home = new Household { Client = api, Alex = me, Sam = me };
        var (account, bills, wages) = (await home.AddAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(CategoryKind.Income));
        foreach (var (name, kind, of, cents) in new[] { (Name, RecurringKind.Bill, bills, -4321_09L), ("ZQWAGES", RecurringKind.Income, wages, 4321_09L) })
        {
            await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = name, Kind = kind, AccountId = account.Id, CategoryId = of.Id, AmountCents = cents, Frequency = Frequency.Weekly, FirstDue = today.ToProto(), MatchText = name,
            });
        }

        using (var plan = await api.PutAsync("/v1/moving/plan", Json(new { town = "Otter Bay, Queensland", latitude = -25, longitude = 152, timeZone = "Australia/Brisbane", day = Day(40) }), Ct)) Assert.Equal(HttpStatusCode.OK, plan.StatusCode);
        var offered = await api.GetStringAsync("/v1/moving/jobs", Ct);
        Assert.Contains(Name, offered, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"ZQWAGES|4,321|4321\.09|432109", offered);
        var key = System.Text.RegularExpressions.Regex.Match(offered, "prospera:[0-9a-f-]+").Value;
        // Somebody who isn't in can't add it, even by its key.
        await NothingAsync("offered");
        using (await gran.SendAsync(Press(await gran.ReadPageAsync("/moving/jobs"), "/moving/jobs/start", ("key", key)), Ct)) Assert.Equal(0L, await AskAsync("SELECT count(*) FROM home.moving_jobs"));

        using (var add = await api.PostAsync("/v1/moving/jobs:start", Json(new { keys = new[] { key } }), Ct)) Assert.Equal(HttpStatusCode.OK, add.StatusCode);
        var id = await AskAsync("SELECT id::text FROM home.moving_jobs");
        using (var day = await api.PutAsync($"/v1/moving/jobs/{id}", Json(new { name = Name, day = Day(5) }), Ct)) Assert.Equal(HttpStatusCode.OK, day.StatusCode);
        var calendar = $"/v1/calendar?first_day={Day(5)}&last_day={Day(5)}";
        foreach (var read in new[] { "/v1/moving/jobs", calendar }) Assert.Contains(Name, await api.GetStringAsync(read, Ct), StringComparison.Ordinal);
        await NothingAsync("in the list");
        var page = await gran.ReadPageAsync("/moving/jobs");
        foreach (var press in new[] { Press(page, "/moving/jobs/finish", ("id", (string)id!), ("done", "true")), Press(page, "/moving/jobs/remove", ("id", (string)id!)) })
            using (var refused = await gran.SendAsync(press, Ct)) Assert.DoesNotContain(Name, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1L, await AskAsync("SELECT count(*) FROM home.moving_jobs WHERE done_at IS NULL"));

        // Put out since, it's gone for them too.
        await SayAsync("UPDATE home.person_access SET allowed = false WHERE what = 'prospera'");
        foreach (var read in new[] { "/v1/moving/jobs", calendar }) Assert.DoesNotContain(Name, await api.GetStringAsync(read, Ct), StringComparison.Ordinal);

        async Task NothingAsync(string when)
        {
            foreach (var address in new[] { "/moving/jobs", "/moving", $"/calendar?day={Day(5)}" })
                Assert.Equal((when, address, false), (when, address, (await gran.GetStringAsync(address, Ct)).Contains(Name, StringComparison.Ordinal)));
        }

        // Her own page has no form for it, so it's sent with another's token.
        static HttpRequestMessage Press(string page, string action, params (string, string)[] fields)
        {
            var form = Pages.FormRequest(page, "/moving/jobs/save", fields);
            form.RequestUri = new(action, UriKind.Relative);
            return form;
        }

        static StringContent Json(object of) => new(System.Text.Json.JsonSerializer.Serialize(of), System.Text.Encoding.UTF8, "application/json");

        async Task<object?> AskAsync(string sql)
        {
            await using var ask = db.CreateCommand(sql);
            return await ask.ExecuteScalarAsync(Ct);
        }

        async Task SayAsync(string sql)
        {
            await using var say = db.CreateCommand(sql);
            Assert.NotEqual(0, await say.ExecuteNonQueryAsync(Ct));
            await Arrangement.SettleAsync();
        }
    }

    /// <summary>What an adult's visit left in memory is for those who may see it: the right is asked before anything remembered is given.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_an_adult_was_told_is_not_remembered_for_a_child(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var adult = await SetUpAsync(foyer);
        using var child = await foyer.SignInAsync("child-robin");
        await using (var db = NpgsqlDataSource.Create(foyer.Database))
        {
            await using var open = db.CreateCommand("UPDATE home.parts SET adults_only = false WHERE id = 'prospera'");
            await open.ExecuteNonQueryAsync(Ct);
        }

        await Arrangement.SettleAsync();
        Assert.Contains(Waiting, await adult.GetStringAsync("/", Ct), StringComparison.Ordinal);

        var home = await child.GetStringAsync("/", Ct);
        Assert.DoesNotContain("1 thing", home, StringComparison.Ordinal);
        Assert.DoesNotContain(Waiting, home, StringComparison.Ordinal);
        foreach (var (role, assistant, told) in new[] { (Foyer.Roles.Child, false, false), (Foyer.Roles.Adult, true, false), (Foyer.Roles.Adult, false, true) })
        {
            await using var scope = foyer.Of("prospera").Services.CreateAsyncScope();
            var who = new System.Security.Claims.ClaimsIdentity([new(Foyer.Roles.ClaimType, role)], "test");
            if (assistant) who.AddClaim(new(Foyer.Roles.AssistantClaim, "helper"));
            scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext =
                new Microsoft.AspNetCore.Http.DefaultHttpContext { User = new([who, new Foyer.Allowed(new HashSet<string> { Server.Auth.ProsperaPolicies.Change })]) };
            Assert.Equal((role, assistant, told), (role, assistant, (await scope.ServiceProvider.GetRequiredService<Server.Web.Attention>().ListAsync(Ct)).Count > 0));
        }
    }

    /// <summary>A bank's file is promised to be gone after a day, whether or not the part is in use. The rest waits until it's on again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Turned_off_it_still_drops_uploaded_files_and_does_nothing_else(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var api = await foyer.ApiAsync("parent");
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        var alex = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex" });
        await using (var fill = db.CreateCommand("INSERT INTO prospera.assistant_calls (at, person_name, tool, rows, refused) VALUES (now() - interval '91 days', 'Alex', 'list_goals', 0, false)")) await fill.ExecuteNonQueryAsync(Ct);
        var draft = Guid.NewGuid();
        await using (var scope = foyer.Of("prospera").Services.CreateAsyncScope())
        {
            var data = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            data.Imports.Add(new() { Id = draft, FileName = "invented.csv", Format = Server.Imports.ImportFormat.Csv, State = Prospera.Contracts.V1.ImportState.Draft, CreatedBy = Guid.Parse(alex.Id), CreatedAt = DateTimeOffset.UtcNow.AddHours(-25), Content = [1] });
            await data.SaveChangesAsync(Ct);
        }

        await SetOnAsync(false);

        await Server.Imports.ImportDraftCleaner.RoundAsync(foyer.Of("prospera").Services, Ct);
        await Server.Assistant.AssistantCallCleaner.RoundAsync(foyer.Of("prospera").Services, Ct);
        Assert.Equal(1L, await CountAsync($"SELECT count(*) FROM prospera.imports WHERE id = '{draft}' AND state = 'Discarded' AND content IS NULL"));
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM prospera.assistant_calls"));

        await SetOnAsync(true);
        await Server.Assistant.AssistantCallCleaner.RoundAsync(foyer.Of("prospera").Services, Ct);
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM prospera.assistant_calls"));

        async Task SetOnAsync(bool on)
        {
            (await api.PutAsJsonAsync("/v1/parts/prospera", new { on }, Ct)).EnsureSuccessStatusCode();
            await Arrangement.SettleAsync();
        }

        async Task<object?> CountAsync(string sql)
        {
            await using var count = db.CreateCommand(sql);
            return await count.ExecuteScalarAsync(Ct);
        }
    }

    /// <summary>Clearing touches nothing outside Prospera's own tables, and leaves nothing of what was there on any of Foyer's pages.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cleared_nothing_shows_and_nothing_else_goes_and_it_all_comes_back(bool split)
    {
        const string page = "/prospera/profile/start-again";
        await using var foyer = await StartAsync(split);
        using var browser = await SetUpAsync(foyer);
        using var api = await foyer.ApiAsync("parent");
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        var me = (await ReadAsync(db, $"SELECT id::text FROM prospera.people WHERE display_name = '{Name}'"))[0];
        using (var chosen = await browser.SendAsync(Pages.FormRequest(await browser.ReadPageAsync("/prospera/choose"), "/prospera/choose/link", ("person_id", me)), Ct)) Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        var others = await ReadAsync(db, OtherTables);
        Assert.NotEmpty(others);
        var home = await HomeAsync();
        Assert.Contains("has no category", await browser.GetStringAsync("/", Ct), StringComparison.Ordinal);

        using (var sent = await browser.SendAsync(Pages.FormRequest(await browser.ReadPageAsync(page), page + "/clear", ("phrase", "clear everything")), Ct)) Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);

        Assert.DoesNotContain("has no category", await browser.GetStringAsync("/", Ct), StringComparison.Ordinal);
        Assert.Equal(others, await ReadAsync(db, OtherTables));
        Assert.Equal(home, await HomeAsync());
        Assert.Equal(["0"], await ReadAsync(db, "SELECT count(*)::text FROM prospera.accounts"));
        Assert.Contains($"href=\"{page}\"", await browser.ReadPageAsync("/prospera/choose"), StringComparison.Ordinal);

        // It is deleted when its time is over, also while Prospera is turned off.
        var latest = (await api.CallAsync<StartAgainStatus>(HttpMethod.Get, "/prospera/v1/start-again")).LatestId;
        using (var back = await browser.SendAsync(Pages.FormRequest(await browser.ReadPageAsync(page), $"{page}/{latest}/put-back"), Ct)) Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Contains("has no category", await browser.GetStringAsync("/", Ct), StringComparison.Ordinal);
        Assert.Equal(home, await HomeAsync());
        await ReadAsync(db, "UPDATE prospera.start_agains SET kept_until = now() RETURNING ''");
        (await api.PutAsJsonAsync("/v1/parts/prospera", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        await Server.StartAgain.KeptCopyCleaner.RoundAsync(foyer.Of("prospera").Services, Ct);
        Assert.Equal(["0"], await ReadAsync(db, "SELECT ((SELECT count(*) FROM prospera.kept_tables) + (SELECT count(*) FROM prospera.kept_rows))::text"));
        Assert.Equal(["1"], await ReadAsync(db, "SELECT count(*)::text FROM prospera.accounts"));

        // Who is let in, and what each may do.
        async Task<List<string>> HomeAsync() => await ReadAsync(db, "SELECT to_jsonb(p)::text FROM home.person_access p ORDER BY 1");
    }

    /// <summary>Straight at Prospera's own server too, with the front's word that its tool may call anything.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_assistant_can_neither_clear_nor_put_back(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        await parent.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex" });
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        await ReadAsync(db, "INSERT INTO prospera.assistant_agreements (person_id, agreed_at, ends_at) SELECT id, now(), now() + interval '90 days' FROM prospera.people RETURNING ''");
        using var helper = await foyer.AssistantAsync("parent");
        var token = helper.DefaultRequestHeaders.Authorization!.Parameter!;
        using var straight = Straight(foyer);
        straight.DefaultRequestHeaders.Authorization = new("Bearer", token);
        straight.DefaultRequestHeaders.Add(Foyer.AssistantCall.Header, AssistantDoor.Proof(foyer.Of("prospera").Services, token));
        using var adult = Straight(foyer);
        adult.DefaultRequestHeaders.Authorization = parent.DefaultRequestHeaders.Authorization;

        foreach (var (address, body) in new (string, Google.Protobuf.IMessage)[]
        {
            ("/prospera/v1/start-again", new StartAgainRequest { RequestId = Guid.NewGuid().ToString(), Phrase = "clear everything" }),
            ($"/prospera/v1/start-again/{Guid.NewGuid()}:putBack", new PutBackRequest { RequestId = Guid.NewGuid().ToString() }),
        })
        {
            using var through = await helper.CallRawAsync(HttpMethod.Post, address, body);
            Assert.True(through.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{address} {(int)through.StatusCode}");
            using var direct = await straight.CallRawAsync(HttpMethod.Post, address, body);
            Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode);
        }

        Assert.Equal(["0"], await ReadAsync(db, "SELECT count(*)::text FROM prospera.start_agains"));
        // The same address answers a person.
        using var asked = await adult.CallRawAsync(HttpMethod.Post, "/prospera/v1/start-again", new StartAgainRequest { RequestId = Guid.NewGuid().ToString() });
        Assert.Equal(HttpStatusCode.BadRequest, asked.StatusCode);
        // But not in a container of its own, when it isn't the front that passes them on: there's nothing there, whoever they are.
        adult.DefaultRequestHeaders.Remove(Foyer.OwnCall.Header);
        using var unsaid = await adult.CallRawAsync(HttpMethod.Post, "/prospera/v1/start-again", new StartAgainRequest { RequestId = Guid.NewGuid().ToString() });
        Assert.Equal(split ? HttpStatusCode.NotFound : HttpStatusCode.BadRequest, unsaid.StatusCode);
    }

    /// <summary>
    /// Past the front, to the server Prospera is in, with the word the front sends along (AsItCame). Without it a part's own container says that there's nothing there, and what it refuses
    /// by itself would never be seen.
    /// </summary>
    private static HttpClient Straight(Arrangement foyer)
    {
        var server = foyer.Of("prospera");
        return new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new(server.Urls.First()), DefaultRequestHeaders = { { Foyer.OwnCall.Header, server.Services.GetRequiredService<Foyer.OwnCall>().Word() } } };
    }

    /// <summary>Foyer can be reached from the internet: somebody signed out learns nothing of what was cleared or by whom, and changes nothing. Nor does a token that is for something else.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Signed_out_there_is_nothing_of_starting_again(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        var cleared = await ClearedAsync(parent);
        using var signedIn = await foyer.SignInAsync("alex");
        // Even with what a form of the page had in it.
        var put = $"{StartAgainPage}/{cleared}/put-back";
        var body = await Pages.FormRequest(await signedIn.ReadPageAsync(StartAgainPage), put).Content!.ReadAsStringAsync(Ct);
        var before = await StartedAsync(db);
        using var front = foyer.NewBrowser();
        using var straight = Straight(foyer);

        foreach (var (who, isFront) in new[] { (front, true), (straight, false) })
        {
            foreach (var address in (string[])[StartAgainPage, "/prospera/choose", put])
            {
                using var page = await who.GetAsync(address, Ct);
                await NothingSaidAsync(page, $"GET {address}");
                if (isFront) Assert.StartsWith(services.Issuer, page.Headers.Location?.ToString(), StringComparison.Ordinal);
                using var swap = new HttpRequestMessage(HttpMethod.Get, address) { Headers = { { "HX-Request", "true" } } };
                using var swapped = await who.SendAsync(swap, Ct);
                await NothingSaidAsync(swapped, $"GET {address} by a script");
            }

            foreach (var address in (string[])[StartAgainPage + "/clear", put])
            {
                using var sent = await who.PostAsync(address, new StringContent(body + "&phrase=clear+everything", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded"), Ct);
                await NothingSaidAsync(sent, $"POST {address}");
            }

            await ApiRefusesAsync(who, cleared);
        }

        using var elsewhere = await foyer.ApiAsync("elsewhere");
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(elsewhere.DefaultRequestHeaders.Authorization!.Parameter);
        Assert.Equal((services.Issuer, false), (token.Issuer, token.Audiences.Contains("foyer-api")));
        await ApiRefusesAsync(elsewhere, cleared);
        straight.DefaultRequestHeaders.Authorization = elsewhere.DefaultRequestHeaders.Authorization;
        await ApiRefusesAsync(straight, cleared);

        Assert.Equal(before, await StartedAsync(db));
    }

    /// <summary>Whole and split at once, since a token is let through for a minute after its time.</summary>
    [Fact]
    public async Task With_a_token_whose_time_is_over_there_is_nothing_of_starting_again()
    {
        await using var whole = await Arrangement.StartAsync(services, false, ["prospera"], () => [new ProsperaModule()], s => s.OpenProsperaToAdults(), $"--Auth:Authority={services.ShortIssuer}");
        await using var split = await Arrangement.StartAsync(services, true, ["prospera"], () => [new ProsperaModule()], s => s.OpenProsperaToAdults(), $"--Auth:Authority={services.ShortIssuer}");
        using var http = new HttpClient();
        using var answer = await http.PostAsync(services.ShortIssuer + "/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = "tests", ["client_secret"] = "unused", ["scope"] = "openid parent",
        }), Ct);
        var token = (await answer.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct)).GetProperty("access_token").GetString();
        var all = new List<(HttpClient Who, string Cleared, NpgsqlDataSource Db, List<string> Before)>();
        foreach (var foyer in (Arrangement[])[whole, split])
        {
            var front = new HttpClient { BaseAddress = foyer.Address, DefaultRequestHeaders = { Authorization = new("Bearer", token) } };
            var straight = Straight(foyer);
            straight.DefaultRequestHeaders.Authorization = new("Bearer", token);
            var db = NpgsqlDataSource.Create(foyer.Database);
            // It is good to begin with.
            var cleared = await ClearedAsync(front);
            using var read = await straight.GetAsync("/prospera/v1/start-again", Ct);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var before = await StartedAsync(db);
            all.AddRange([(front, cleared, db, before), (straight, cleared, db, before)]);
        }

        await Task.Delay(TimeSpan.FromSeconds(75), Ct);

        foreach (var (who, cleared, db, before) in all)
        {
            await ApiRefusesAsync(who, cleared);
            Assert.Equal(before, await StartedAsync(db));
            who.Dispose();
        }

        foreach (var db in all.Select(a => a.Db).Distinct()) await db.DisposeAsync();
    }

    private const string StartAgainPage = "/prospera/profile/start-again";

    /// <summary>Alex Invented clears Prospera and begins anew. The id of what is kept.</summary>
    private static async Task<string> ClearedAsync(HttpClient api)
    {
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex Invented" });
        var cleared = await api.CallAsync<StartAgainStatus>(HttpMethod.Post, "/prospera/v1/start-again", new StartAgainRequest { RequestId = Guid.NewGuid().ToString(), Phrase = "clear everything" });
        return cleared.LatestId;
    }

    /// <summary>What there is that starting again would change.</summary>
    private static async Task<List<string>> StartedAsync(NpgsqlDataSource db) => await ReadAsync(db, """
        SELECT to_jsonb(s)::text FROM prospera.start_agains s UNION ALL SELECT to_jsonb(k)::text FROM prospera.kept_tables k
        UNION ALL SELECT to_jsonb(p)::text FROM prospera.people p UNION ALL SELECT to_jsonb(c)::text FROM prospera.categories c ORDER BY 1
        """);

    private static async Task NothingSaidAsync(HttpResponseMessage answer, string what)
    {
        Assert.False(answer.IsSuccessStatusCode, $"{what}: {(int)answer.StatusCode}");
        var said = WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct)) + answer.Headers;
        foreach (var word in (string[])["Invented", "cleared everything", "Kept until", "can be put back", "accounts and"]) Assert.False(said.Contains(word, StringComparison.OrdinalIgnoreCase), $"{what} says {word}");
    }

    private static async Task ApiRefusesAsync(HttpClient who, string cleared)
    {
        foreach (var (method, address, body) in new (HttpMethod, string, Google.Protobuf.IMessage?)[]
        {
            (HttpMethod.Get, "/prospera/v1/start-again", null),
            (HttpMethod.Post, "/prospera/v1/start-again", new StartAgainRequest { RequestId = Guid.NewGuid().ToString(), LatestId = cleared, Phrase = "clear everything" }),
            (HttpMethod.Post, $"/prospera/v1/start-again/{cleared}:putBack", new PutBackRequest { RequestId = Guid.NewGuid().ToString(), LatestId = cleared }),
        })
        {
            using var answer = await who.CallRawAsync(method, address, body);
            await NothingSaidAsync(answer, $"{method} {address}");
            Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        }
    }

    private const string OtherTables = "SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind = 'r' AND n.nspname NOT LIKE 'prospera_kept_%' AND n.nspname NOT LIKE 'pg_%' ORDER BY 1";

    /// <param name="status">What each is answered; null for anything that isn't an answer.</param>
    private static async Task RefusedAsync(HttpClient child, HttpClient api, string when, HttpStatusCode? status)
    {
        var got = new List<string>();
        foreach (var address in Reads)
        {
            using var answer = await child.GetAsync(address, Ct);
            var text = await answer.Content.ReadAsStringAsync(Ct);
            var isNothing = status is { } expected ? answer.StatusCode == expected : !answer.IsSuccessStatusCode || (address.Contains("/_parts/", StringComparison.Ordinal) && text is "[]" or "");
            if (!isNothing || text.Contains(Name, StringComparison.Ordinal)) got.Add($"{when}: {address} {(int)answer.StatusCode}");
        }

        foreach (var address in (string[])["/prospera/people/add", "/prospera/accounts/add", "/prospera/search/show", "/prospera/search/results", "/prospera/import/upload"])
        {
            using var answer = await child.PostAsync(address, new FormUrlEncodedContent([new("display_name", "x")]), Ct);
            if (answer.IsSuccessStatusCode) got.Add($"{when}: POST {address} {(int)answer.StatusCode}");
        }

        foreach (var address in (string[])["/prospera/v1/me", "/prospera/v1/people", "/prospera/v1/accounts", "/prospera/v1/net-worth"])
        {
            using var answer = await api.GetAsync(address, Ct);
            if (answer.StatusCode != (status ?? HttpStatusCode.Forbidden)) got.Add($"{when}: {address} {(int)answer.StatusCode}");
        }

        using var searched = await api.PostAsJsonAsync("/prospera/_parts/search", new { q = Part }, Ct);
        if (status is { } closed ? searched.StatusCode != closed : await searched.Content.ReadAsStringAsync(Ct) != "[]") got.Add($"{when}: search {(int)searched.StatusCode}");

        Assert.Empty(got);
    }

    /// <summary>What Foyer's own search page says.</summary>
    private static async Task<string> FoundAsync(HttpClient browser)
    {
        var token = Regex.Match(await browser.GetStringAsync("/search", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        using var found = await browser.PostAsync("/search", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("_handler", "search"), new("q", Part)]), Ct);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        return await found.Content.ReadAsStringAsync(Ct);
    }

    private static async Task NotMentionedAsync(HttpClient child)
    {
        foreach (var page in (string[])[await child.GetStringAsync("/", Ct), await FoundAsync(child)]) Assert.DoesNotContain("/prospera/", page.Replace("/prospera/_assets/", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    /// <summary>Prospera's tools for AI assistants are at Foyer's one address and have none of their own. Each person can be asked to agree to them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Its_own_mcp_server_is_not_there(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var api = await foyer.ApiAsync("parent");
        using var adult = await foyer.SignInAsync("alex");
        using var asked = await adult.GetAsync("/prospera/mcp", Ct);

        Assert.Equal(HttpStatusCode.NotFound, asked.StatusCode);
        var routes = foyer.Of("prospera").Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();
        Assert.Contains(routes, r => r.Contains("prospera/v1/", StringComparison.Ordinal));
        Assert.DoesNotContain(routes, r => r.Contains("prospera/mcp", StringComparison.OrdinalIgnoreCase));
        Assert.True((await api.CallAsync<AssistantAccess>(HttpMethod.Get, "/prospera/v1/assistant")) is { Available: true, On: false });
    }

    /// <summary>What was typed, looked for or quoted by a failure is in nobody's log: the front's no more than the part's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_log_has_what_was_typed_or_what_a_failure_says(bool split)
    {
        var logs = new System.Collections.Concurrent.ConcurrentBag<LogCapture>();
        await using var foyer = await Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], s => s.OpenProsperaToAdults().AddSingleton<ILoggerProvider>(_ =>
        {
            var one = new LogCapture();
            logs.Add(one);
            return one;
        }), "--Logging:LogLevel:Default=Information");
        using var adult = await SetUpAsync(foyer);
        await FoundAsync(adult);
        using var api = await foyer.ApiAsync("parent");
        using var refused = await api.PostAsync("/prospera/v1/transactions", new StringContent($$"""{"amount_cents":"{{Name}}"}""", Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        // A failure nobody expected, whose message quotes a name.
        await using (var db = NpgsqlDataSource.Create(foyer.Database))
        {
            await using var fail = db.CreateCommand("""
                CREATE FUNCTION prospera.quote_it() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'quoted: %', NEW.display_name; END $$;
                CREATE TRIGGER quote_it BEFORE INSERT ON prospera.people FOR EACH ROW EXECUTE FUNCTION prospera.quote_it();
                """);
            await fail.ExecuteNonQueryAsync(Ct);
        }

        using var failed = await api.PostAsJsonAsync("/prospera/v1/people", new { display_name = Name + "-2" }, Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("quoted", await failed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // Entity Framework logs a failed query in words of its own, as it does the failed save above.
        await using (var scope = foyer.Of("prospera").Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.SqlQueryRaw<int>("SELECT CAST('quot' || 'ed: x' AS integer) AS \"Value\"").SingleAsync(Ct));
        }

        var lines = logs.SelectMany(l => l.Lines).ToList();
        Assert.Equal(split ? 2 : 1, logs.Count);
        Assert.Contains(lines, l => l.Contains("Microsoft.EntityFrameworkCore.Query", StringComparison.Ordinal) && l.Contains("It failed.", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Microsoft.EntityFrameworkCore.Update", StringComparison.Ordinal) && l.Contains("It failed.", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Npgsql.PostgresException", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains(Part, StringComparison.Ordinal) || l.Contains("quoted:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Its_tables_and_triggers_are_in_its_own_schema_and_the_extension_in_public(bool split)
    {
        await using var foyer = await StartAsync(split);
        await using var db = NpgsqlDataSource.Create(foyer.Database);

        Assert.Equal(["public"], await ReadAsync(db, "SELECT n.nspname::text FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'btree_gist'"));
        Assert.Empty(await ReadAsync(db, "SELECT tablename::text FROM pg_tables WHERE schemaname = 'public'"));
        Assert.Equal(["prospera"], await ReadAsync(db, "SELECT DISTINCT n.nspname::text FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE t.tgname LIKE 'household_moved%'"));
        var unwatched = await ReadAsync(db, """
            SELECT c.relname::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'prospera' AND c.relkind = 'r' AND NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid = c.oid AND t.tgname = 'household_moved') ORDER BY 1
            """);
        Assert.Equal(((string[])["__EFMigrationsHistory", .. HouseholdVersion.LeftOut, "household_version"]).Order(StringComparer.Ordinal), unwatched.Order(StringComparer.Ordinal));
        Assert.Equal(["1"], await ReadAsync(db, "SELECT count(*)::text FROM prospera.budgets"));
        Assert.NotEqual(["0"], await ReadAsync(db, "SELECT count(*)::text FROM prospera.categories"));
    }

    /// <summary>Someone at psql, as when a lost sign-in is put right (docs/prospera/lost-sign-in.md), has the ordinary search path.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_write_over_an_ordinary_connection_counts_too(bool split)
    {
        await using var foyer = await StartAsync(split);
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        async Task<long> MovesAsync() => long.Parse((await ReadAsync(db, "SELECT sum(moves)::text FROM prospera.household_version"))[0], System.Globalization.CultureInfo.InvariantCulture);
        var before = await MovesAsync();

        await using (var write = db.CreateCommand("""
            BEGIN;
            INSERT INTO prospera.people (id, display_name, issuer, subject, created_at) VALUES (gen_random_uuid(), 'Robin', 'https://example.test', 'lost', now());
            UPDATE prospera.people SET issuer = NULL, subject = NULL WHERE display_name = 'Robin';
            DELETE FROM prospera.assistant_agreements;
            COMMIT;
            """)) await write.ExecuteNonQueryAsync(Ct);

        Assert.Equal(["Robin"], await ReadAsync(db, "SELECT display_name FROM prospera.people WHERE subject IS NULL AND display_name = 'Robin'"));
        // Once for the whole transaction, as over Prospera's own connections.
        Assert.Equal(before + 1, await MovesAsync());
    }

    private static async Task<List<string>> ReadAsync(NpgsqlDataSource db, string sql)
    {
        await using var command = db.CreateCommand(sql);
        await using var rows = await command.ExecuteReaderAsync(Ct);
        var all = new List<string>();
        while (await rows.ReadAsync(Ct)) all.Add(rows.GetString(0));
        return all;
    }
}

[CollectionDefinition(Name)]
public sealed class ArrangementCollection : ICollectionFixture<Services>
{
    public const string Name = "prospera in foyer";
}
