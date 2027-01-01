using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Tests;
using Google.Protobuf;
using Grpc.Core;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What of Prospera a person's calendar shows is their own choice, and nothing but the calendar goes by it.</summary>
public sealed class CalendarChoiceTests(ProsperaFixture fixture, Services services) : IClassFixture<ProsperaFixture>, IClassFixture<Services>
{
    private static readonly DateOnly Today = new(2026, 12, 25);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RecurringItem> RecurAsync(Household home, Account account, string name, RecurringKind kind, string category, Google.Type.Date due, string to = "") =>
        home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = kind, AccountId = account.Id, OtherAccountId = to, CategoryId = category, AmountCents = kind == RecurringKind.Income ? 50_00 : -50_00, Frequency = Frequency.Monthly, FirstDue = due, MatchText = name,
        });

    private static async Task<List<CalendarCategory>> CategoriesAsync(Household home) => [.. (await home.GetAsync<ListCalendarCategoriesResponse>("/prospera/v1/calendar-categories")).Categories];
    private static Task<SetCalendarCategoriesResponse> HideAsync(Household home, params string[] ids) => home.PutAsync<SetCalendarCategoriesResponse>("/prospera/v1/calendar-categories", new SetCalendarCategoriesRequest { HideCategoryIds = { ids } });

    private static async Task<string[]> DueAsync(Household home, bool mine) =>
        [.. (await home.GetAsync<ListOccurrencesResponse>($"/prospera/v1/recurring/occurrences?from.year=2026&from.month=12&from.day=26&to.year=2027&to.month=1&to.day=20{(mine ? "&on_my_calendar=true" : "")}")).Occurrences.Select(o => o.Name).Distinct().Order(StringComparer.Ordinal)];

    [Fact]
    public async Task What_is_hidden_is_kept_for_one_person_and_a_new_category_shows()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        using var other = new Household { Client = await fixture.ApiClientAsync(host, ProsperaRoles.Member, ProsperaFixture.NewSubject()), Alex = home.Alex, Sam = home.Sam };
        await other.PostAsync<Person>("/prospera/v1/me:link", new LinkMeRequest { PersonId = home.Sam.Id });
        // Both may see it.
        var account = await home.AddAsync(home.NewJointAccount());
        var (power, water, unused, pay) = (await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(CategoryKind.Income));
        await RecurAsync(home, account, "Power", RecurringKind.Bill, power.Id, Day(2027, 1, 5));
        var bill = await RecurAsync(home, account, "Water", RecurringKind.Bill, water.Id, Day(2027, 1, 6));
        await RecurAsync(home, account, "Pay", RecurringKind.Income, pay.Id, Day(2027, 1, 7));
        Assert.Equal(new[] { power.Id, water.Id }.Order(), (await CategoriesAsync(home)).Select(c => c.CategoryId).Order());

        await HideAsync(home, water.Id);
        await HideAsync(home, water.Id, Guid.NewGuid().ToString()); // again, and one that's gone
        Assert.Equal([water.Id], (await CategoriesAsync(home)).Where(c => c.Hidden).Select(c => c.CategoryId));
        Assert.Equal(["Pay", "Power"], await DueAsync(home, mine: true));
        Assert.Equal(["Pay", "Power", "Water"], await DueAsync(home, mine: false));
        Assert.Equal(["Pay", "Power", "Water"], await DueAsync(other, mine: true));
        Assert.DoesNotContain(await CategoriesAsync(other), c => c.Hidden);

        // One that came since, and what nobody said anything of.
        await RecurAsync(home, account, "Books", RecurringKind.Bill, unused.Id, Day(2027, 1, 8));
        Assert.Equal(["Books", "Pay", "Power"], await DueAsync(home, mine: true));

        // While it's hidden it can be shown again, though no bill has it now.
        await home.DeleteRawAsync($"/prospera/v1/recurring/{bill.Id}");
        Assert.Contains(await CategoriesAsync(home), c => c.CategoryId == water.Id && c.Hidden);
        await home.PutRawAsync("/prospera/v1/calendar-categories", new SetCalendarCategoriesRequest { ShowCategoryIds = { power.Id }, HideCategoryIds = { power.Id } }).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PutRawAsync("/prospera/v1/calendar-categories", new SetCalendarCategoriesRequest { HideCategoryIds = { "water" } }).AssertRefusedAsync(StatusCode.InvalidArgument);

        // Deleted, it takes the choice along.
        Assert.Equal(HttpStatusCode.OK, (await home.DeleteRawAsync($"/prospera/v1/categories/{water.Id}")).StatusCode);
        Assert.DoesNotContain(await CategoriesAsync(home), c => c.Hidden);
    }

    /// <summary>Foyer's calendar for two adults, one of them not let in, and a child: money in and transfers wait to be turned on, and each has their own.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Setting("prospera.calendar_bills")]
    [Setting("prospera.calendar_paid")]
    [Setting("prospera.calendar_income")]
    [Setting("prospera.calendar_transfers")]
    public async Task Each_person_has_their_own_calendar_and_reminders_and_the_rest_stay(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["prospera"], () => [new ProsperaModule()], null);
        using var api = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        using var alex = await foyer.SignInAsync("alex");
        using var gran = await foyer.SignInAsync("gran");
        (await api.GetAsync("/v1/time-zone", Ct)).EnsureSuccessStatusCode(); // which makes them a person of Foyer's
        await using (var db = NpgsqlDataSource.Create(foyer.Database))
        {
            await using var letIn = db.CreateCommand("INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'prospera', true, now() FROM home.people WHERE name NOT LIKE 'gran%'");
            await letIn.ExecuteNonQueryAsync(Ct);
        }

        await Arrangement.SettleAsync();
        var me = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Tests" });
        using var home = new Household { Client = api, Alex = me, Sam = me };
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).DateTime);
        var (account, savings, water, pay) = (await home.AddAsync(), await home.AddAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(CategoryKind.Income));
        await RecurAsync(home, account, "ZQWATER", RecurringKind.Bill, water.Id, today.ToProto());
        await RecurAsync(home, account, "ZQPAID", RecurringKind.Bill, (await home.AddCategoryAsync()).Id, today.ToProto());
        await home.SpendAsync(account, today.ToProto(), -50_00, "ZQPAID");
        await RecurAsync(home, account, "ZQPAY", RecurringKind.Income, pay.Id, today.ToProto());
        await RecurAsync(home, account, "ZQSAVE", RecurringKind.Transfer, "", today.ToProto(), savings.Id);

        await RecurAsync(home, account, "ZQLATE", RecurringKind.Bill, water.Id, today.AddDays(-3).ToProto());

        var url = $"/v1/calendar?first_day={today:yyyy-MM-dd}&last_day={today.AddDays(5):yyyy-MM-dd}";
        async Task<string> OnAsync(HttpClient http) => string.Join(' ', (IEnumerable<string?>)((await http.GetFromJsonAsync<JsonElement>(url, Ct)).TryGetProperty("entries", out var all) ? all.EnumerateArray().Select(e => e.GetProperty("title").GetString()).Order(StringComparer.Ordinal) : []));
        async Task ChooseAsync(string id, string value) => (await api.PutAsJsonAsync("/v1/people/me/settings/prospera." + id, new { value }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal("ZQPAID ZQWATER", await OnAsync(api));
        await ChooseAsync("calendar_income", "true");
        await ChooseAsync("calendar_transfers", "true");
        Assert.Equal("ZQPAID ZQPAY ZQSAVE ZQWATER", await OnAsync(api));
        await ChooseAsync("calendar_paid", "false");
        Assert.Equal("ZQPAY ZQSAVE ZQWATER", await OnAsync(api));
        await HideAsync(home, water.Id);
        Assert.Equal("ZQPAY ZQSAVE", await OnAsync(api));
        // Hidden here, it's as it was in Prospera's own list, in search, and among what needs a look.
        Assert.Contains("ZQLATE", await api.GetStringAsync("/v1/attention", Ct), StringComparison.Ordinal);
        Assert.Contains((await home.GetAsync<ListOccurrencesResponse>($"/prospera/v1/recurring/occurrences?from.year={today.Year}&from.month={today.Month}&from.day={today.Day}&to.year={today.Year}&to.month={today.Month}&to.day={today.Day}")).Occurrences, o => o.Name == "ZQWATER");
        Assert.Contains("ZQWATER", await (await api.PostAsJsonAsync("/v1/search", new { q = "ZQWATER" }, Ct)).Content.ReadAsStringAsync(Ct));
        await home.PutAsync<SetCalendarCategoriesResponse>("/prospera/v1/calendar-categories", new SetCalendarCategoriesRequest { ShowCategoryIds = { water.Id } });
        await ChooseAsync("calendar_bills", "false");
        Assert.Equal("ZQPAY ZQSAVE", await OnAsync(api));
        await ChooseAsync("on_calendar", "false");
        Assert.Equal("", await OnAsync(api));

        // Nobody else's moved. Prospera is for adults: a child has nothing of it to choose.
        using (await alex.SendAsync(Pages.FormRequest(await alex.ReadPageAsync("/prospera/choose"), "/prospera/choose/link", ("person_id", "new"), ("new_display_name", "Alex")), Ct)) { }
        Assert.Contains("value=\"prospera.calendar_bills\" checked", await alex.GetStringAsync("/calendar/shows", Ct), StringComparison.Ordinal);
        Assert.Equal("", await OnAsync(child));
        Assert.NotEqual(HttpStatusCode.OK, (await child.PutAsJsonAsync("/v1/people/me/settings/prospera.calendar_income", new { value = "true" }, Ct)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await child.GetAsync("/prospera/v1/calendar-categories", Ct)).StatusCode);
        using var robin = await foyer.SignInAsync("child-robin");
        foreach (var closed in new[] { robin, gran }) Assert.DoesNotContain("\"prospera.", await closed.GetStringAsync("/calendar/shows", Ct), StringComparison.Ordinal);
    }

    /// <summary>The ticks, by plain form: what isn't ticked is hidden, and a category that came since the page was opened is left as it is.</summary>
    [Fact]
    public async Task The_page_hides_what_is_unticked_and_nothing_it_did_not_have()
    {
        await using var host = fixture.OnNewDatabase(Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var account = await home.AddAsync();
        var (power, water, late) = (await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync());
        Assert.Contains("no regular bills yet", await browser.ReadPageAsync("/prospera/recurring/calendar"), StringComparison.Ordinal);
        await RecurAsync(home, account, "Power", RecurringKind.Bill, power.Id, Day(2027, 1, 5));
        await RecurAsync(home, account, "Water", RecurringKind.Bill, water.Id, Day(2027, 1, 6));
        var page = await browser.ReadPageAsync("/prospera/recurring/calendar");
        await RecurAsync(home, account, "Books", RecurringKind.Bill, late.Id, Day(2027, 1, 8));
        using var saved = await browser.SendAsync(Pages.FormRequest(page, "/prospera/recurring/calendar/choose", ("category", power.Id)), Ct);
        Assert.Equal("/prospera/recurring/calendar?saved=true", saved.Headers.Location?.OriginalString);
        Assert.Equal([water.Id], (await CategoriesAsync(home)).Where(c => c.Hidden).Select(c => c.CategoryId));
        Assert.Equal(["Books", "Power"], await DueAsync(home, mine: true));
    }
}
