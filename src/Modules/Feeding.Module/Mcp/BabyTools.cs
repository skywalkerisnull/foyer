using System.ComponentModel;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using ModelContextProtocol.Server;

namespace Feeding.Module.Mcp;

/// <summary>Who all of this is about.</summary>
[McpServerToolType]
internal sealed class BabyTools(FeedingClient api, Telling tell)
{
    [Rpc("GetBaby")]
    [McpServerTool(Name = "get_baby", Title = "The baby's details", ReadOnly = true, OpenWorld = false)]
    [Description("The baby's name, date of birth, sex, weight and length at birth, and notes on allergies and conditions. What's missing hasn't been said.")]
    public async Task<string> Get(CancellationToken ct) => tell.Of(await api.GetAsync<Baby>("baby", 0, ct));

    [Rpc("UpdateBaby", "GetBaby")]
    [AsksFirst(Says = nameof(SaysChange))]
    [McpServerTool(Name = "change_baby", Title = "Change the baby's details", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes the baby's details. Only what's given changes. The formula guide and the growth curves go by the date of birth and the sex.")]
    public async Task<string> Change(string? name = null, [Description("YYYY-MM-DD.")] string? birthDate = null, BabySex? sex = null, double? birthWeightKg = null, double? birthLengthCm = null,
        [Description("Allergies, conditions and notes. Replaces all of them, so read them first; empty takes them away.")] string? notes = null, CancellationToken ct = default) =>
        tell.Of(await tell.ChangeAsync<Baby>("baby", 0, b => Fill(b, name, birthDate, sex, birthWeightKg, birthLengthCm, notes), ct));

    [Rpc("GetBaby")]
    private async Task<string?> SaysChange(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var was = await api.GetAsync<Baby>("baby", 0, ct);
        var now = Fill(was.Clone(), Telling.HeldOr<string>(call, "name"), Telling.HeldOr<string>(call, "birthDate"), Telling.HeldOr<BabySex?>(call, "sex"), Telling.HeldOr<double?>(call, "birthWeightKg"), Telling.HeldOr<double?>(call, "birthLengthCm"), Telling.HeldOr<string>(call, "notes"));
        var changes = Corrections.Lines(was).Zip(Corrections.Lines(now)).Where(l => l.First != l.Second).Select(l => $"{l.First.Item1}: {Telling.Quoted(l.Second.Item2)}. It was: {Telling.Quoted(l.First.Item2)}.").ToList();
        return changes.Count == 0 ? null : "Change the baby's details. " + string.Join(" ", changes);
    }

    private static Baby Fill(Baby b, string? name, string? birthDate, BabySex? sex, double? weight, double? length, string? notes)
    {
        (b.Name, b.BirthDate, b.Sex, b.Notes) = (name ?? b.Name, birthDate ?? b.BirthDate, sex ?? b.Sex, notes ?? b.Notes);
        if (weight is { } kg) b.BirthWeightKg = kg;
        if (length is { } cm) b.BirthLengthCm = cm;
        return b;
    }
}
