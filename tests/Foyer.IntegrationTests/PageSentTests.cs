using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Host.Notifications;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Foyer.IntegrationTests;

/// <summary>"Send to my phone": a page goes to one's own phones, or another adult's, and never anywhere else.</summary>
public class PageSentTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    /// <summary>A phone of somebody's, as if they'd turned notifications on there.</summary>
    private static async Task<(string Endpoint, string Id)> PhoneAsync(Arrangement foyer, string subject, string label = "Phone")
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var owner = await db.People.SingleAsync(p => p.Subject == subject, Ct);
        var device = new PushDeviceEntity { Id = Guid.CreateVersion7(), PersonId = owner.Id, IsAdult = owner.SignedInAsAdult == true, Endpoint = "https://web.push.apple.com/" + Guid.NewGuid().ToString("N"), P256dh = "a", Auth = "b", Label = label, Enabled = true, CreatedAt = DateTimeOffset.UtcNow };
        db.PushDevices.Add(device);
        await db.SaveChangesAsync(Ct);
        return (device.Endpoint, device.Id.ToString());
    }

    private static async Task<string> IdOfAsync(Arrangement foyer, string subject)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<HomeDbContext>().People.SingleAsync(p => p.Subject == subject, Ct)).Id.ToString();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient who, string to, params (string Name, string Value)[] fields)
    {
        var token = Regex.Match(await who.GetStringAsync("/notifications", Ct), "__RequestVerificationToken\" value=\"([^\"]+)").Groups[1].Value;
        return await who.PostAsync(to, new FormUrlEncodedContent([new("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Name, f.Value))]), Ct);
    }

    private static async Task<string> SendAsync(HttpClient who, params (string Name, string Value)[] fields)
    {
        using var answer = await PostAsync(who, "/send", fields);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        return Uri.UnescapeDataString(answer.Headers.Location!.ToString());
    }

    /// <summary>How many pages they've been sent are under their bell.</summary>
    private static async Task<int> ListedAsync(HttpClient who) => Regex.Count(await who.GetStringAsync("/attention", Ct), "\"Open: A page in ");

    private static async Task ChooseAsync(HttpClient who, string id, string value) => (await who.PutAsJsonAsync("/v1/people/me/settings/" + id, new { value }, Ct)).EnsureSuccessStatusCode();

    [Theory]
    [MemberData(nameof(Both))]
    public async Task To_my_phone_it_opens_that_very_page_and_says_nothing_of_it(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var alex = await foyer.SignInAsync("alex");
        const string Page = "/alpha/plan?view=week";
        // In everyone's menu, for the page it's on.
        Assert.Contains("href=\"/send?page=%2Falpha%2Fplan%3Fview%3Dweek\"", await alex.GetStringAsync(Page, Ct), StringComparison.Ordinal);
        // With no phone it says what to do.
        var none = await alex.GetStringAsync("/send?page=" + Uri.EscapeDataString(Page), Ct);
        Assert.Contains("None of your phones gets notifications yet", none, StringComparison.Ordinal);
        Assert.Contains("href=\"/notifications\"", none, StringComparison.Ordinal);
        Assert.Contains("there's nowhere to send it", await SendAsync(alex, ("page", Page)), StringComparison.Ordinal);

        var (phone, _) = await PhoneAsync(foyer, "alex");
        Assert.EndsWith("&done=you", await SendAsync(alex, ("page", Page)));
        var (to, notice) = Assert.Single(foyer.Pushes.Sent);
        Assert.Equal((phone, "A page in Alpha", "You sent yourself this.", Page), (to, notice.Title, notice.Body, notice.Path));
        // Under the bell too, once however often it's sent.
        await SendAsync(alex, ("page", Page));
        Assert.Equal(1, await ListedAsync(alex));
        Assert.Contains("A page in Alpha", await alex.GetStringAsync("/attention", Ct), StringComparison.Ordinal);
        // Its words are closed where they're kept.
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var kept = await scope.ServiceProvider.GetRequiredService<HomeDbContext>().Notices.AsNoTracking().SingleAsync(Ct);
        Assert.DoesNotContain("plan", kept.Words + kept.Tag + kept.Item, StringComparison.OrdinalIgnoreCase);
        // One of Foyer's own pages, in no part.
        await SendAsync(alex, ("page", "/calendar"));
        Assert.Equal(("A page in Foyer", "/calendar"), (foyer.Pushes.Sent.Last().Notice.Title, foyer.Pushes.Sent.Last().Notice.Path));
        Assert.Equal(2, await ListedAsync(alex));
    }

    [Fact]
    public async Task With_more_than_one_device_it_goes_to_those_chosen_and_never_to_anothers()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var sam = await foyer.SignInAsync("sam");
        var (phone, tablet, theirs) = (await PhoneAsync(foyer, "alex", "iPhone"), await PhoneAsync(foyer, "alex", "iPad"), await PhoneAsync(foyer, "sam"));
        var page = await alex.GetStringAsync("/send?page=%2Falpha", Ct);
        Assert.Equal(2, Regex.Count(page, "name=\"device\""));
        Assert.DoesNotContain(theirs.Endpoint, page, StringComparison.Ordinal);

        await SendAsync(alex, ("page", "/alpha"), ("choosing", "true"), ("device", phone.Id));
        Assert.Equal([phone.Endpoint], foyer.Pushes.Sent.Select(s => s.Endpoint));
        Assert.Contains("error=Choose which to send it to.", await SendAsync(alex, ("page", "/alpha"), ("choosing", "true")), StringComparison.Ordinal);
        Assert.Contains("error=That device isn't there any more.", await SendAsync(alex, ("page", "/alpha"), ("device", theirs.Id)), StringComparison.Ordinal);
        Assert.Single(foyer.Pushes.Sent);
        await SendAsync(alex, ("page", "/alpha"));
        Assert.Equal(new[] { phone.Endpoint, tablet.Endpoint }.Order(), foyer.Pushes.Sent.Skip(1).Select(s => s.Endpoint).Order());
    }

    /// <summary>Whatever the form or the API is given.</summary>
    [Theory]
    [MemberData(nameof(Both))]
    public async Task Only_a_page_of_this_foyers_that_they_can_open_is_sent(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var robin = await foyer.SignInAsync("child-robin");
        await PhoneAsync(foyer, "child-robin");
        // Beta is for adults: to a child it's as if it weren't there.
        foreach (var path in (string[])["//elsewhere.example", "https://elsewhere.example/", "/signout", "/v1/people", "/alpha/_parts/card", "/alpha?token=abc", "/beta", "/BETA/costs"])
        {
            Assert.Contains("error=That isn't a page that can be sent.", await SendAsync(robin, ("page", path)), StringComparison.Ordinal);
            Assert.Contains("That page can't be sent.", WebUtility.HtmlDecode(await robin.GetStringAsync("/send?page=" + Uri.EscapeDataString(path), Ct)), StringComparison.Ordinal);
        }

        Assert.Empty(foyer.Pushes.Sent);
        await SendAsync(robin, ("page", "/alpha"));
        Assert.Single(foyer.Pushes.Sent);
        // Without the form's own token it's another site's.
        Assert.Equal(HttpStatusCode.BadRequest, (await robin.PostAsync("/send", new FormUrlEncodedContent([new("page", "/alpha")]), Ct)).StatusCode);
        // No row for a page that can't be sent, or one that isn't there.
        Assert.DoesNotContain("send-this", await robin.GetStringAsync("/send?page=%2Falpha", Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("send-this", await (await robin.GetAsync("/alpha/nothing-here", Ct)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Single(foyer.Pushes.Sent);
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task To_another_adult_only_if_they_can_open_the_part(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var alex = await foyer.SignInAsync("alex");
        using var sam = await foyer.SignInAsync("sam");
        using var robin = await foyer.SignInAsync("child-robin");
        var (_, sams, robins) = (await PhoneAsync(foyer, "alex"), await PhoneAsync(foyer, "sam"), await PhoneAsync(foyer, "child-robin"));
        var (samId, robinId) = (await IdOfAsync(foyer, "sam"), await IdOfAsync(foyer, "child-robin"));
        var page = await alex.GetStringAsync("/send?page=%2Fbeta", Ct);
        Assert.Contains($"value=\"{samId}\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain(robinId, page, StringComparison.Ordinal);

        Assert.EndsWith("&done=" + samId, await SendAsync(alex, ("page", "/beta"), ("person", samId)));
        var (to, notice) = Assert.Single(foyer.Pushes.Sent);
        Assert.Equal((sams.Endpoint, "A page in Beta", "alex sent you this.", "/beta"), (to, notice.Title, notice.Body, notice.Path));
        Assert.Equal(1, await ListedAsync(sam));
        Assert.Equal(0, await ListedAsync(alex));

        // A child is sent nothing, and nor is somebody made up.
        foreach (var who in (string[])[robinId, Guid.NewGuid().ToString(), "sam"])
            Assert.Contains("error=They can't be sent that page.", await SendAsync(alex, ("page", "/alpha"), ("person", who)), StringComparison.Ordinal);
        Assert.Single(foyer.Pushes.Sent);

        // Kept out of the part since: not sent, and what was is gone from their list.
        (await PostAsync(alex, "/people/access", ("id", samId), ("shown", "beta"), ("was", "beta"))).Dispose();
        await Arrangement.SettleAsync();
        Assert.Contains("error=They can't be sent that page.", await SendAsync(alex, ("page", "/beta"), ("person", samId)), StringComparison.Ordinal);
        Assert.Equal(0, await ListedAsync(sam));
        // Any other still goes.
        await SendAsync(alex, ("page", "/alpha"), ("person", samId));
        Assert.Equal(2, foyer.Pushes.Sent.Count);
        Assert.DoesNotContain(foyer.Pushes.Sent, s => s.Endpoint == robins.Endpoint);
    }

    /// <summary>"Off" and quiet hours are about what others send. One's own is pressed, and comes.</summary>
    [Fact]
    [Setting("home.page_sent.on")]
    public async Task What_others_send_can_be_off_or_wait_and_ones_own_always_comes()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        // By the API, which is what sets both.
        using var me = await foyer.ApiAsync("parent");
        await me.GetStringAsync("/v1/assistants", Ct);
        using var alex = await foyer.SignInAsync("alex");
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var subject = await scope.ServiceProvider.GetRequiredService<HomeDbContext>().People.Where(p => p.Subject != "alex").Select(p => p.Subject!).SingleAsync(Ct);
        var (phone, id) = ((await PhoneAsync(foyer, subject)).Endpoint, await IdOfAsync(foyer, subject));
        async Task<int> ListedAsync() => Regex.Count(await me.GetStringAsync("/v1/attention", Ct), "\"A page in ");
        async Task MineAsync(string page) => (await me.PostAsJsonAsync("/v1/pages:send", new { path = page }, Ct)).EnsureSuccessStatusCode();
        async Task KindAsync(bool enabled) => (await me.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "home.page_sent", enabled } } }, Ct)).EnsureSuccessStatusCode();

        await KindAsync(false);
        var said = await SendAsync(alex, ("page", "/alpha"), ("person", id));
        // Whoever sent it isn't told it's off.
        Assert.EndsWith("&done=" + id, said);
        Assert.Empty(foyer.Pushes.Sent);
        Assert.Equal(1, await ListedAsync());
        await MineAsync("/alpha/plan");
        Assert.Equal([phone], foyer.Pushes.Sent.Select(s => s.Endpoint));

        await KindAsync(true);
        var home = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"));
        await ChooseAsync(me, "home.quiet_from", home.AddHours(-1).ToString("HH:mm"));
        await ChooseAsync(me, "home.quiet_until", home.AddHours(1).ToString("HH:mm"));
        await ChooseAsync(me, "home.quiet", "true");
        await SendAsync(alex, ("page", "/calendar"), ("person", id));
        await SendAsync(alex, ("page", "/alpha?held=1"), ("person", id));
        Assert.Single(foyer.Pushes.Sent);
        await MineAsync("/beta");
        Assert.Equal("You sent yourself this.", foyer.Pushes.Sent.Last().Notice.Body);
        Assert.Equal(2, foyer.Pushes.Sent.Count);
        // Afterwards they're told once how much there was: a page of Foyer's own, and one in a part.
        for (var i = 0; i < 2; i++) await AfterQuiet.RunAsync(scope.ServiceProvider, DateTimeOffset.UtcNow.AddMinutes(61 + i), Ct);
        Assert.Equal("There are 2 things to see.", Assert.Single(foyer.Pushes.Sent.Skip(2)).Notice.Body);
    }

    [Fact]
    public async Task Too_many_are_refused_in_words_and_as_429()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, "--Home:PagesSent=5");
        using var alex = await foyer.SignInAsync("alex");
        await PhoneAsync(foyer, "alex");
        for (var i = 0; i < 5; i++) Assert.EndsWith("&done=you", await SendAsync(alex, ("page", "/alpha")));
        Assert.Contains("error=That's a lot of pages sent in a short time.", await SendAsync(alex, ("page", "/alpha")), StringComparison.Ordinal);
        Assert.Equal(5, foyer.Pushes.Sent.Count);
        using var me = await foyer.ApiAsync("parent");
        await me.GetStringAsync("/v1/assistants", Ct);
        var id = await IdOfAsync(foyer, "alex");
        for (var i = 0; i < 5; i++) (await me.PostAsJsonAsync("/v1/pages:send", new { path = "/alpha", personId = id }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await me.PostAsJsonAsync("/v1/pages:send", new { path = "/alpha", personId = id }, Ct)).StatusCode);
    }

    /// <summary>Lost on the way and sent again, it's sent once.</summary>
    [Fact]
    public async Task Sent_later_from_a_phones_queue_it_goes_once()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        await PhoneAsync(foyer, "alex");
        alex.DefaultRequestHeaders.Add("X-Foyer-Change", Guid.NewGuid().ToString());
        using var first = await PostAsync(alex, "/send", ("page", "/alpha"));
        using var again = await PostAsync(alex, "/send", ("page", "/alpha"));
        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.NoContent), (first.StatusCode, again.StatusCode));
        Assert.Single(foyer.Pushes.Sent);
    }

    /// <summary>To its person's own phone an assistant may send as told. To someone else's the person says yes first, and reads whose.</summary>
    [Fact]
    public async Task An_assistant_asks_before_it_sends_to_someone_else()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var person = await foyer.ApiAsync("parent");
        await person.GetStringAsync("/v1/assistants", Ct);
        using var alex = await foyer.SignInAsync("alex");
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var subject = await scope.ServiceProvider.GetRequiredService<HomeDbContext>().People.Where(p => p.Subject != "alex").Select(p => p.Subject!).SingleAsync(Ct);
        var (mine, theirs, alexId) = (await PhoneAsync(foyer, subject), await PhoneAsync(foyer, "alex"), await IdOfAsync(foyer, "alex"));
        await using var helper = await AssistantTests.ConnectAsync(foyer, "parent");
        async Task<string> CallAsync(string tool, Dictionary<string, object?> with) => string.Concat((await helper.CallToolAsync(tool, with, cancellationToken: Ct)).Content.OfType<TextContentBlock>().Select(c => c.Text));
        async Task AnswerAsync() => (await person.PostAsJsonAsync($"/v1/assistant-asks/{(await AsksAsync()).Last().GetProperty("id").GetString()}:answer", new { yes = true, lookOnly = false, hours = 1 }, Ct)).EnsureSuccessStatusCode();
        async Task<JsonElement[]> AsksAsync() => [.. (await person.GetFromJsonAsync<JsonElement>("/v1/assistant-asks", Ct)).GetProperty("asks").EnumerateArray()];
        Assert.StartsWith("Asked.", await CallAsync("ask_for_access", new() { ["part"] = "home", ["change"] = true }));
        await AnswerAsync();

        foyer.Pushes.Sent.Clear();
        Assert.Contains("\"delivered\"", await CallAsync("send_page_to_phone", new() { ["path"] = "/alpha/plan" }), StringComparison.Ordinal);
        Assert.Equal([mine.Endpoint], foyer.Pushes.Sent.Select(s => s.Endpoint));
        Assert.Contains(alexId, await CallAsync("who_can_be_sent_a_page", new() { ["path"] = "/alpha/plan" }), StringComparison.Ordinal);

        var held = await CallAsync("send_page_to_phone", new() { ["path"] = "/alpha/plan", ["personId"] = alexId });
        Assert.DoesNotContain(foyer.Pushes.Sent, s => s.Endpoint == theirs.Endpoint);
        Assert.StartsWith("Send “alex” a notification that opens “/alpha/plan”.", (await AsksAsync()).Last().GetProperty("says").GetString());
        await AnswerAsync();
        Assert.StartsWith("Sent.", await CallAsync("check_on_call", new() { ["callId"] = Regex.Match(held, "callId \"([^\"]+)\"").Groups[1].Value }));
        Assert.Single(foyer.Pushes.Sent, s => s.Endpoint == theirs.Endpoint);
    }
}
