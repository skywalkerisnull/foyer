using System.Security.Claims;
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

    IReadOnlyList<LumenStarter> ILumen.Starters(ClaimsPrincipal user) => [new("Summarise the last 24 hours.", "records.24h"), new("Any patterns worth noting?", "records.7d"), new("How has sleep been?", "chart-sleep.7d")];

    /// <summary>Only what's named: a tool added later isn't Lumen's until somebody has thought about it. Its own old conversations, whole files of records and the page of a child's details aren't.</summary>
    bool ILumen.MayUse(string tool) => FeedingGuide.LumenLooks.Contains(tool);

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
            var seen = await api.LumenPreviewAsync(asked.Subject, services.GetRequiredService<Household>().Zone.Id, ct);
            var range = seen.Range.StartsWith("Timeline · ", StringComparison.Ordinal) ? seen.Range["Timeline · ".Length..] : seen.Range;
            return new(all.Count > 1 ? $"{asked.Label} of {Words.Name(all, whose)}" : asked.Label, range, asked.Question(range), [.. seen.Totals.Select(t => (t.Name, t.Amount))], seen.Lines,
                [.. seen.Notes, .. seen.More > 0 ? [$"The totals are of everything. The lines are the latest {seen.Lines.Count} of {seen.Lines.Count + seen.More}."] : Array.Empty<string>()]);
        }
    }
}
