using System.Net;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Pages whose slow figures come after them, with grey shapes in their place until then.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class LaterPageTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private const string Waiting = "aria-busy=\"true\"", Script = "prospera.script=1";

    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 28));
    private Household home = null!;
    private HttpClient browser = null!;
    private Account everyday = null!;
    private Scenario scenario = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        everyday = await home.AddAsync(opening: 2_000_000);
        await home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "New roof", AccountId = everyday.Id, TargetCents = 5_000_000 });
        scenario = await home.PostAsync<Scenario>("/prospera/v1/scenarios", new CreateScenarioRequest { Name = "Prices rise" });
        await home.PostAsync<Scenario>($"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest { Change = new() { ShiftRates = new() { Scope = RateScope.Both, From = Day(2027, 2, 1), DeltaBp = 50 } } });
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    [Theory]
    [InlineData("/prospera/overview", "New roof")]
    [InlineData("/prospera/goals", "id=\"goal-")]
    [InlineData("/prospera/forecast", "id=\"cash-flow-narrow\"")]
    [InlineData("/prospera/whatif", "id=\"cash-compare-narrow\"")]
    [InlineData("/prospera/whatif?show=worth", "id=\"compare-narrow\"")]
    [InlineData("/prospera/whatif/{id}?show=worth", "id=\"worth-chart-narrow\"")]
    [InlineData("/prospera/forecast/details", "class=\"stack\"")]
    [InlineData("/prospera/forecast/tax", "No tax is worked out yet.")]
    public async Task Figures_come_later_only_when_they_arent_remembered_and_a_script_can_fetch_them(string address, string figures)
    {
        address = address.Replace("{id}", scenario.Id, StringComparison.Ordinal);

        // Nothing says that this browser runs scripts.
        var plain = await ReadAsync(address);
        Assert.DoesNotContain(Waiting, plain, StringComparison.Ordinal);
        Assert.Contains(figures, plain, StringComparison.Ordinal);

        await ChangeAsync();
        var first = await ReadAsync(address, cookie: Script);
        Assert.Contains(Waiting, first, StringComparison.Ordinal);
        Assert.DoesNotContain(figures, first, StringComparison.Ordinal);
        Assert.Contains("<h1", first, StringComparison.Ordinal);
        Assert.Contains("url=/prospera/whole?page=" + Uri.EscapeDataString(address), first, StringComparison.Ordinal);

        // What the script then asks for has everything, and the same parts to put it in.
        var whole = await ReadAsync(address, "whole", Script);
        Assert.DoesNotContain(Waiting, whole, StringComparison.Ordinal);
        Assert.Contains(figures, whole, StringComparison.Ordinal);
        foreach (var id in Parts(first)) Assert.Contains(id, Parts(whole));

        // Remembered now, so there is nothing to wait for.
        Assert.DoesNotContain(Waiting, await ReadAsync(address, cookie: Script), StringComparison.Ordinal);
        await ChangeAsync();
        Assert.Contains(Waiting, await ReadAsync(address, "1"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/prospera/accounts")]
    [InlineData("/prospera/week")]
    [InlineData("/prospera/whatif/new")]
    public async Task Other_pages_are_always_whole(string address)
    {
        await ChangeAsync();

        Assert.DoesNotContain("class=\"later\"", await ReadAsync(address, cookie: Script), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_form_and_a_form_that_was_asked_for_come_whole()
    {
        browser.DefaultRequestHeaders.Add("Cookie", Script);
        var goals = await browser.ReadPageAsync("/prospera/goals/add");
        await ChangeAsync();

        using var refused = await browser.SendAsync(Pages.FormRequest(goals, "/prospera/goals/add", ("name", "")), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.DoesNotContain(Waiting, await refused.ReadHtmlAsync(), StringComparison.Ordinal);
        await ChangeAsync();
        Assert.DoesNotContain(Waiting, await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}/changes/add?add=rates"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_call_that_doesnt_wait_is_refused_until_the_answer_is_remembered()
    {
        async Task<HttpStatusCode> AskAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/prospera/v1/goals:progress");
            request.Headers.Add(HouseholdMemory.OnlyRemembered, "true");
            using var answer = await home.Client.SendAsync(request, Ct);
            return answer.StatusCode;
        }

        await ChangeAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await AskAsync());

        // Being refused began it.
        var status = HttpStatusCode.ServiceUnavailable;
        for (var i = 0; i < 100 && status != HttpStatusCode.OK; i++)
        {
            await Task.Delay(100, Ct);
            status = await AskAsync();
        }

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Theory]
    [InlineData("/prospera/forecast?years=5", "/prospera/forecast?years=5")]
    [InlineData("https://elsewhere.example/", "/prospera/overview")]
    [InlineData("//elsewhere.example/", "/prospera/overview")]
    public async Task Without_scripts_the_whole_page_is_a_step_away(string asked, string shown)
    {
        using var answer = await browser.GetAsync("/prospera/whole?page=" + Uri.EscapeDataString(asked), Ct);

        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal(shown, answer.Headers.Location?.OriginalString);
        Assert.Contains(answer.Headers.GetValues("Set-Cookie"), c => c.StartsWith("prospera.script=;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_is_compared_is_ticked_with_its_line_and_what_it_comes_to()
    {
        var page = await browser.ReadPageAsync($"/prospera/whatif?chosen=true&with={scenario.Id}&years=5");

        Assert.Matches($"name=\"with\" value=\"{scenario.Id}\" checked", page);
        Assert.Contains("<line class=\"line s-1\"", page, StringComparison.Ordinal);
        Assert.Matches("aria-current=\"(page|true)\"[^>]*>5 years", page);
    }

    /// <summary>Any change, so that no forecast is remembered.</summary>
    private Task ChangeAsync() => home.SpendAsync(everyday, Day(2026, 12, 1), -1_000);

    private static List<string> Parts(string html) =>
        [.. html.Split("id=\"later-").Skip(1).Select(p => p[..p.IndexOf('"', StringComparison.Ordinal)]).Where(id => id is not ("status" or "failed"))];

    private async Task<string> ReadAsync(string address, string? fetched = null, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (fetched is not null) request.Headers.Add("X-Prospera-Page", fetched);
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        using var answer = await browser.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return await answer.ReadHtmlAsync();
    }
}
