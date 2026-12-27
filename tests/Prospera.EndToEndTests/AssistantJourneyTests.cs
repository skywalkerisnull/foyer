using System.Web;
using Microsoft.Playwright;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Letting an assistant read, seeing what it looked at, and stopping it.</summary>
public sealed class AssistantJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Someone_allows_an_assistant_sees_what_it_looked_at_and_stops_it(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(javaScript, phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/profile");
        await Expect(page.Locator("main")).ToContainTextAsync("No assistant can read anything.");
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
        await scene.Api.CallAsync<AssistantAccess>(HttpMethod.Post, "/v1/assistant:allow", new AllowAssistantRequest());

        Assert.Equal(System.Net.HttpStatusCode.OK, await SendAsync(60_000));
        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, await SendAsync(70_000));

        async Task<System.Net.HttpStatusCode> SendAsync(int filler)
        {
            using var client = await scene.Host.AssistantAsync("alex");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = new StringContent($$"""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{ "_meta":{"filler":"{{new string('x', filler)}}"} } }""", System.Text.Encoding.UTF8, "application/json"),
                Headers = { Accept = { new("application/json"), new("text/event-stream") }, TransferEncodingChunked = inChunks },
            };
            if (inChunks) request.Content.Headers.ContentLength = null;
            using var answer = await client.SendAsync(request, TestContext.Current.CancellationToken);
            return answer.StatusCode;
        }
    }

    /// <summary>What Claude Code does with nothing but the address and a client id: finds where to sign in, and comes back as the same person as in the pages.</summary>
    [Fact]
    public async Task An_assistant_finds_the_sign_in_page_by_itself()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.Api.CallAsync<AssistantAccess>(HttpMethod.Post, "/v1/assistant:allow", new AllowAssistantRequest());
        await using var client = await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(scene.Host.BaseUrl + "/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
                OAuth = new ClientOAuthOptions
                {
                    ClientId = "prospera-assistant", RedirectUri = new Uri("http://localhost:8765/callback"), AuthorizationCallbackHandler = async (asked, ct) =>
                    {
                        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
                        using var signedIn = await http.PostAsync(asked.AuthorizationUri, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = "alex" }), ct);
                        var answer = HttpUtility.ParseQueryString(signedIn.Headers.Location!.Query);
                        return new AuthorizationResult { Code = answer["code"], State = answer["state"], Iss = answer["iss"] };
                    },
                },
            }), cancellationToken: TestContext.Current.CancellationToken);

        var accounts = await client.CallToolAsync("list_accounts", cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotEqual(true, accounts.IsError);
        Assert.Contains("Everyday", accounts.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Single().Text, StringComparison.Ordinal);
    }
}
