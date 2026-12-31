using System.Security.Claims;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Module.Mcp;
using Feeding.Module.Web;
using Foyer;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module;

/// <summary>What Feeding gives Foyer's Lumen (Foyer's ADR-0011 and ADR-0022). Run in the front, so all of it goes through the API as whoever is asking. Off until an adult says who may receive these records.</summary>
public sealed partial class FeedingModule : ILumen
{
    string ILumen.LumenGuide => FeedingGuide.ForLumen;

    string ILumen.Sends => "In Feeding that's feeds, nappies, sleep, medicines and doses, measurements, solids and reactions, events, the plan, and the room's temperature, with their times and notes, and a child's date of birth, birth weight and the notes kept on them. Their name is swapped for something else first.";

    string ILumen.Note => $"Lumen offers guidance, not medical advice. Talk to your doctor or child health nurse about any worry. In an emergency phone {HouseSettings.EmergencyHere}.";

    IReadOnlyList<string> ILumen.Questions => ["Any patterns worth noting?", "How has sleep been?"];

    IReadOnlyList<LumenStarter> ILumen.Starters(IServiceProvider services, ClaimsPrincipal user)
    {
        var (settings, features) = (services.GetRequiredService<ISettings>(), services.GetRequiredService<IFeatures>());
        bool Food(Setting<bool> setting) => settings.Get(setting) && features.On(Switches.Solids);
        return
        [
            new("Summarise the last 24 hours.", "records.24h"), new("Any patterns worth noting?", "records.7d"),
            .. features.On(Switches.Sleep) ? (LumenStarter[])[new("How has sleep been?", "chart-sleep.7d")] : [],
            .. Food(FeedingSettings.LumenFoods) ? (LumenStarter[])[new("What new foods could we try?", "solids.30d")] : [],
            .. settings.Get(FeedingSettings.LumenEvents) && features.On(Switches.Events) && user.May(FeedingPolicies.Log) ? (LumenStarter[])[new("Log a milestone or first:")] : [],
            .. Food(FeedingSettings.LumenCatalog) && user.May(FeedingPolicies.Food) ? (LumenStarter[])[new("Add a meal or food:")] : [],
        ];
    }

    string? ILumen.GuideNow(ISettings settings) => FeedingGuide.LumenNow(settings);

    /// <summary>Only what's named: a tool added later isn't Lumen's until somebody has thought about it. Its own old conversations, whole files of records and the page of a child's details aren't.</summary>
    bool ILumen.MayUse(string tool, ISettings settings) => FeedingGuide.LumenLooks.Contains(tool) || FeedingGuide.LumenDrafts.TryGetValue(tool, out var setting) && settings.Get(setting);

    /// <summary>
    /// Nothing with a reaction to it, or anything it's part of or named for, is ever suggested, to any child it would be for. A person may still choose to, in the part itself. Drafts wait for a yes, and
    /// this is asked again then: a reaction may have been recorded since.
    /// </summary>
    async Task<string?> ILumen.RefuseAsync(IServiceProvider services, ClaimsPrincipal user, string tool, IReadOnlyDictionary<string, JsonElement> arguments, string? asks, CancellationToken ct)
    {
        if (tool == "log_event") return user.May(FeedingPolicies.Log) ? null : "They may not log things here.";
        if (!FeedingGuide.LumenDrafts.ContainsKey(tool)) return null;
        if (!user.May(FeedingPolicies.Food)) return "They may not change foods or the plan here.";
        // What it asks first is only ever about a reaction.
        if (asks is not null) return Reacted;
        if (arguments.TryGetValue("alsoFor", out var others) && others.ValueKind == JsonValueKind.Array && others.GetArrayLength() > 0) return "Plan for one child at a time.";
        var (api, zone) = (services.GetRequiredService<FeedingClient>(), services.GetRequiredService<Household>().Zone.Id);
        var (foods, meals) = (Ids("foodIds").Concat(Ids("madeFrom")).Concat(InMeal()).ToHashSet(), Ids("mealIds").ToHashSet());
        if (foods.Count + meals.Count == 0) return null;
        // A food is every child's, so it's looked at for each of them, whoever the plan is for.
        foreach (var child in await api.BabiesAsync())
        {
            using var whose = api.Only(child);
            if ((await api.FoodsAsync(zone, ct)).Any(f => foods.Contains(f.Id) && (f.State == FoodState.Reacted || f.NamedReacted || f.WithinReacted))) return Reacted;
            if (meals.Count > 0 && (await api.MealsAsync(ct)).Any(m => meals.Contains(m.Id) && (m.Reacted || m.NamedReacted || m.WithinReacted))) return Reacted;
        }

        return null;

        IEnumerable<int> Ids(string name) => arguments.TryGetValue(name, out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().Where(i => i.TryGetInt32(out _)).Select(i => i.GetInt32()) : [];
        IEnumerable<int> InMeal() => arguments.TryGetValue("foods", out var all) && all.ValueKind == JsonValueKind.Array
            ? all.EnumerateArray().SelectMany(f => f.EnumerateObject().Where(p => p.Name.Equals("foodId", StringComparison.OrdinalIgnoreCase) && p.Value.TryGetInt32(out _)).Select(p => p.Value.GetInt32())) : [];
    }

    private const string Reacted = "There's a reaction on record to something in it. That's never suggested. Leave it out, and say why.";

    /// <summary>Every name a child here is or was called, put away and deleted ones too: a note may have any of them.</summary>
    async Task<Hidden?> ILumen.HidingAsync(IServiceProvider services, CancellationToken ct) =>
        new("child", [.. (await services.GetRequiredService<FeedingClient>().BabiesWithDeletedAsync(ct)).Select(b => b.Name.Trim()).Where(n => n.Length > 0)]);

    async Task<LumenSeen?> ILumen.SeenAsync(IServiceProvider services, string about, CancellationToken ct)
    {
        if (LumenAbout.Read(about) is not { } asked) return null;
        var api = services.GetRequiredService<FeedingClient>();
        var all = await api.BabiesAsync();
        // Never a guess at whose: with several, the address says.
        var whose = asked.Baby is { } id ? all.FirstOrDefault(b => b.Id == id) : all.Count == 1 ? all[0] : all.Where(b => !b.PutAway).Take(2).ToList() is [var one] ? one : null;
        if (whose is null) return null;
        using (api.Only(whose))
        {
            if (asked.Talk is { } talk) return await BeforeAsync(api, talk, services.GetRequiredService<Household>().Zone.Id, ct);
            var seen = await api.LumenPreviewAsync(asked.Subject, services.GetRequiredService<Household>().Zone.Id, ct);
            var range = seen.Range.StartsWith("Timeline · ", StringComparison.Ordinal) ? seen.Range["Timeline · ".Length..] : seen.Range;
            return new(all.Count > 1 ? $"{asked.Label} of {Words.Name(all, whose)}" : asked.Label, range, asked.Question(range), [.. seen.Totals.Select(t => (t.Name, t.Amount))], seen.Lines,
                [.. seen.Notes, .. seen.More > 0 ? [$"The totals are of everything. The lines are the latest {seen.Lines.Count} of {seen.Lines.Count + seen.More}."] : Array.Empty<string>()]);
        }
    }

    /// <summary>What was said in one of the old conversations, to go on from. Its answers may have named foods since reacted to, so what's never suggested goes too.</summary>
    private static async Task<LumenSeen?> BeforeAsync(FeedingClient api, int talk, string zone, CancellationToken ct)
    {
        var old = await api.ConversationAsync(talk, zone, ct);
        var notes = (await api.LumenPreviewAsync(new() { Label = "Solids", Chart = "solids" }, zone, ct)).Notes;
        var lines = old.Messages.SelectMany(m => m.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).SelectMany(l => l.Chunk(180)).Select((l, i) => $"{(i > 0 ? "" : m.Question ? "Asked: " : "Lumen: ")}{new string(l)}")).ToList();
        // The end of it is what's gone on from.
        return new("an earlier conversation", old.Summary.Title, "", [("messages", old.Messages.Count)], [.. lines.TakeLast(80)], [.. notes, .. lines.Count > 80 ? ["Only the end of it is here."] : Array.Empty<string>()]);
    }
}
