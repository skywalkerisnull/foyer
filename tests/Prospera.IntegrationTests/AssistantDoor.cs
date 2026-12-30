using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;

namespace Prospera.IntegrationTests;

/// <summary>
/// What a test needs to be an assistant of Foyer's: a token for one, and <see cref="Proof"/>, the front's word for a call straight to the API. The tools are asked at Foyer's own <c>/mcp</c>.
/// </summary>
internal static class AssistantDoor
{
    /// <summary>The scope that the mock provider gives an assistant's token for.</summary>
    public const string TokenScope = "assistant_read";

    /// <summary>What Foyer has to be told of the assistant the mock provider knows.</summary>
    public static readonly IReadOnlyDictionary<string, string> Settings = new Dictionary<string, string> { ["Auth:AssistantScope"] = "assistant", ["Auth:Assistants:helper"] = "Helper" };

    /// <summary>Every method of Prospera's: what stops an assistant at the unmarked ones must be Prospera itself.</summary>
    private static readonly string[] Everything =
    [
        .. typeof(Person).Assembly.GetTypes().Select(t => t.GetProperty("Descriptor", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null))
            .OfType<Google.Protobuf.Reflection.ServiceDescriptor>().Where(s => s.FullName.StartsWith("prospera.", StringComparison.Ordinal)).SelectMany(s => s.Methods).Select(m => m.Name),
    ];

    /// <summary>The front's word, made as <c>AssistantProof</c> makes it, that this token may be used for these methods, or for any. It lasts as long as a test may.</summary>
    public static string Proof(IServiceProvider services, string token, params string[] methods) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("foyer.assistant-call.v1").Protect(JsonSerializer.Serialize(new
        {
            Token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), Part = "prospera", Methods = methods.Length > 0 ? methods : Everything, Until = DateTimeOffset.UtcNow.AddMinutes(10),
        }));

    /// <summary>Everyone whose assistant this is says yes, in Foyer, to its looking and changing.</summary>
    /// <param name="assistant">With the assistant's token.</param>
    /// <param name="person">With the person's own.</param>
    public static async Task LetInAsync(HttpClient assistant, HttpClient person)
    {
        // Foyer knows someone once they have been there.
        using (var been = await person.GetAsync("/v1/assistants")) been.EnsureSuccessStatusCode();
        await AskAsync(assistant, "ask_for_access", """{"part":"prospera","change":true}""");
        await AnswerAsync(person);
    }

    /// <summary>What is waiting for their answer, and a yes to it.</summary>
    /// <returns>What they were told each would do.</returns>
    public static async Task<IReadOnlyList<string>> AnswerAsync(HttpClient person)
    {
        using var json = JsonDocument.Parse(await person.GetStringAsync("/v1/assistant-asks"));
        var says = new List<string>();
        foreach (var ask in json.RootElement.TryGetProperty("asks", out var asks) ? asks.EnumerateArray().ToList() : [])
        {
            says.Add(ask.TryGetProperty("says", out var words) ? words.GetString()! : "");
            using var yes = await person.PostAsync($"/v1/assistant-asks/{ask.GetProperty("id").GetString()}:answer", new StringContent("""{"yes":true,"lookOnly":false,"hours":1}""", Encoding.UTF8, "application/json"));
            yes.EnsureSuccessStatusCode();
        }

        return says;
    }

    /// <summary>One call of a tool at Foyer's server, as the bare request.</summary>
    public static async Task<string> AskAsync(HttpClient assistant, string tool, string arguments = "{}")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent($$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{ "name":"{{tool}}","arguments":{{arguments}} } }""", Encoding.UTF8, "application/json"),
            Headers = { Accept = { new("application/json"), new("text/event-stream") } },
        };
        using var answer = await assistant.SendAsync(request);
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadAsStringAsync();
    }

    /// <summary>Foyer's mock sign-in, which also knows an assistant of anyone's: the client id asked with is the person.</summary>
    public static byte[] ProviderWithAssistants(string config)
    {
        var root = JsonNode.Parse(config)!;
        root["tokenCallbacks"]![0]!["requestMappings"]!.AsArray().Insert(0, JsonNode.Parse($$"""
            { "requestParam": "scope", "match": "(?i).*\\b{{TokenScope}}\\b.*", "claims": { "aud": ["foyer-api"], "azp": "helper", "scp": "assistant", "roles": ["parent"], "sub": "${clientId}", "name": "${clientId}" } }
            """));
        return JsonSerializer.SerializeToUtf8Bytes(root);
    }
}
