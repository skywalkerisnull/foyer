using System.Globalization;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Models.Chat;
using Feeding.Module.Auth;
using Feeding.Services.Lumen.Proposals;

namespace Feeding.Module.Api;

/// <summary>What Lumen would record, as rows to choose from.</summary>
internal sealed class Draft
{
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(1);

    public required string Title { get; init; }
    public required string Permission { get; init; }
    public required IReadOnlyList<LumenDraft.Types.Row> Rows { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Records the rows chosen.</summary>
    public required Func<LumenProposalService, Func<int, bool>, Task<ProposalCommitResult>> Commit { get; init; }

    public static bool IsOne(ChatMessage message) => message is { Role: ChatRole.Tool, ToolResultJson: { } json } && json.Contains(LumenProposalMarker.Property, StringComparison.Ordinal);

    public static bool IsStale(ChatMessage message, DateTime now) => now - message.CreatedAt > Fresh;

    /// <summary>Null for anything that isn't a draft after all.</summary>
    public static Draft? Read(ChatMessage message, TimeZoneInfo zone)
    {
        if (!IsOne(message)) return null;
        try
        {
            using var json = JsonDocument.Parse(message.ToolResultJson!);
            if (!json.RootElement.TryGetProperty(LumenProposalMarker.Property, out var kind) || !json.RootElement.TryGetProperty("payload", out var payload)) return null;
            return kind.GetString() switch
            {
                LumenProposalMarker.Event => One(Of<EventProposal>(payload), zone),
                LumenProposalMarker.Events => Several(Of<BulkEventProposal>(payload), zone),
                LumenProposalMarker.Catalog => Catalog(Of<CatalogProposal>(payload)),
                LumenProposalMarker.Plan => Plan(Of<PlanProposal>(payload)),
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static T Of<T>(JsonElement payload) => payload.Deserialize<T>(LumenProposalService.Json) ?? throw new JsonException();

    private static Draft One(EventProposal p, TimeZoneInfo zone) => new()
    {
        Title = "Log an event", Permission = FeedingPolicies.Log,
        Rows = [new() { Name = p.Title, About = About(p.Category, p.OccurredAtUtc, p.Notes, zone), Chosen = true, Warning = p.SameDayHints.Count == 0 ? "" : "Already that day: " + string.Join(", ", p.SameDayHints) }],
        Commit = (service, _) => service.CommitEventAsync(p),
    };

    private static Draft Several(BulkEventProposal p, TimeZoneInfo zone) => new()
    {
        Title = "Log events", Permission = FeedingPolicies.Log,
        Rows = [.. p.Events.Select(e => new LumenDraft.Types.Row { Name = e.Title, About = About(e.Category, e.OccurredAtUtc, e.Notes, zone), Chosen = e.Include, Warning = e.DuplicateOf is null ? "" : "Perhaps there already: " + e.DuplicateOf })],
        Commit = (service, chosen) => service.CommitEventsAsync(new([.. p.Events.Select((e, i) => e with { Include = chosen(i) })])),
    };

    private static Draft Catalog(CatalogProposal p) => new()
    {
        Title = string.IsNullOrWhiteSpace(p.MealName) ? "Add foods" : $"Add the meal {p.MealName}", Permission = FeedingPolicies.Food,
        Rows = [.. p.Ingredients.Select(i => new LumenDraft.Types.Row { Name = i.Name, About = i.IsNew ? New(i.Classifications) : "Already in your foods", Chosen = i.Include, Warning = i.Reacted ? "A reaction to this is on record. Ask your doctor before it's given again." : "" })],
        Notes = string.IsNullOrWhiteSpace(p.MealNotes) ? [] : [p.MealNotes],
        Commit = (service, chosen) => service.CommitCatalogAsync(p with { Ingredients = [.. p.Ingredients.Select((x, i) => x with { Include = chosen(i) })] }),
    };

    private static Draft Plan(PlanProposal p)
    {
        var clears = p.ClearSlots ?? [];
        var notes = new List<string>();
        if (p.ReplaceExisting) notes.Add("It replaces what's planned for the same meals.");
        if (p.LeftOut is { Count: > 0 } left) notes.Add($"Left out, as a reaction is on record: {string.Join(", ", left)}.");
        return new()
        {
            Title = "Change the solids plan", Permission = FeedingPolicies.Food, Notes = notes,
            Rows =
            [
                .. p.Entries.Select(e => new LumenDraft.Types.Row { Name = e.ItemName, About = At(e.Date, e.Meal) + (e.ItemType == "new" ? ". " + New(e.Classifications ?? []) : ""), Chosen = true }),
                .. clears.Select(c => new LumenDraft.Types.Row { Name = "Clear what's planned", About = At(c.Date, c.Meal), Chosen = true }),
            ],
            Commit = (service, chosen) => service.CommitPlanAsync(p with
            {
                Entries = [.. p.Entries.Select((e, i) => e with { Include = chosen(i) })],
                ClearSlots = [.. clears.Select((c, i) => c with { Include = chosen(p.Entries.Count + i) })],
            }),
        };
    }

    private static string About(string category, DateTime at, string? notes, TimeZoneInfo zone) =>
        $"{category}, {LocalTimes.ToLocal(at, zone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}{(string.IsNullOrWhiteSpace(notes) ? "" : ". " + notes)}";

    private static string New(IReadOnlyList<ProposedTag> tags) => "New" + (tags.Count == 0 ? "" : ", in " + string.Join(", ", tags.Select(t => t.Name)));

    private static string At(string date, string meal) => $"{DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}, {meal.ToLowerInvariant()}";
}
