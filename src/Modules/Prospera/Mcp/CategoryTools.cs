using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Web;

namespace Prospera.Server.Mcp;

/// <summary>The members say their names: a parameter is read by the server's own converter, which goes before one on the type.</summary>
internal enum MoneyKind
{
    [JsonStringEnumMemberName("spending")] Spending,
    [JsonStringEnumMemberName("income")] Income,
}

internal sealed record CategoryList(IReadOnlyList<CategoryNamed> Categories);
internal sealed record CategoryNamed(string Id, string Name, string Group, string Kind);
internal sealed record RuleAdded(string Category, string Group, string WorksOn);

/// <summary>
/// The categories, and all that an assistant may change (Prospera's ADR-0006): it adds and renames categories, and adds rules. What is refused, and how long a text may be, is the API's to
/// say, as for the pages.
/// </summary>
[McpServerToolType]
internal sealed class CategoryTools(ProsperaApiClient api, AssistantGate gate, AssistantNote note, RuleQuestion question, IHttpContextAccessor accessor)
{
    [Rpc("ListCategories", "RecordAssistantCall")]
    [McpServerTool(Name = "list_categories", Title = "Categories", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The categories that payments are sorted into, with their ids, groups, and whether each is for spending or income. Archived ones are left out.")]
    public Task<Answer<CategoryList>> CategoriesAsync(RequestContext<CallToolRequestParams> call, CancellationToken ct) => gate.RunAsync<CategoryList>(call, async () =>
    {
        var categories = await api.ListCategoriesAsync(ct: ct);
        note.Rows = categories.Count;
        return new([.. categories.Select(Of)]);
    });

    [Rpc("CreateCategory", "RecordAssistantCall")]
    [McpServerTool(Name = "add_category", Title = "Add a category", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Adds a category. Call list_categories first, and use a group that is there if one fits. Only when the person asked for it.")]
    public Task<Answer<CategoryNamed>> AddCategoryAsync(RequestContext<CallToolRequestParams> call,
        [Description("What it is called, at most 60 characters.")] string name, [Description("The group it is shown in, at most 60 characters. A new name makes a new group.")] string group,
        [Description("Whether it is for spending or income.")] MoneyKind kind, CancellationToken ct) => gate.RunAsync<CategoryNamed>(call, async () =>
    {
        // The server's converter takes numbers too.
        if (!Enum.IsDefined(kind)) throw new ArgumentException("Not a kind.", nameof(kind));
        var added = await api.CreateCategoryAsync(new() { Name = name, Group = group, Kind = kind == MoneyKind.Income ? CategoryKind.Income : CategoryKind.Spending }, ct);
        note.Rows = 1;
        return Of(added);
    });

    [Rpc("ListCategories", "UpdateCategory", "RecordAssistantCall")]
    [McpServerTool(Name = "change_category", Title = "Rename or move a category", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Renames a category, moves it to another group, or both. What is left out stays as it is. Payments in it stay in it. Only when the person asked for it.")]
    public Task<Answer<CategoryNamed>> ChangeCategoryAsync(RequestContext<CallToolRequestParams> call,
        [Description("The category's id from list_categories.")] string category, [Description("Its new name, at most 60 characters. Leave out to keep it.")] string name = "",
        [Description("The group to move it to, at most 60 characters. Leave out to keep it.")] string group = "", CancellationToken ct = default) => gate.RunAsync<CategoryNamed>(call, async () =>
    {
        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(group)) throw new AssistantRefusal("Give a new name, a group, or both.");
        var now = await FindAsync(Said.ReadId("category", category), ct);
        var changed = await api.UpdateCategoryAsync(new()
        {
            Id = now.Id, Version = now.Version, Kind = now.Kind, Name = string.IsNullOrWhiteSpace(name) ? now.Name : name, Group = string.IsNullOrWhiteSpace(group) ? now.Group : group,
        }, ct);
        note.Rows = 1;
        return Of(changed);
    });

    [AsksFirst(Says = nameof(SaysAddRuleAsync))]
    [Rpc("ListCategories", "CreateRule", "RecordAssistantCall")]
    [McpServerTool(Name = "add_rule", Title = "Add a rule", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Adds a rule: new payments with this text in their description get this category, unless an earlier rule fits them. Payments that are already here stay as they are. "
        + "The person is asked each time, and told how many payments already have the text; you aren't. Only when the person asked for it.")]
    public Task<Answer<RuleAdded>> AddRuleAsync(RequestContext<CallToolRequestParams> call,
        [Description("The text to look for, at most 200 characters: usually the name of a shop or company as the bank writes it. Upper and lower case are the same.")] string text,
        [Description("The id from list_categories of the category it gives.")] string category, CancellationToken ct) => gate.RunAsync<RuleAdded>(call, async () =>
    {
        var into = await FindAsync(Said.ReadId("category", category), ct);
        await api.CreateRuleAsync(new() { Text = text, CategoryId = into.Id }, ct);
        note.Rows = 1;
        return new(Said.Name(into.Name), Said.Name(into.Group), "new payments only");
    });

    private const string Stays = "Adding the rule changes none. Running the rules later could sort one with no category, but never replaces a category somebody chose.";

    /// <summary>What the person is asked before a rule is added. Only they are told how many payments match: an assistant that could ask could guess at descriptions, a letter at a time.</summary>
    [Rpc("ListCategories", "CountRuleMatches", "RecordAssistantCall")]
    internal Task<string?> SaysAddRuleAsync(IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken ct) => gate.AskAsync("add_rule", async () =>
    {
        var text = Word("text");
        var into = await FindAsync(Guid.TryParse(Word("category"), out var id) ? id.ToString() : "", ct);
        var token = await AccessTokenHandler.TokenAsync(accessor.HttpContext!) ?? throw new ApiUnauthorizedException();
        var matches = await api.CountRuleMatchesAsync(text, question.Word(text, token), ct);
        return $"Add a rule: new payments with {AsksFirstAttribute.Named(text)} in their description go to {AsksFirstAttribute.Named(into.Name)} in {AsksFirstAttribute.Named(into.Group)}. "
            + matches switch
            {
                0 => "No payment already here matches.",
                1 => "1 payment already here matches. " + Stays,
                _ => $"{matches} payments already here match. " + Stays,
            };

        string Word(string name) => arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    });

    /// <summary>One that is there and isn't archived.</summary>
    private async Task<Category> FindAsync(string id, CancellationToken ct) =>
        (await api.ListCategoriesAsync(ct: ct)).FirstOrDefault(c => c.Id == id) ?? throw new ApiNotFoundException();

    private static CategoryNamed Of(Category c) => new(c.Id, Said.Name(c.Name), Said.Name(c.Group), Said.Words(c.Kind));
}
