using System.ComponentModel;
using System.Text.Json;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Web;
using ModelContextProtocol.Server;

namespace Mise.Server.Mcp;

/// <summary>Notes for the next time a recipe is cooked, and the changes that come of them.</summary>
[McpServerToolType]
internal sealed class RecipeNoteTools(MiseApiClient api)
{
    [Rpc("ListRecipeNotes")]
    [McpServerTool(Name = "list_recipe_notes", Title = "A recipe's notes", ReadOnly = true, OpenWorld = false)]
    [Description("What people wrote about a recipe for next time, newest first, with the changes suggested for it (waiting) and those made lately (made). Look here before cooking it again or changing it.")]
    public async Task<string> List([Description("From search_recipes.")] string recipeId, CancellationToken ct) => McpJson.Of(await api.ListRecipeNotesAsync(recipeId, ct));

    [Rpc("AddRecipeNote")]
    [McpServerTool(Name = "add_recipe_note", Title = "Leave a note on a recipe", Destructive = false, OpenWorld = false)]
    [Description("Keeps something to remember next time with a recipe, like too salty. The recipe itself doesn't change. Everyone at home can read it.")]
    public async Task<string> Add([Description("From search_recipes.")] string recipeId, [Description("In the person's own words, up to 500 characters.")] string text, [Description("The cook it's about, from list_cooking.")] string? cookId = null, CancellationToken ct = default) =>
        McpJson.Of(await api.AddRecipeNoteAsync(recipeId, text, cookId, ct));

    [Rpc("ClearRecipeNote", "ListRecipeNotes")]
    [AsksFirst(Says = nameof(SaysClear))]
    [McpServerTool(Name = "clear_recipe_note", Title = "Clear a recipe's note", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes one note for good. Somebody else's needs the recipes permission.")]
    public async Task<string> Clear([Description("The recipe it's on.")] string recipeId, [Description("From list_recipe_notes.")] string noteId, CancellationToken ct)
    {
        if ((await api.ListRecipeNotesAsync(recipeId, ct)).Notes.All(n => n.Id != noteId)) return "It isn't one of that recipe's notes, or was already gone.";
        await api.ClearRecipeNoteAsync(noteId, ct);
        return "Cleared.";
    }

    [Rpc("GetRecipeChanges")]
    [McpServerTool(Name = "get_recipe_changes", Title = "Changes to a recipe", ReadOnly = true, OpenWorld = false)]
    [Description("One set of changes to a recipe, before and after, suggested or made.")]
    public async Task<string> Get([Description("From list_recipe_notes.")] string changesId, CancellationToken ct) => McpJson.Of(await api.GetRecipeChangesAsync(changesId, ct));

    [Rpc("ApplyRecipeChanges", "DropRecipeChanges")]
    [AsksFirst(Says = nameof(SaysAnswer))]
    [McpServerTool(Name = "answer_recipe_changes", Title = "Make a recipe's suggested changes", Destructive = true, OpenWorld = false)]
    [Description("Makes those of the suggested changes the person chose, by number, and lets the rest go. With no numbers all are let go. Show them first. put_back_recipe_changes undoes it.")]
    public async Task<string> Answer([Description("From list_recipe_notes.")] string changesId, [Description("Which to make. Empty for none.")] int[] numbers, CancellationToken ct)
    {
        if (numbers.Length > 0) return McpJson.Of(await api.ApplyRecipeChangesAsync(changesId, numbers, ct));
        await api.DropRecipeChangesAsync(changesId, ct);
        return "Let go. The recipe is as it was.";
    }

    [Rpc("PutBackRecipeChanges")]
    [McpServerTool(Name = "put_back_recipe_changes", Title = "Put a recipe's changes back", Destructive = false, OpenWorld = false)]
    [Description("Puts changes that were made back as they were, with the notes they came from. A line edited since is left alone.")]
    public async Task<string> PutBack([Description("From list_recipe_notes.")] string changesId, CancellationToken ct) => McpJson.Of(await api.PutBackRecipeChangesAsync(changesId, ct));

    [Rpc("ListRecipeNotes")]
    private async Task<string> SaysClear(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var notes = (await api.ListRecipeNotesAsync(Text(call, "recipeId"), ct)).Notes;
        return $"Clear the note {AsksFirstAttribute.Named(McpJson.Held(call, "noteId", notes, n => n.Id).Text)} for good.";
    }

    /// <summary>Letting them all go changes nothing in the recipe, so that needn't ask.</summary>
    [Rpc("GetRecipeChanges")]
    private async Task<string?> SaysAnswer(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var numbers = call.TryGetValue("numbers", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(n => n.TryGetInt32(out _)).Select(n => n.GetInt32()).ToHashSet() : [];
        if (numbers.Count == 0) return null;
        var it = await api.GetRecipeChangesAsync(Text(call, "changesId"), ct);
        var chosen = it.Changes.Where(c => numbers.Contains(c.Number)).Select(c => c.After.Length == 0 ? $"take out {AsksFirstAttribute.Named(c.Before)}"
            : c.AfterMinutes > 0 && c.Before == c.After ? $"step {c.Line} from {c.BeforeMinutes} to {c.AfterMinutes} minutes" : $"{(c.Kind == RecipeChangeKind.Step ? $"step {c.Line} to" : c.Before.Length == 0 ? "add" : $"{AsksFirstAttribute.Named(c.Before)} to")} {AsksFirstAttribute.Named(c.After.Replace('\n', ' '))}");
        return $"Change the recipe {AsksFirstAttribute.Named(it.RecipeTitle)}: {string.Join("; ", chosen)}. It can be put back.";
    }

    private static string Text(IReadOnlyDictionary<string, JsonElement> call, string name) => call.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) ? id.ToString() : throw new ModelContextProtocol.McpException($"Not found: check {name}.");
}
