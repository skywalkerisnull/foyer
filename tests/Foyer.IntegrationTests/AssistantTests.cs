using System.Net;
using System.Reflection;
using System.Text;
using Foyer.Tests;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Foyer.IntegrationTests;

/// <summary>Every part's tools at one address, whichever container the part is in, and only for those who can open it.</summary>
public class AssistantTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly string[] Ours = ["get_notification_settings", "list_my_devices", "needs_a_look", "push_signup_help", "remove_device", "search_foyer", "send_test_notification", "set_device_notifications", "set_notification"];
    public static TheoryData<bool> Both => [false, true];

    private static async Task<McpClient> ConnectAsync(Arrangement foyer, string role) => await McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(foyer.Address, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, await foyer.ApiAsync(role), ownsHttpClient: true), cancellationToken: Ct);

    private static async Task<string[]> NamesAsync(McpClient client) => [.. (await client.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order()];

    private static async Task<(bool Failed, string Text)> CallAsync(McpClient client, string tool, Dictionary<string, object?>? with = null)
    {
        var result = await client.CallToolAsync(tool, with, cancellationToken: Ct);
        return (result.IsError == true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task Someone_is_offered_the_tools_of_the_parts_they_can_open(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        await using var adult = await ConnectAsync(foyer, "parent");
        await using var child = await ConnectAsync(foyer, "child");

        Assert.Equal((IEnumerable<string>)Ours.Concat(["add_note", "count_costs"]).Order(), await NamesAsync(adult));
        Assert.Contains("Beta is about money.", adult.ServerInstructions);
        Assert.Equal((IEnumerable<string>)Ours.Append("add_note").Order(), await NamesAsync(child));
        Assert.DoesNotContain("Beta", child.ServerInstructions);
        Assert.Equal((true, "Unknown tool: 'count_costs'"), await CallAsync(child, "count_costs"));

        // The tool runs in the front and calls the part, wherever it is, as the person asking.
        Assert.Equal((false, "Buy eggs"), await CallAsync(adult, "add_note", new() { ["text"] = "Buy eggs" }));
        Assert.Contains("Roast chicken", (await CallAsync(child, "search_foyer", new() { ["words"] = "chicken" })).Text);
        Assert.Contains("Home insurance", (await CallAsync(adult, "needs_a_look")).Text);
        Assert.DoesNotContain("Home insurance", (await CallAsync(child, "needs_a_look")).Text);

        // A part turned off takes its tools with it.
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsync("/v1/parts/alpha", new StringContent("{\"on\":false}", Encoding.UTF8, "application/json"), Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal((IEnumerable<string>)Ours.Append("count_costs").Order(), await NamesAsync(adult));
    }

    [Fact]
    public async Task Without_a_token_it_says_where_to_sign_in_and_a_page_session_is_not_enough()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var body = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json");
        var refused = await alex.PostAsync("/mcp", body, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("/.well-known/oauth-protected-resource/mcp", refused.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public void Everything_the_notifications_api_does_has_a_tool()
    {
        var covered = typeof(Foyer.Host.FoyerApp).Assembly.GetTypes().SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttribute<RpcAttribute>()?.Names ?? []).ToHashSet();
        Assert.Empty(Foyer.Contracts.Home.V1.NotificationsReflection.Descriptor.Services[0].Methods.Select(m => m.Name).Except(covered));
    }
}
