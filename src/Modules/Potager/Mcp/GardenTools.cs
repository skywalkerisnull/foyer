using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Protobuf;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Potager.Contracts.Garden.V1;
using Potager.Web;

namespace Potager.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<GrowsIn>))]
public enum GrowsIn { Bed = 1, Pot, Tree, RaisedBed }

[JsonConverter(typeof(JsonStringEnumConverter<Light>))]
public enum Light { FullSun = 1, PartShade, Shade }

[JsonConverter(typeof(JsonStringEnumConverter<StartedAs>))]
public enum StartedAs { SeedWhereItGrows = 1, SeedInTray, Seedling, CloveTuberOrCutting }

[JsonConverter(typeof(JsonStringEnumConverter<HowItWent>))]
public enum HowItWent { Well = 1, SoSo, Failed }

[JsonConverter(typeof(JsonStringEnumConverter<HowItCameUp>))]
public enum HowItCameUp { Well = 1, Patchy, Hardly }

[JsonConverter(typeof(JsonStringEnumConverter<PickedIn>))]
public enum PickedIn { Grams = 1, Kilograms, Each, Bunches }

/// <summary>As the proto's.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RelatedTo>))]
public enum RelatedTo { NotSaid, Tomato, Cabbage, Pea, Onion, Carrot, Beet, Pumpkin, Daisy, Mint, Grass, Rose, MorningGlory, Other }

[JsonConverter(typeof(JsonStringEnumConverter<InFrost>))]
public enum InFrost { NotSaid, AnyHarmsIt, TakesALightOne, DoesntMind }

/// <summary>A place in a bed.</summary>
public sealed record BedPart(int XCm, int YCm, int WidthCm, int LengthCm)
{
    internal Patch ToPatch() => new() { XCm = XCm, YCm = YCm, WidthCm = WidthCm, LengthCm = LengthCm };
}

[JsonConverter(typeof(JsonStringEnumConverter<SetOut>))]
public enum SetOut { Block = 1, Rows }

/// <summary>The garden for assistants. Each tool calls the API as the person asking, and answers in the names the proto documents.</summary>
[McpServerToolType]
internal sealed class GardenTools(PotagerClient api, IFeatures features)
{
    public const string Guide =
        """
        Potager is a family's vegetable garden in Australia, where summer is December to February: its beds, pots and trees, the plants they grow, what's planted where, the small jobs and what's been picked.
        Dates are YYYY-MM-DD at home. Jobs follow from the garden and come back by themselves; the family's own chores (mowing, trimming, feeding the lawn) are beside them, and are added with add_garden_chore. When a plant's months, days or spacing aren't known, leave them out
        rather than guess, and say where a figure came from in source. What's left in a wicking box is an estimate: say so. Recording a harvest doesn't tell the kitchen: to do that too, use Mise's add_pantry_item with place Garden, if you've been let.
        Never suggest anything to spray, or an amount, a rate or a mix, and never call spraying or eating safe: say what the family's own label says and what spray_outlook says of the weather, always with its label line and, when there is one, its line on bees.
        """;

    private const string Place = "Whereabouts in its bed, which has to be measured: in centimetres from the bed's top left corner before it's turned. what_to_plant and get_bed list the clear spaces.";
    private const string Related = "Its botanical family, by the vegetable it's named for: Tomato has capsicums and potatoes, Daisy lettuce, Grass sweet corn. For not growing one family in the same place again too soon.";
    private const string Litres = "What it holds underneath, 5 to 2000, for a wicking box. 0 when it isn't one.";
    private const string Floats = "It has a float that shows how full it is. Only for a wicking box, and only when they say.";
    private const string FromBeds = "From list_beds.", FromPlants = "From list_plants.", FromPlantings = "From list_plantings.", Date = "YYYY-MM-DD. Leave out for today.";

    private static string Of(IMessage message) => JsonFormatter.Default.Format(message);

    [Rpc("ListBeds")]
    [McpServerTool(Name = "list_beds", Title = "The beds", ReadOnly = true, OpenWorld = false), Description("Every bed, pot and tree, and what's growing in each now.")]
    public async Task<string> Beds(CancellationToken ct) => Of(new ListBedsResponse { Beds = { await api.BedsAsync(ct) } });

    [Rpc("GetBed")]
    [McpServerTool(Name = "get_bed", Title = "One bed", ReadOnly = true, OpenWorld = false), Description("A bed, pot or tree: what's in it and where, the clear spaces, and everything that has grown there, the latest first.")]
    public async Task<string> OneBed([Description(FromBeds)] string bedId, CancellationToken ct) => Of(await api.BedAsync(bedId, ct));

    [Rpc("CreateBed")]
    [McpServerTool(Name = "add_bed", Title = "Add a bed, pot or tree", Destructive = false, OpenWorld = false), Description("Adds somewhere things grow.")]
    public async Task<string> AddBed(string name, GrowsIn kind = GrowsIn.Bed, [Description("In their own words: \"2.4 by 1.2 m\".")] string? size = null, Light? sun = null, string? note = null,
        [Description("For a reminder to water it, 1 to 60. Only when they say.")] int waterEveryDays = 0, [Description("For a reminder to feed it, 1 to 52. Only when they say.")] int feedEveryWeeks = 0, [Description(Litres)] int reservoirLitres = 0, [Description(Floats)] bool hasFloat = false, CancellationToken ct = default) =>
        Of(await api.SaveBedAsync(new Bed { Name = name, Kind = (BedKind)kind, Size = size ?? "", Sun = (Sun)(sun ?? 0), Note = note ?? "", WaterEveryDays = waterEveryDays, FeedEveryWeeks = feedEveryWeeks, ReservoirLitres = reservoirLitres, HasFloat = hasFloat }, ct));

    [Rpc("ListBeds", "UpdateBed")]
    [McpServerTool(Name = "update_bed", Title = "Change a bed", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes a bed, pot or tree. Only what's given changes; 0 stops a reminder.")]
    public async Task<string> UpdateBed([Description(FromBeds)] string bedId, string? name = null, GrowsIn? kind = null, string? size = null, Light? sun = null, string? note = null, int? waterEveryDays = null, int? feedEveryWeeks = null, [Description(Litres)] int? reservoirLitres = null, [Description(Floats)] bool? hasFloat = null, CancellationToken ct = default)
    {
        // What it holds isn't in what's read here, so it can't be told apart from what's asked.
        if ((reservoirLitres is not null || hasFloat is not null) && !features.On(Switches.Wicking)) throw new ApiValidationException(Switches.Says(Switches.Wicking), new Dictionary<string, string>());
        var bed = Find(await api.BedsAsync(ct), b => b.Id, bedId, "list_beds").Clone();
        bed.Growing.Clear();
        (bed.Name, bed.Kind, bed.Size, bed.Sun) = (name ?? bed.Name, kind is { } k ? (BedKind)k : bed.Kind, size ?? bed.Size, sun is { } s ? (Sun)s : bed.Sun);
        bed.ReservoirLitres = reservoirLitres ?? bed.ReservoirLitres;
        bed.HasFloat = hasFloat ?? (bed.HasFloat && bed.ReservoirLitres != 0);
        (bed.Note, bed.WaterEveryDays, bed.FeedEveryWeeks) = (note ?? bed.Note, waterEveryDays ?? bed.WaterEveryDays, feedEveryWeeks ?? bed.FeedEveryWeeks);
        return Of(await api.SaveBedAsync(bed, ct));
    }

    [Rpc("DeleteBed"), AsksFirst(Says = nameof(SaysDeleteBed))]
    [McpServerTool(Name = "delete_bed", Title = "Remove a bed", Destructive = true, OpenWorld = false), Description("Removes a bed, pot or tree with nothing growing in it, and what's on it to climb.")]
    public async Task<string> DeleteBed([Description(FromBeds)] string bedId, CancellationToken ct)
    {
        await api.RemoveBedAsync(bedId, ct);
        return "Removed.";
    }

    [Rpc("ListBeds", "ListSupports")]
    private async Task<string?> SaysDeleteBed(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var bed = Held(call, "bedId", await api.BedsAsync(ct), b => b.Id);
        return $"Remove {AsksFirstAttribute.Named(bed.Name)} from the garden. {GardenText.Goes(await api.SupportsAsync(ct), bed.Id)}".TrimEnd();
    }

    [Rpc("ListPlants")]
    [McpServerTool(Name = "list_plants", Title = "The plants", ReadOnly = true, OpenWorld = false), Description("Plants the family grows or might, with the months to start each (8 to 1 is August to January), days to harvest and spacing. chosen: it's on their list.")]
    public async Task<string> Plants(CancellationToken ct) => Of(new ListPlantsResponse { Plants = { await api.PlantsAsync(ct) } });

    [Rpc("GetPlantingGuide")]
    [McpServerTool(Name = "what_to_plant", Title = "What to plant, and when", ReadOnly = true, OpenWorld = false), Description("advice: what to start now, in a tray under cover, soon, or later, and why, by the months for where they live, the usual frosts, the week's forecast and the soil. Also the seed there is for each, the beds and pots that are free, the clear spaces in the rest, and what suits each. With a bed, only its spaces, and how many of each plant fit in the largest.")]
    public async Task<string> WhatToPlant([Description(FromBeds)] string? bedId = null, CancellationToken ct = default) => Of(await api.GuideAsync(bedId ?? "", ct: ct));

    [Rpc("CreatePlant")]
    [McpServerTool(Name = "add_plant", Title = "Add a plant", Destructive = false, OpenWorld = false), Description("Adds a plant to choose from.")]
    public async Task<string> AddPlant([Description("As the kitchen would say it: \"Tomatoes\".")] string name, [Description("Whether it's on the family's own list, which brings up jobs.")] bool chosen = true, StartedAs? start = null,
        [Description("The first month to start it, 1 to 12, for where they live.")] int sowFrom = 0, [Description("The last month, 1 to 12.")] int sowTo = 0, int daysFrom = 0, int daysTo = 0, int spacingFromCm = 0, int spacingToCm = 0,
        [Description("How long its seed keeps.")] int seedKeepsYears = 0, [Description(Related)] RelatedTo? family = null, InFrost? frost = null, [Description("Days from one sowing to the next, for what's sown again and again.")] int sowEveryDays = 0, [Description("The coldest soil its seed comes up in.")] int minSoilC = 0,
        [Description("It needs something to climb. Leave out when that isn't known.")] bool? climbs = null, [Description("How tall it grows, 1 to 2000.")] int heightCm = 0, string? note = null, [Description("Where the figures came from.")] string? source = null, CancellationToken ct = default) =>
        Of(await api.SavePlantAsync(new Plant { Name = name, Chosen = chosen, Start = (Start)(start ?? 0), SowFrom = sowFrom, SowTo = sowTo, DaysFrom = daysFrom, DaysTo = daysTo, SpacingFromCm = spacingFromCm, SpacingToCm = spacingToCm, SeedKeepsYears = seedKeepsYears, Family = (Family)(family ?? 0), Frost = (Frost)(frost ?? 0), SowEveryDays = sowEveryDays, MinSoilC = minSoilC, HeightCm = heightCm, Note = note ?? "", Source = source ?? "" }.Climbing(climbs), ct));

    [Rpc("ListPlants", "UpdatePlant")]
    [McpServerTool(Name = "update_plant", Title = "Change a plant", Destructive = true, Idempotent = true, OpenWorld = false), Description("Changes a plant, or puts it on the family's list or takes it off. Only what's given changes; 0 means not known.")]
    public async Task<string> UpdatePlant([Description(FromPlants)] string plantId, string? name = null, bool? chosen = null, StartedAs? start = null, int? sowFrom = null, int? sowTo = null, int? daysFrom = null, int? daysTo = null,
        int? spacingFromCm = null, int? spacingToCm = null, int? seedKeepsYears = null, [Description(Related)] RelatedTo? family = null, InFrost? frost = null, int? sowEveryDays = null, int? minSoilC = null, bool? climbs = null, int? heightCm = null, string? note = null, string? source = null, CancellationToken ct = default)
    {
        var plant = Find(await api.PlantsAsync(ct), p => p.Id, plantId, "list_plants").Clone();
        (plant.Name, plant.Chosen, plant.Start) = (name ?? plant.Name, chosen ?? plant.Chosen, start is { } s ? (Start)s : plant.Start);
        (plant.SowFrom, plant.SowTo, plant.DaysFrom, plant.DaysTo) = (sowFrom ?? plant.SowFrom, sowTo ?? plant.SowTo, daysFrom ?? plant.DaysFrom, daysTo ?? plant.DaysTo);
        (plant.SpacingFromCm, plant.SpacingToCm, plant.Note, plant.Source) = (spacingFromCm ?? plant.SpacingFromCm, spacingToCm ?? plant.SpacingToCm, note ?? plant.Note, source ?? plant.Source);
        (plant.Frost, plant.SowEveryDays, plant.MinSoilC) = (frost is { } harm ? (Frost)harm : plant.Frost, sowEveryDays ?? plant.SowEveryDays, minSoilC ?? plant.MinSoilC);
        if (climbs is { } does) plant.Climbs = does;
        plant.HeightCm = heightCm ?? plant.HeightCm;
        (plant.SeedKeepsYears, plant.Family) = (seedKeepsYears ?? plant.SeedKeepsYears, family is { } f ? (Family)f : plant.Family);
        return Of(await api.SavePlantAsync(plant, ct));
    }

    [Rpc("ListClimateMonths")]
    [McpServerTool(Name = "list_climate_months", Title = "Months for where they live", ReadOnly = true, OpenWorld = false), Description("Plants that still have another climate's sowing months, with the ones for where they live and the source. own: the family changed them, so ask before using others.")]
    public async Task<string> ClimateMonths(CancellationToken ct) => Of(await api.ClimateMonthsAsync(ct));

    [Rpc("UseClimateMonths")]
    [McpServerTool(Name = "use_climate_months", Title = "Use the months for where they live", Destructive = true, Idempotent = true, OpenWorld = false), Description("Gives the plants named the sowing months for where they live, from list_climate_months. Only when they've said so.")]
    public async Task<string> UseClimateMonths([Description("From list_climate_months.")] string[] plantIds, CancellationToken ct) => Of(new UseClimateMonthsResponse { Plants = { await api.UseMonthsAsync(plantIds, ct) } });

    [Rpc("ListFigures")]
    [McpServerTool(Name = "list_figures", Title = "Better growing figures", ReadOnly = true, OpenWorld = false), Description("Plants that still have their first days to harvest or spacings, with the ones looked up again and their source. Zeros where days or spacing is true: there's no source, so it would be left empty.")]
    public async Task<string> ListFigures(CancellationToken ct) => Of(new ListFiguresResponse { Plants = { await api.FiguresAsync(ct) } });

    [Rpc("UseFigures")]
    [McpServerTool(Name = "use_figures", Title = "Use better growing figures", Destructive = true, Idempotent = true, OpenWorld = false), Description("Gives the plants named the figures from list_figures. What the family changed stays. Only when they've said so.")]
    public async Task<string> UseFigures([Description("From list_figures.")] string[] plantIds, CancellationToken ct) => Of(new UseFiguresResponse { Plants = { await api.UseFiguresAsync(plantIds, ct) } });

    [Rpc("DeletePlant"), AsksFirst(Says = nameof(SaysDeletePlant))]
    [McpServerTool(Name = "delete_plant", Title = "Remove a plant", Destructive = true, OpenWorld = false), Description("Removes a plant that has never been planted or picked, with no seed of it. Otherwise use update_plant with chosen false.")]
    public async Task<string> DeletePlant([Description(FromPlants)] string plantId, CancellationToken ct)
    {
        await api.RemovePlantAsync(plantId, ct);
        return "Removed.";
    }

    [Rpc("ListPlants")]
    private async Task<string?> SaysDeletePlant(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) => $"Remove {AsksFirstAttribute.Named(Held(call, "plantId", await api.PlantsAsync(ct), p => p.Id).Name)} from the plants to choose from.";

    [Rpc("ListPlantings")]
    [McpServerTool(Name = "list_plantings", Title = "What's planted", ReadOnly = true, OpenWorld = false), Description("What's in the ground, or everything there's been, with when each went in, is expected and finished, and how it went.")]
    public async Task<string> Plantings([Description("False for past ones too.")] bool growing = true, [Description("Only what's expected from this day, YYYY-MM-DD.")] string? readyFrom = null, [Description("Only what's expected by this day, YYYY-MM-DD.")] string? readyTo = null, [Description(FromBeds + " Only what's or was in it.")] string? bedId = null, [Description("Only what was in the ground this day, today or before, YYYY-MM-DD. Set growing to false with it.")] string? on = null, CancellationToken ct = default) =>
        Of(new ListPlantingsResponse { Plantings = { await api.PlantingsAsync(growing, readyFrom ?? "", readyTo ?? "", bedId ?? "", on ?? "", ct) } });

    [Rpc("CreatePlanting")]
    [McpServerTool(Name = "add_planting", Title = "Plant something", Destructive = false, OpenWorld = false), Description("Records something sown or planted. When it's ready is worked out from the packet or plant unless given.")]
    public async Task<string> AddPlanting([Description(FromBeds)] string bedId, [Description(FromPlants + " Leave out with a packetId.")] string? plantId = null, [Description(SeedTools.FromSeeds + " Leave out for seedlings.")] string? packetId = null,
        [Description("What's left in the packet afterwards, when they say.")] SeedsLeft? packetLeft = null, [Description("How many seeds went in, when they're counted.")] int seedsUsed = 0, string? variety = null, [Description(Date)] string? startedOn = null, StartedAs? start = null, [Description("YYYY-MM-DD.")] string? readyOn = null, string? note = null,
        [Description(Place)] BedPart? place = null, SetOut? setOut = null, [Description("Centimetres between plants.")] int? spacingCm = null, [Description("Centimetres between rows.")] int? rowSpacingCm = null, [Description("How many plants. Leave out for as many as fit, when there's a place and the spacing's known.")] int count = 0, [Description(SupportTools.FromSupports)] string? supportId = null, [Description("Whether the plant needs something to climb, when list_plants has no climbs for it. It's kept. Ask, never guess.")] bool? climbs = null, CancellationToken ct = default) =>
        Of(await api.SavePlantingAsync(new Planting { SupportId = supportId ?? "", Patch = place?.ToPatch(), Layout = (Layout)(setOut ?? 0), SpacingCm = spacingCm ?? 0, RowSpacingCm = rowSpacingCm ?? 0, Count = count, PlantId = plantId ?? "", PacketId = packetId ?? "", PacketLeft = (SeedLeft)(packetLeft ?? 0), SeedsUsed = seedsUsed, Variety = variety ?? "", BedId = bedId, StartedOn = startedOn ?? "", Start = (Start)(start ?? 0), ReadyOn = readyOn ?? "", Note = note ?? "" }.Climbing(climbs), ct));

    [Rpc("ListPlantings", "UpdatePlanting")]
    [McpServerTool(Name = "update_planting", Title = "Change a planting", Destructive = true, Idempotent = true, OpenWorld = false), Description("Corrects a planting. Only what's given changes. An empty readyOn is worked out again; an empty finishedOn puts it back in the ground. When its bed changes, ask when it moved, or whether it was always there; pass on movedSays when the answer has it.")]
    public async Task<string> UpdatePlanting([Description(FromPlantings)] string plantingId, string? bedId = null, string? startedOn = null, string? readyOn = null, string? finishedOn = null, HowItWent? outcome = null, HowItCameUp? cameUp = null, string? variety = null, string? note = null,
        [Description(Place)] BedPart? place = null, SetOut? setOut = null, [Description("Centimetres between plants.")] int? spacingCm = null, [Description("Centimetres between rows.")] int? rowSpacingCm = null, int? count = null, [Description(SupportTools.FromSupports + " Empty: nothing.")] string? supportId = null,
        [Description("With bedId: the day it moved, yyyy-MM-dd. Leave out when they haven't said. Without bedId: puts lastMovedOn right, which can only be earlier.")] string? movedOn = null, [Description("With bedId: it was there all along, and the other bed was a mistake. Only when they say so.")] bool alwaysThere = false, CancellationToken ct = default)
    {
        var planting = Find(await api.PlantingsAsync(ct: ct), p => p.Id, plantingId, "list_plantings").Clone();
        (planting.BedId, planting.StartedOn, planting.ReadyOn) = (bedId ?? planting.BedId, startedOn ?? planting.StartedOn, readyOn ?? planting.ReadyOn);
        (planting.FinishedOn, planting.Outcome, planting.Note) = (finishedOn ?? planting.FinishedOn, outcome is { } o ? (Outcome)o : planting.Outcome, note ?? planting.Note);
        (planting.CameUp, planting.Variety) = (cameUp is { } up ? (CameUp)up : planting.CameUp, variety ?? planting.Variety);
        if (place is not null) planting.Patch = place.ToPatch();
        if (supportId is not null) planting.SupportId = supportId;
        (planting.MovedOn, planting.AlwaysThere) = (movedOn ?? "", alwaysThere);
        (planting.Layout, planting.SpacingCm, planting.RowSpacingCm, planting.Count) = (setOut is { } set ? (Layout)set : planting.Layout, spacingCm ?? planting.SpacingCm, rowSpacingCm ?? planting.RowSpacingCm, count ?? planting.Count);
        return Of(await api.SavePlantingAsync(planting, ct));
    }

    [Rpc("FinishPlanting")]
    [McpServerTool(Name = "finish_planting", Title = "Finish with a planting", Destructive = false, OpenWorld = false), Description("Says a planting is over and how it went, which frees its bed.")]
    public async Task<string> Finish([Description(FromPlantings)] string plantingId, HowItWent outcome, [Description(Date)] string? finishedOn = null, [Description("Added to its note.")] string? note = null, [Description("They kept seed from it: adds a packet.")] bool keptSeed = false, CancellationToken ct = default) =>
        Of(await api.FinishAsync(new FinishPlantingRequest { Id = plantingId, Outcome = (Outcome)outcome, FinishedOn = finishedOn ?? "", Note = note ?? "", SaveSeed = keptSeed }, ct));

    [Rpc("DeletePlanting"), AsksFirst(Says = nameof(SaysDeletePlanting))]
    [McpServerTool(Name = "delete_planting", Title = "Remove a planting", Destructive = true, OpenWorld = false), Description("Removes a planting recorded by mistake. One that's over is finished, not removed.")]
    public async Task<string> DeletePlanting([Description(FromPlantings)] string plantingId, CancellationToken ct)
    {
        await api.RemovePlantingAsync(plantingId, ct);
        return "Removed.";
    }

    [Rpc("ListPlantings")]
    private async Task<string?> SaysDeletePlanting(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var planting = Held(call, "plantingId", await api.PlantingsAsync(ct: ct), p => p.Id);
        return $"Remove the planting of {AsksFirstAttribute.Named(planting.PlantName)}{(planting.BedName.Length > 0 ? $" in {AsksFirstAttribute.Named(planting.BedName)}" : "")} from {planting.StartedOn}, as if it never was.";
    }

    [Rpc("ListJobs")]
    [McpServerTool(Name = "list_garden_jobs", Title = "Garden jobs", ReadOnly = true, OpenWorld = false), Description("What there is to do in the garden today, and what's been done.")]
    public async Task<string> Jobs(CancellationToken ct) => Of(await api.JobsAsync(ct));

    [Rpc("MarkJobDone")]
    [McpServerTool(Name = "tick_garden_job", Title = "Tick off a job", Destructive = false, Idempotent = true, OpenWorld = false), Description("Ticks off a job the person says they've done. For something picked, record_harvest says how much too. For something sprayed again, use record_spray: ticked here it only means not this time.")]
    public async Task<string> Tick([Description("From list_garden_jobs.")] string jobId, CancellationToken ct)
    {
        await api.DoneAsync(jobId, ct: ct);
        return "Done.";
    }

    [Rpc("UndoJob")]
    [McpServerTool(Name = "untick_garden_job", Title = "Take back a tick", Destructive = false, Idempotent = true, OpenWorld = false), Description("Takes back a job ticked off today.")]
    public async Task<string> Untick([Description("From list_garden_jobs.")] string jobId, CancellationToken ct)
    {
        await api.UndoAsync(jobId, ct: ct);
        return "It's to do again.";
    }

    [Rpc("ListHarvests")]
    [McpServerTool(Name = "list_harvests", Title = "What's been picked", ReadOnly = true, OpenWorld = false), Description("What was picked in a season, by whom, with totals.")]
    public async Task<string> Harvests([Description("Any day in the season, YYYY-MM-DD. Leave out for this one.")] string? on = null, CancellationToken ct = default) => Of(await api.HarvestsAsync(on ?? "", ct));

    [Rpc("RecordHarvest")]
    [McpServerTool(Name = "record_harvest", Title = "Record a harvest", Destructive = false, OpenWorld = false), Description("Records something picked. Give plantingId when it's known what it came from, otherwise plantId, with treeId when it's from a tree nothing is recorded as planted at. When its answer has a sprayWarning, pass it on as it is.")]
    public async Task<string> Record(double amount, PickedIn unit, [Description(FromPlantings)] string? plantingId = null, [Description(FromPlants)] string? plantId = null, [Description("From list_beds: a tree. Not with plantingId.")] string? treeId = null, [Description(Date)] string? pickedOn = null, string? note = null, [Description("They kept seed from it: adds a packet.")] bool keptSeed = false, CancellationToken ct = default) =>
        Of((await api.RecordAsync(new Harvest { PlantingId = plantingId ?? "", PlantId = plantId ?? "", TreeId = treeId ?? "", PickedOn = pickedOn ?? "", Amount = amount, Unit = (HarvestUnit)unit, Note = note ?? "" }, pantry: false, keptSeed, ct)).Harvest);

    [Rpc("DeleteHarvest"), AsksFirst(Says = nameof(SaysDeleteHarvest))]
    [McpServerTool(Name = "delete_harvest", Title = "Remove a harvest", Destructive = true, OpenWorld = false), Description("Removes a harvest recorded by mistake.")]
    public async Task<string> DeleteHarvest([Description("From list_harvests.")] string harvestId, [Description("Its pickedOn, YYYY-MM-DD.")] string pickedOn, CancellationToken ct)
    {
        await api.RemoveHarvestAsync(harvestId, ct);
        return "Removed.";
    }

    [Rpc("ListHarvests")]
    private async Task<string?> SaysDeleteHarvest(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        // What's said is what's stored; the day only says which season to look in.
        var on = call.TryGetValue("pickedOn", out var day) && day.ValueKind == JsonValueKind.String ? day.GetString()! : "";
        var harvest = Held(call, "harvestId", (await api.HarvestsAsync(on, ct)).Harvests, h => h.Id);
        return $"Remove the harvest of {AsksFirstAttribute.Named(harvest.PlantName)} on {harvest.PickedOn}: {GardenText.Amount(harvest.Amount, harvest.Unit)}{(harvest.PickedBy.Length > 0 ? $", recorded by {AsksFirstAttribute.Named(harvest.PickedBy)}" : "")}.";
    }

    internal static T Find<T>(IEnumerable<T> all, Func<T, string> id, string asked, string from) where T : class => all.FirstOrDefault(x => id(x) == asked) ?? throw new McpException($"Not found: check the id with {from}.");

    /// <summary>What a held call is about, read as the API reads its id. When it isn't there, nobody is asked.</summary>
    internal static T Held<T>(IReadOnlyDictionary<string, JsonElement> call, string argument, IEnumerable<T> all, Func<T, string> id) where T : class =>
        call.TryGetValue(argument, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var asked) && all.FirstOrDefault(x => Guid.TryParse(id(x), out var its) && its == asked) is { } found
            ? found : throw new McpException($"Not found: check {argument}.");
}
