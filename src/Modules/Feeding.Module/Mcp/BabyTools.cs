using System.ComponentModel;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using ModelContextProtocol.Server;

namespace Feeding.Module.Mcp;

/// <summary>Who all of this is about.</summary>
[McpServerToolType, NoFeature("Who they are is always there.")]
internal sealed class BabyTools(FeedingClient api, Telling tell)
{
    [Rpc("GetBaby", "ListBabies")]
    [McpServerTool(Name = "get_baby", Title = "The baby's details", ReadOnly = true, OpenWorld = false)]
    [Description("The baby's name, date of birth, sex, weight and length at birth, and notes on allergies and conditions. What's missing hasn't been said.")]
    public async Task<string> Get([Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.GetAsync<Baby>("baby", 0, ct));
    }

    [Rpc("UpdateBaby", "GetBaby", "ListBabies")]
    [AsksFirst(Says = nameof(SaysChange))]
    [McpServerTool(Name = "change_baby", Title = "Change the baby's details", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes the baby's details. Only what's given changes. The formula guide and the growth curves go by the date of birth and the sex.")]
    public async Task<string> Change(string? name = null, [Description("YYYY-MM-DD.")] string? birthDate = null, BabySex? sex = null, double? birthWeightKg = null, double? birthLengthCm = null,
        [Description("Allergies, conditions and notes. Replaces all of them, so read them first; empty takes them away.")] string? notes = null, [Description(Telling.Child)] string? child = null,
        [Description("The colour their pages are washed with: blue, pink, green, plum, teal, olive, navy or slate. Two may have the same.")] string? colour = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await tell.ChangeAsync<Baby>("baby", 0, b => Coloured(Fill(b, name, birthDate, sex, birthWeightKg, birthLengthCm, notes), colour), ct));
    }

    [Rpc("GetBaby", "ListBabies")]
    private async Task<string?> SaysChange(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child")));
        var was = await api.GetAsync<Baby>("baby", 0, ct);
        var now = Coloured(Fill(was.Clone(), Telling.HeldOr<string>(call, "name"), Telling.HeldOr<string>(call, "birthDate"), Telling.HeldOr<BabySex?>(call, "sex"), Telling.HeldOr<double?>(call, "birthWeightKg"), Telling.HeldOr<double?>(call, "birthLengthCm"), Telling.HeldOr<string>(call, "notes")), Telling.HeldOr<string>(call, "colour"));
        var changes = Corrections.Lines(was).Zip(Corrections.Lines(now)).Where(l => l.First != l.Second).Select(l => $"{l.First.Item1}: {Telling.Quoted(l.Second.Item2)}. It was: {Telling.Quoted(l.First.Item2)}.").ToList();
        return changes.Count == 0 ? null : tell.Say("Change the baby's details. " + string.Join(" ", changes));
    }

    private static Baby Coloured(Baby baby, string? colour)
    {
        if (colour is { Length: > 0 }) baby.Colour = colour;
        return baby;
    }

    private const string ChildId = "From list_children.";

    [Rpc("ListBabies")]
    [McpServerTool(Name = "list_children", Title = "The children", ReadOnly = true, OpenWorld = false)]
    [Description("Every child there are records of. putAway means they're kept, but no longer shown.")]
    public async Task<string> List([Description("With what's been deleted.")] bool deleted = false, CancellationToken ct = default) => tell.List("children", deleted ? await api.BabiesWithDeletedAsync(ct) : await api.BabiesAsync());

    [Rpc("CreateBaby")]
    [AsksFirst(Says = nameof(SaysAdd))]
    [McpServerTool(Name = "add_child", Title = "Add a child", Destructive = false, OpenWorld = false)]
    [Description("Adds another child, with records of their own. With more than one, everything logged has to say whose it is.")]
    public async Task<string> Add(string name, [Description("YYYY-MM-DD.")] string? birthDate = null, BabySex? sex = null, [Description("A UUID; send the same one again if no answer came.")] string? clientId = null, CancellationToken ct = default) =>
        tell.Of(await api.AddAsync(new Baby { Name = name, BirthDate = birthDate ?? "", Sex = sex ?? BabySex.Unspecified, ClientId = clientId ?? Guid.NewGuid().ToString() }, ct));

    private static Task<string?> SaysAdd(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => Task.FromResult<string?>(
        $"Add another child, {AsksFirstAttribute.Named(Telling.Held<string>(call, "name"))}{(Telling.HeldOr<string>(call, "birthDate") is { Length: > 0 } born ? $", born {born}" : "")}. From then on everything logged says whose it is.");

    [Rpc("DeleteBaby")]
    [AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_child", Title = "Delete a child", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a child who has no records: one added by mistake. One with records can't be. restore_child brings them back.")]
    public async Task<string> Delete([Description(ChildId)] int id, CancellationToken ct)
    {
        await api.DeleteBabyAsync(id, ct);
        return "Deleted. restore_child brings them back.";
    }

    [Rpc("ListBabies")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var id = Telling.Held<int>(call, "id");
        return $"Delete the child {AsksFirstAttribute.Named(((await api.BabiesAsync()).FirstOrDefault(b => b.Id == id) ?? throw new ApiNotFoundException()).Name)}, who has no records.";
    }

    [Rpc("RestoreBaby")]
    [McpServerTool(Name = "restore_child", Title = "Restore a child", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back a child who was deleted.")]
    public async Task<string> Restore([Description("From list_children with deleted.")] int id, CancellationToken ct) => tell.Of(await api.RestoreBabyAsync(id, ct));

    private static Baby Fill(Baby b, string? name, string? birthDate, BabySex? sex, double? weight, double? length, string? notes)
    {
        (b.Name, b.BirthDate, b.Sex, b.Notes) = (name ?? b.Name, birthDate ?? b.BirthDate, sex ?? b.Sex, notes ?? b.Notes);
        if (weight is { } kg) b.BirthWeightKg = kg;
        if (length is { } cm) b.BirthLengthCm = cm;
        return b;
    }
}
