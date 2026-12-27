using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Letting an assistant read, seeing what it looked at, and stopping it. Foyer has no way in for one: <see cref="AssistantDoor"/> stands in.</summary>
public sealed class AssistantJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Someone_allows_an_assistant_sees_what_it_looked_at_and_stops_it(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(javaScript, phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/profile");
        await Expect(page.Locator("#main")).ToContainTextAsync("No assistant can read anything.");
        await page.OpenPanelAsync("AI assistant", javaScript);
        var panel = page.Locator("#panel");
        await Expect(panel).ToContainTextAsync("No assistant can read anything.");
        await Expect(panel).ToContainTextAsync("It goes to the company behind the assistant, and can't be taken back.");

        await panel.GetByRole(AriaRole.Button, new() { Name = "Allow for 90 days" }).ClickAsync();
        await Expect(panel).ToContainTextAsync("Allows it until");
        await scene.Host.AskAsAssistantAsync("alex", "get_spending", """{"from":"2026-10","to":"2026-11"}""");
        await page.ReloadAsync();
        await Expect(panel.GetByRole(AriaRole.Row).Filter(new() { HasText = "Spending by category" })).ToContainTextAsync("1 Oct 2026 to 30 Nov 2026");

        await panel.GetByRole(AriaRole.Button, new() { Name = "Stop now" }).ClickAsync();
        await Expect(panel).ToContainTextAsync("Hasn't allowed it");
        await scene.Host.AskAsAssistantAsync("alex", "get_net_worth");
        await page.ReloadAsync();
        await Expect(panel.GetByRole(AriaRole.Row).Filter(new() { HasText = "Net worth" })).ToContainTextAsync("Refused");
    }

    /// <summary>Only a real server holds to the limit, so this isn't among the integration tests.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_request_over_64_KB_is_refused_with_or_without_a_length(bool inChunks)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.Api.CallAsync<AssistantAccess>(HttpMethod.Post, "/prospera/v1/assistant:allow", new AllowAssistantRequest());

        Assert.Equal(System.Net.HttpStatusCode.OK, await SendAsync(60_000));
        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, await SendAsync(70_000));

        async Task<System.Net.HttpStatusCode> SendAsync(int filler)
        {
            using var client = await scene.Host.AssistantAsync("alex");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/prospera/mcp")
            {
                Content = new StringContent($$"""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{ "_meta":{"filler":"{{new string('x', filler)}}"} } }""", System.Text.Encoding.UTF8, "application/json"),
                Headers = { Accept = { new("application/json"), new("text/event-stream") }, TransferEncodingChunked = inChunks },
            };
            if (inChunks) request.Content.Headers.ContentLength = null;
            using var answer = await client.SendAsync(request, TestContext.Current.CancellationToken);
            return answer.StatusCode;
        }
    }
}
