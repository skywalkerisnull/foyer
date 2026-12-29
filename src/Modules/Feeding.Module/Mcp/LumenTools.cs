using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Feeding.Module.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<LumenOver>))]
public enum LumenOver { LastDay, Week, Month, ThreeMonths, All, Today }

/// <summary>The household's own assistant for these records, which another may read and, if the person agrees, ask.</summary>
[McpServerToolType, NoFeature("Lumen has settings of its own.")]
internal sealed class LumenTools(FeedingClient api, Telling tell)
{
    private const string Id = "From list_lumen_conversations.";

    [Rpc("GetLumen")]
    [McpServerTool(Name = "get_lumen", Title = "Whether Lumen is on", ReadOnly = true, OpenWorld = false)]
    [Description("Whether Lumen, the family's own assistant for these records, can be asked. You can read the records yourself: ask it only when the person wants that.")]
    public async Task<string> Get(CancellationToken ct) => tell.Of(await api.LumenAsync(ct));

    [Rpc("GetLumenPreview")]
    [McpServerTool(Name = "preview_lumen", Title = "What Lumen is sent", ReadOnly = true, OpenWorld = false)]
    [Description("The records sent along with a question to Lumen.")]
    public async Task<string> Preview(LumenOver range = LumenOver.LastDay, CancellationToken ct = default) => tell.Of(await api.LumenPreviewAsync(new() { Range = (LumenRange)range }, tell.Zone, ct));

    [Rpc("ListConversations")]
    [McpServerTool(Name = "list_lumen_conversations", Title = "Conversations with Lumen", ReadOnly = true, OpenWorld = false)]
    [Description("What the family has asked Lumen, the latest first.")]
    public async Task<string> List([Description("Only those with these words in them.")] string? words = null, CancellationToken ct = default) => tell.Of(await api.ConversationsAsync(words ?? "", ct));

    [Rpc("GetConversation")]
    [McpServerTool(Name = "get_lumen_conversation", Title = "One conversation with Lumen", ReadOnly = true, OpenWorld = false)]
    [Description("What was asked and answered. While there's \"answering\", get it again in a few seconds.")]
    public async Task<string> One([Description(Id)] int id, CancellationToken ct) => Told(await api.ConversationAsync(id, tell.Zone, ct));

    [Rpc("Ask")]
    [AsksFirst(Says = nameof(SaysAsk))]
    [McpServerTool(Name = "ask_lumen", Title = "Ask Lumen", Destructive = false, OpenWorld = true)]
    [Description("Asks Lumen, which sends some of the records to its language model's provider, so the person is asked first. The answer takes up to a few minutes: get_lumen_conversation has it.")]
    public async Task<string> Ask(string question, [Description("To go on with one: " + Id)] int? conversationId = null, LumenOver range = LumenOver.LastDay, [Description(Telling.Once)] string? clientId = null, CancellationToken ct = default) =>
        Told(await api.AskAsync(new() { Text = question, ConversationId = conversationId ?? 0, Subject = new() { Range = (LumenRange)range }, TimeZone = tell.Zone, ClientId = Telling.IdOr(clientId) }, ct));

    private static Task<string?> SaysAsk(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => Task.FromResult<string?>($"Ask Lumen {Telling.Quoted(Telling.Held<string>(call, "question"))}.");

    [Rpc("PinConversation")]
    [McpServerTool(Name = "pin_lumen_conversation", Title = "Pin a conversation", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Keeps a conversation with Lumen at the top of the list, or takes the pin away.")]
    public async Task<string> Pin([Description(Id)] int id, bool pinned, CancellationToken ct)
    {
        await api.PinAsync(id, pinned, ct);
        return pinned ? "Pinned." : "Not pinned any more.";
    }

    [Rpc("DeleteConversation")]
    [McpServerTool(Name = "delete_lumen_conversation", Title = "Delete a conversation", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a conversation with Lumen. restore_lumen_conversation brings it back.")]
    public async Task<string> Delete([Description(Id)] int id, CancellationToken ct)
    {
        await api.DeleteAsync("lumen", id, ct);
        return "Deleted. restore_lumen_conversation brings it back.";
    }

    [Rpc("RestoreConversation")]
    [McpServerTool(Name = "restore_lumen_conversation", Title = "Restore a conversation", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back a conversation with Lumen that was deleted.")]
    public async Task<string> Restore(int id, CancellationToken ct)
    {
        await api.RestoreAsync("lumen", id, ct);
        return "Restored.";
    }

    [Rpc("ConfirmDraft")]
    [AsksFirst(Says = nameof(SaysConfirm))]
    [McpServerTool(Name = "confirm_lumen_draft", Title = "Save what Lumen drafted", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Saves the chosen rows of a draft in a conversation with Lumen. The person is asked first, with each row.")]
    public async Task<string> Confirm([Description(Id)] int conversationId, [Description("The draft's id, from get_lumen_conversation.")] int draftId, [Description("Which rows, counted from 0.")] int[] rows, CancellationToken ct) =>
        tell.Of(await api.ConfirmAsync(draftId, rows, tell.Zone, ct));

    [Rpc("GetConversation")]
    private async Task<string?> SaysConfirm(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var (id, rows) = (Telling.Held<int>(call, "draftId"), Telling.Held<int[]>(call, "rows"));
        var draft = (await api.ConversationAsync(Telling.Held<int>(call, "conversationId"), tell.Zone, ct)).Messages.Select(m => m.Draft).FirstOrDefault(d => d?.Id == id) ?? throw new McpException("There's no such draft in that conversation.");
        if (rows.Length == 0 || rows.Any(r => r < 0 || r >= draft.Rows.Count)) throw new McpException("Choose from the rows there are.");
        // Whole, as with anything it would write down: what's cut could be what matters.
        return $"{Telling.Quoted(draft.Title)}, as Lumen drafted it: {string.Join("; ", rows.Distinct().Order().Select(r => draft.Rows[r]).Select(r => Telling.Quoted($"{r.Name}. {r.About}{(r.Warning.Length > 0 ? ". " + r.Warning : "")}")))}. {string.Join(" ", draft.Notes.Select(Telling.Quoted))}".TrimEnd();
    }

    /// <summary>Without the HTML, which is for pages.</summary>
    private string Told(Conversation all)
    {
        foreach (var m in all.Messages) m.Html = "";
        if (all.Answering is { } answering) answering.Html = "";
        return tell.Of(all);
    }
}
