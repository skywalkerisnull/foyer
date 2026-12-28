using System.ComponentModel;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using MedicineNames = Feeding.Services.MedicineNames;

namespace Feeding.Module.Mcp;

/// <summary>Which medicines there are and how often they may be given. A wrong limit could harm, so each one is the person's to approve.</summary>
[McpServerToolType, NeedsFeature(Switches.Medicines)]
internal sealed class MedicineTools(FeedingClient api, Telling tell)
{
    private const string Hours = "The least time between doses, from the label, a pharmacist or a doctor. Never your own figure.";
    private const string Most = "The most doses in any periodHours. 0 for no such limit.";

    [Rpc("ListMedicines", "ListBabies")]
    [McpServerTool(Name = "list_medicines", Title = "Medicines", ReadOnly = true, OpenWorld = false)]
    [Description("Every medicine, how often it may be given, and whether another dose may be given now: status.state, and status.nextDoseTime when it's too soon. forBaby.limits are the ones that count for this child, who may have some of their own. With forBaby.said false nobody has said they have it: never offer it.")]
    public async Task<string> List([Description("With what's been deleted.")] bool deleted = false, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.Medicines));
        return tell.List("medicines", deleted ? await api.MedicinesWithDeletedAsync(ct) : await api.MedicinesAsync(ct));
    }

    [Rpc("CreateMedicine", "ListBabies")]
    [AsksFirst(Says = nameof(SaysAdd))]
    [McpServerTool(Name = "add_medicine", Title = "Add a medicine", Destructive = false, OpenWorld = false)]
    [Description("Adds a medicine to every child's list, with the limits the person gives, and says this child has it. Doses are counted by its name: two brands of the same drug aren't known to be the same, so look at list_medicines first and use one name for both. When it's there already, change_medicine with active true says this child has it too.")]
    public async Task<string> Add(string name, [Description(Hours)] int hoursBetween, [Description(Most)] int? maxDoses = null, int? periodHours = null, [Description("The same for every child.")] string? notes = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.Medicines));
        return tell.Of(await api.AddAsync(Fill(new() { Active = true }, name, hoursBetween, maxDoses, periodHours, notes, null), ct));
    }

    [Rpc("ListMedicines", "ListBabies")]
    private async Task<string?> SaysAdd(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var baby = await tell.ChildAsync(Telling.HeldOr<string>(call, "child"), Switches.Medicines);
        using var whose = tell.Only(baby);
        var medicine = Filled(new() { Active = true }, call);
        var says = tell.Say($"Add the medicine {AsksFirstAttribute.Named(medicine.Name)}. {All(medicine)}");
        if (baby is null) return says;
        // It's likely another child's, and then it's not a new one.
        if ((await api.MedicinesAsync(ct)).FirstOrDefault(m => MedicineNames.Key(m.Name) == MedicineNames.Key(medicine.Name)) is { } same)
            throw new McpException($"{AsksFirstAttribute.Named(same.Name)} is in the household's list already (id {same.Id}). {(same.ForBaby.Said ? "change_medicine changes it." : $"Nobody has said {await NameAsync(baby)} has it: if they do, say so with change_medicine with active true.")}");
        return $"{says} Its name, limits and notes are for every child, and only {await NameAsync(baby)} is said to have it.";
    }

    private const string Usual = "The same for every child. ";
    private const string OwnHours = "For this child alone, where the person says a doctor gave them a limit of their own: the least time between doses. Never your own figure. 0 takes it away, and the usual counts again.";
    private const string OwnMost = "For this child alone, the same way: the most doses in any ownPeriodHours. Never fill in the other one yourself: ask. 0 takes both away.";

    [Rpc("GetMedicine", "UpdateMedicine", "ListBabies")]
    [AsksFirst(Says = nameof(SaysChange))]
    [McpServerTool(Name = "change_medicine", Title = "Change a medicine", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a medicine. Only what's given changes. Its name, usual limits and notes are the same for every child. Whether it's given, and what starts with own, are one child's: say whose in child. If a limit is only for one child, use own, and never change the usual one.")]
    public async Task<string> Change([Description("From list_medicines."), IdOf("medicine")] int id, [Description("The same for every child.")] string? name = null, [Description(Usual + Hours)] int? hoursBetween = null, [Description(Usual + Most)] int? maxDoses = null, [Description("The same for every child.")] int? periodHours = null,
        [Description(Usual + "Leave out to keep them; empty takes them away.")] string? notes = null, [Description("Whether this child is given it. No other child's changes.")] bool? active = null,
        [Description(OwnHours)] int? ownHoursBetween = null, [Description(OwnMost)] int? ownMaxDoses = null, [Description("Goes with ownMaxDoses.")] int? ownPeriodHours = null, [Description("Notes for this child alone. Leave out to keep them; empty takes them away.")] string? ownNotes = null,
        [Description("Whose, by name or by id from list_children. Needed for active and what starts with own when there's more than one.")] string? child = null, CancellationToken ct = default)
    {
        var own = new Own(active, ownHoursBetween, ownMaxDoses, ownPeriodHours, ownNotes);
        using var whose = tell.Only(await WhoseAsync(child, own, name ?? notes ?? (object?)hoursBetween ?? maxDoses ?? periodHours));
        return tell.Of(await tell.ChangeAsync<Medicine>("medicine", id, m => Fill(Fill(m, name, hoursBetween, maxDoses, periodHours, notes, active), own), ct));
    }

    /// <summary>What's one child's of a medicine, as it was asked for: null for what stays.</summary>
    private sealed record Own(bool? Active, int? Hours, int? Most, int? Period, string? Notes)
    {
        public static readonly Own Nothing = new(null, null, null, null, null);
        public static Own Held(IReadOnlyDictionary<string, JsonElement> call) => new(Telling.HeldOr<bool?>(call, "active"), Telling.HeldOr<int?>(call, "ownHoursBetween"), Telling.HeldOr<int?>(call, "ownMaxDoses"), Telling.HeldOr<int?>(call, "ownPeriodHours"), Telling.HeldOr<string>(call, "ownNotes"));
    }

    /// <summary>The child who's named, who has to be unless all that changes is every child's.</summary>
    private Task<Baby?> WhoseAsync(string? child, Own own, object? shared) => string.IsNullOrWhiteSpace(child) && own == Own.Nothing && shared is not null ? tell.AnyoneAsync(Switches.Medicines) : tell.ChildAsync(child, Switches.Medicines);

    [Rpc("GetMedicine", "ListBabies")]
    private async Task<string?> SaysChange(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var own = Own.Held(call);
        var baby = await WhoseAsync(Telling.HeldOr<string>(call, "child"), own, ((string[])["name", "hoursBetween", "maxDoses", "periodHours", "notes"]).FirstOrDefault(n => call.TryGetValue(n, out var v) && v.ValueKind != JsonValueKind.Null));
        using var whose = tell.Only(baby);
        var was = await api.GetAsync<Medicine>("medicine", Telling.Held<int>(call, "id"), ct);
        var now = Fill(Filled(was.Clone(), call), own);
        var (limits, notes) = (Words.Own(was.ForBaby) != Words.Own(now.ForBaby), was.ForBaby.Notes != now.ForBaby.Notes);
        if ((limits || notes) && !was.ForBaby.Said && own.Active is null) throw new McpException($"Nobody has said {await NameAsync(baby)} has {AsksFirstAttribute.Named(was.Name)}. Ask the person, and say active as well: true if they're given it.");
        string[] everyones =
        [
            was.Name == now.Name ? "" : $"Call it {AsksFirstAttribute.Named(now.Name)}.",
            Words.Rules(was) == Words.Rules(now) ? "" : $"{Words.Rules(now)}. It was: {Words.Rules(was)}.{(baby is null ? "" : " Limits a child has of their own stay.")}",
        ];
        // Where an amount is kept.
        var noted = was.Notes == now.Notes ? "" : $"{Noted(now)} {(was.Notes.Length == 0 ? "It had none." : $"They were: {Telling.Quoted(was.Notes)}.")}";
        string[] theirs =
        [
            was.Active == now.Active ? (limits || notes) && !was.ForBaby.Said ? "They have it, but it isn't given now." : "" : !now.Active ? "No longer given." : was.ForBaby.Said ? "Give it again." : $"They have it, and may be given it by these limits: {Counts(now)}.",
            !limits ? "" : $"{(Words.Own(now.ForBaby) is { Length: > 0 } set ? $"Limits of their own: {set}." : "No limits of their own.")} {(Words.Own(was.ForBaby) is { Length: > 0 } had ? $"They were: {had}." : "They had none.")} What counts for them: {Counts(now)}. It was: {Counts(was)}.",
            !notes ? "" : $"{(now.ForBaby.Notes.Length == 0 ? "No notes of their own." : $"Notes of their own: {Telling.Quoted(now.ForBaby.Notes)}.")} {(was.ForBaby.Notes.Length == 0 ? "They had none." : $"They were: {Telling.Quoted(was.ForBaby.Notes)}.")}",
        ];
        var change = $"Change the medicine {AsksFirstAttribute.Named(was.Name)}.";
        // With one child it's all one question, in the order it always was.
        if (baby is null) return Joined([.. everyones, theirs[0], noted, .. theirs[1..]]) is { Length: > 0 } all ? $"{change} {all}" : null;
        return (Joined([.. everyones, noted]), Joined(theirs)) switch
        {
            ("", "") => null,
            ("", var one) => tell.Say($"{change} {one}"),
            (var shared, "") => tell.SayAll($"{change} {shared}"),
            var (shared, one) => $"{tell.SayAll($"{change} {shared}")} {tell.Say(one)}",
        };

        static string Joined(IEnumerable<string> said) => string.Join(" ", said.Where(s => s.Length > 0));
    }

    private async Task<string> NameAsync(Baby? baby) => baby is null ? "this child" : AsksFirstAttribute.Named(Words.Name(await api.BabiesAsync(), baby));

    /// <summary>What counts for the child: their own limits, and the usual where they have none.</summary>
    private static string Counts(Medicine m)
    {
        var (own, limits) = (m.ForBaby, new MedicineLimits { IntervalHours = m.ForBaby.HasIntervalHours ? m.ForBaby.IntervalHours : m.IntervalHours });
        if (own.HasMaxDoses) (limits.MaxDoses, limits.PeriodHours) = (own.MaxDoses, own.PeriodHours);
        else if (m.HasMaxDoses) (limits.MaxDoses, limits.PeriodHours) = (m.MaxDoses, m.PeriodHours);
        return Words.Rules(limits);
    }

    private static string Noted(Medicine m) => m.Notes.Length == 0 ? "No notes." : $"Notes: {Telling.Quoted(m.Notes)}.";
    private static string All(Medicine m) => $"{Words.Rules(m)}. {Noted(m)}";

    private static Medicine Filled(Medicine m, IReadOnlyDictionary<string, JsonElement> call) => Fill(m, Telling.HeldOr<string>(call, "name"), Telling.HeldOr<int?>(call, "hoursBetween"),
        Telling.HeldOr<int?>(call, "maxDoses"), Telling.HeldOr<int?>(call, "periodHours"), Telling.HeldOr<string>(call, "notes"), Telling.HeldOr<bool?>(call, "active"));

    private static Medicine Fill(Medicine m, string? name, int? hoursBetween, int? maxDoses, int? periodHours, string? notes, bool? active)
    {
        (m.Name, m.IntervalHours, m.Notes, m.Active) = (name ?? m.Name, hoursBetween ?? m.IntervalHours, notes ?? m.Notes, active ?? m.Active);
        if (maxDoses is { } most) m.MaxDoses = most;
        if (periodHours is { } hours) m.PeriodHours = hours;
        if (maxDoses != 0) return m;
        m.ClearMaxDoses();
        m.ClearPeriodHours();
        return m;
    }

    private static Medicine Fill(Medicine m, Own own)
    {
        var theirs = m.ForBaby ??= new();
        theirs.Notes = own.Notes ?? theirs.Notes;
        if (own.Hours is { } apart) theirs.IntervalHours = apart;
        if (own.Hours == 0) theirs.ClearIntervalHours();
        if (own.Most is { } most) theirs.MaxDoses = most;
        if (own.Period is { } period) theirs.PeriodHours = period;
        if (own.Most == 0)
        {
            theirs.ClearMaxDoses();
            theirs.ClearPeriodHours();
        }

        // Neither is taken from the usual, which nobody said of them.
        return theirs.HasMaxDoses == theirs.HasPeriodHours ? m : throw new McpException("Give ownMaxDoses and ownPeriodHours together, as the person said them. Ask for the one that's missing.");
    }

    [Rpc("DeleteMedicine", "ListBabies")]
    [AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_medicine", Title = "Delete a medicine", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a medicine, for every child. Its doses stay, and restore_medicine brings it back. For one that's only finished with, change_medicine with active false is better.")]
    public async Task<string> Delete([Description("From list_medicines."), IdOf("medicine")] int id, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync(Switches.Medicines));
        await api.DeleteAsync("medicine", id, ct);
        return tell.Say("Deleted. restore_medicine brings it back.");
    }

    [Rpc("GetMedicine", "ListBabies")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync(Switches.Medicines));
        return tell.Say($"Delete the medicine {AsksFirstAttribute.Named((await api.GetAsync<Medicine>("medicine", Telling.Held<int>(call, "id"), ct)).Name)}. The doses given stay.");
    }

    [Rpc("RestoreMedicine", "GetMedicine", "ListBabies")]
    [AsksFirst(Says = nameof(SaysRestore))]
    [McpServerTool(Name = "restore_medicine", Title = "Restore a medicine", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back a medicine that was deleted, for every child, as it was, with its limits.")]
    public async Task<string> Restore([Description("From list_medicines with deleted."), IdOf("medicine")] int id, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync(Switches.Medicines));
        await api.RestoreAsync("medicine", id, ct);
        return tell.Of(await api.GetAsync<Medicine>("medicine", id, ct));
    }

    [Rpc("ListMedicines", "ListBabies")]
    private async Task<string?> SaysRestore(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var baby = await tell.AnyoneAsync(Switches.Medicines);
        using var whose = tell.Only(baby);
        var (id, all) = (Telling.Held<int>(call, "id"), await api.MedicinesWithDeletedAsync(ct));
        var medicine = all.FirstOrDefault(m => m.Id == id) ?? throw new McpException("Not found.");
        if (!medicine.Deleted) return null;
        if (all.Any(m => !m.Deleted && string.Equals(m.Name, medicine.Name, StringComparison.OrdinalIgnoreCase))) throw new McpException($"There's already a medicine called {medicine.Name}. Change that one.");
        return tell.Say($"Bring back the medicine {AsksFirstAttribute.Named(medicine.Name)}. {All(medicine)}{(baby is null ? "" : " Each child has it, or doesn't, as before.")}");
    }

    [NeedsFeature(Switches.Formula)]
    [Rpc("GetFormulaGuide", "UpdateFormulaSettings", "ListBabies")]
    [AsksFirst(Says = nameof(SaysFormula))]
    [McpServerTool(Name = "change_formula_settings", Title = "Change the formula guide's settings", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes how the formula guide works out a feed. Only what's given changes.")]
    public async Task<string> Formula([Description("1 to 24. Leave out when saying the hours between them.")] double? feedsPerDay = null, [Description("Instead of feeds a day, 1 to 24.")] double? hoursBetweenFeeds = null, [Description("More or less than the published amount, -50 to 50.")] int? adjustmentPercent = null, [Description("1, 5 or 10.")] int? roundToMl = null,
        [Description("Whether the amount is mentioned where a feed is logged.")] bool? suggest = null, [Description("Whether the adjustment is for expressed milk as well.")] bool? adjustExpressed = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.Medicines));
        var settings = (await api.FormulaAsync(null, null, tell.Zone, ct)).Settings;
        return tell.Of(await api.ChangeAsync(Fill(settings, feedsPerDay, hoursBetweenFeeds, adjustmentPercent, roundToMl, suggest, adjustExpressed), ct));
    }

    private static FormulaSettings Fill(FormulaSettings was, double? feeds, double? hours, int? adjustment, int? round, bool? suggest, bool? expressed)
    {
        if (feeds is not null && hours is not null) throw new McpException("Say feeds a day or the hours between them, not both.");
        var now = was.Clone();
        (now.AdjustmentPercent, now.RoundToMl, now.Suggest) = (adjustment ?? was.AdjustmentPercent, round ?? was.RoundToMl, suggest ?? was.Suggest);
        now.AdjustExpressed = expressed ?? was.AdjustExpressed;
        if (feeds is { } a) { now.FeedsPerDay = a; now.ClearHoursBetweenFeeds(); }
        if (hours is { } b) (now.HoursBetweenFeeds, now.FeedsPerDay) = (b, b > 0 ? 24 / b : 0);
        return now;
    }

    /// <summary>How much to feed a baby is worked out from these.</summary>
    [Rpc("GetFormulaGuide", "ListBabies")]
    private async Task<string?> SaysFormula(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child"), Switches.Medicines));
        var was = (await api.FormulaAsync(null, null, tell.Zone, ct)).Settings;
        var now = Fill(was, Telling.HeldOr<double?>(call, "feedsPerDay"), Telling.HeldOr<double?>(call, "hoursBetweenFeeds"), Telling.HeldOr<int?>(call, "adjustmentPercent"), Telling.HeldOr<int?>(call, "roundToMl"), Telling.HeldOr<bool?>(call, "suggest"), Telling.HeldOr<bool?>(call, "adjustExpressed"));
        string[] changes =
        [
            Said("Feeds a day", Often(now), Often(was)), Said("Adjustment", $"{now.AdjustmentPercent}%", $"{was.AdjustmentPercent}%"),
            Said("To the nearest", $"{now.RoundToMl} mL", $"{was.RoundToMl} mL"), Said("Mentioned where a feed is logged", now.Suggest ? "yes" : "no", was.Suggest ? "yes" : "no"),
            Said("The adjustment for expressed milk too", now.AdjustExpressed ? "yes" : "no", was.AdjustExpressed ? "yes" : "no"),
        ];
        return changes.All(c => c.Length == 0) ? null : tell.Say($"Change how the formula guide works out a feed. {string.Join(" ", changes.Where(c => c.Length > 0))}");

        static string Often(FormulaSettings s) => s.HasHoursBetweenFeeds ? $"one every {Words.Figure(s.HoursBetweenFeeds)} hours" : Words.Figure(s.FeedsPerDay);
        static string Said(string what, string now, string was) => now == was ? "" : $"{what}: {now}. It was: {was}.";
    }
}
