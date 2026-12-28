using System.ComponentModel;
using Foyer.Host.Home;
using Google.Protobuf;
using ModelContextProtocol.Server;

namespace Foyer.Host.Assistants;

/// <summary>What spans the parts.</summary>
[McpServerToolType]
internal sealed class HomeTools(HomeClient api)
{
    [Rpc("Search")]
    [McpServerTool(Name = "search_foyer", Title = "Search everything", ReadOnly = true, OpenWorld = false)]
    [Description("Looks in every part this person can open and says what was found, in which part, and its page. A part that isn't answering just now is named.")]
    public async Task<string> Search([Description("What to look for, in a word or two.")] string words, CancellationToken ct) => Json.Of(await api.SearchAsync(words, ct));

    [Rpc("ListAttention")]
    [McpServerTool(Name = "needs_a_look", Title = "Needs a look", ReadOnly = true, OpenWorld = false)]
    [Description("What's waiting for this person across the parts: something due, something to decide. Each leaves the list when it's done. Those under 'cleared' they took off their own list without doing them: don't bring them up unless asked.")]
    public async Task<string> Attention(CancellationToken ct) => Json.Of(await api.AttentionAsync(ct));
}

/// <summary>Tool answers: the API's own messages in proto JSON, so an assistant reads the names the proto documents.</summary>
internal static class Json
{
    public static string Of(IMessage message) => JsonFormatter.Default.Format(message);
}
