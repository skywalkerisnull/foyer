using Potager.Contracts.Garden.V1;

namespace Potager.Web;

/// <summary>The garden's API, for its own pages and tools.</summary>
/// <param name="features">With wicking boxes off, what a bed holds underneath isn't shown. Saving one leaves it as it is.</param>
public sealed class PotagerClient(HttpClient http, IFeatures features) : ApiClient(http)
{
    private Bed Shown(Bed bed)
    {
        if (!features.On(Switches.Wicking)) (bed.ReservoirLitres, bed.HasFloat) = (0, false);
        return bed;
    }

    private const string V1 = "potager/v1/";
    private static string Id(string id) => Uri.EscapeDataString(id);

    public async Task<IReadOnlyList<Bed>> BedsAsync(CancellationToken ct = default) => [.. (await SendAsync<ListBedsResponse>(HttpMethod.Get, V1 + "beds", null, ct)).Beds.Select(Shown)];
    public async Task<GetBedResponse> BedAsync(string id, CancellationToken ct = default)
    {
        var its = await SendAsync<GetBedResponse>(HttpMethod.Get, V1 + "beds/" + Id(id), null, ct);
        Shown(its.Bed);
        return its;
    }

    public Task<Bed> SaveBedAsync(Bed bed, CancellationToken ct = default) => bed.Id.Length == 0
        ? SendAsync<Bed>(HttpMethod.Post, V1 + "beds", bed, ct) : SendAsync<Bed>(HttpMethod.Put, V1 + "beds/" + Id(bed.Id), bed, ct);
    public async Task<IReadOnlyList<Bed>> CopyBedAsync(CopyBedRequest copy, CancellationToken ct = default) => (await SendAsync<CopyBedResponse>(HttpMethod.Post, $"{V1}beds/{Id(copy.Id)}:copy", copy, ct)).Beds;
    public Task RemoveBedAsync(string id, CancellationToken ct = default) => SendAsync<DeleteBedResponse>(HttpMethod.Delete, V1 + "beds/" + Id(id), null, ct);

    public Task<GetGardenResponse> GardenAsync(CancellationToken ct = default) => GardenOnAsync("", ct);
    /// <param name="day">Today or before: what was in the ground then.</param>
    public async Task<GetGardenResponse> GardenOnAsync(string day, CancellationToken ct = default, ShadeDay shade = default)
    {
        var garden = await SendAsync<GetGardenResponse>(HttpMethod.Get, $"{V1}garden?on={Id(day)}&shade={(int)shade}", null, ct);
        foreach (var bed in garden.Beds) Shown(bed);
        return garden;
    }

    public Task<Area> SaveAreaAsync(Area area, CancellationToken ct = default) => area.Id.Length == 0
        ? SendAsync<Area>(HttpMethod.Post, V1 + "areas", area, ct) : SendAsync<Area>(HttpMethod.Put, V1 + "areas/" + Id(area.Id), area, ct);
    public async Task<IReadOnlyList<Support>> SupportsAsync(CancellationToken ct = default) => (await SendAsync<ListSupportsResponse>(HttpMethod.Get, V1 + "supports", null, ct)).Supports;
    /// <param name="planting">What's to climb it, in the same go.</param>
    public Task<Support> AddSupportAsync(Support support, string planting = "", CancellationToken ct = default) => SendAsync<Support>(HttpMethod.Post, $"{V1}supports?planting_id={Id(planting)}", support, ct);
    public Task<Support> SaveSupportAsync(Support support, CancellationToken ct = default) => SendAsync<Support>(HttpMethod.Put, V1 + "supports/" + Id(support.Id), support, ct);
    public Task<GetSprayOutlookResponse> SprayOutlookAsync(string product = "", CancellationToken ct = default) => SendAsync<GetSprayOutlookResponse>(HttpMethod.Get, $"{V1}spray-outlook?product_id={Id(product)}", null, ct);
    public async Task<IReadOnlyList<SprayProduct>> SprayProductsAsync(CancellationToken ct = default) => (await SendAsync<ListSprayProductsResponse>(HttpMethod.Get, V1 + "spray-products", null, ct)).Products;
    public Task<SprayProduct> AddSprayProductAsync(SprayProduct product, CancellationToken ct = default) => SendAsync<SprayProduct>(HttpMethod.Post, V1 + "spray-products", product, ct);
    public Task<SprayProduct> SaveSprayProductAsync(SprayProduct product, CancellationToken ct = default) => SendAsync<SprayProduct>(HttpMethod.Put, V1 + "spray-products/" + Id(product.Id), product, ct);
    public Task<ListSpraysResponse> SpraysAsync(string bed = "", CancellationToken ct = default, string ground = "") => SendAsync<ListSpraysResponse>(HttpMethod.Get, $"{V1}sprays?bed_id={Id(bed)}&ground_id={Id(ground)}", null, ct);
    /// <param name="queued">It's being sent by a phone's queue.</param>
    /// <param name="form">It's from the page's own form, which was given to them while spraying was on, or to put one right.</param>
    public Task<Spray> RecordSprayAsync(Spray spray, bool labelDoesntSay, CancellationToken ct = default, bool queued = false, bool form = false, string chore = "") => SendAsync<Spray>(HttpMethod.Post, V1 + "sprays", new RecordSprayRequest { ChoreId = chore, Spray = spray, LabelDoesntSay = labelDoesntSay, PassOverRemoved = queued, Waited = form }, ct);
    public Task CorrectSprayDaysAsync(CorrectSprayDaysRequest request, CancellationToken ct = default) => SendAsync<CorrectSprayDaysResponse>(HttpMethod.Post, $"{V1}spray-products/{Id(request.ProductId)}:correctDays", request, ct);
    public Task RemoveSprayAsync(string id, CancellationToken ct = default) => SendAsync<DeleteSprayResponse>(HttpMethod.Delete, V1 + "sprays/" + Id(id), null, ct);
    public Task<SprayWait> AskForSprayWindowAsync(string product = "", CancellationToken ct = default) => SendAsync<SprayWait>(HttpMethod.Post, V1 + "spray-waits", new AskForSprayWindowRequest { ProductId = product }, ct);
    public Task StopAskingForSprayWindowAsync(string id, CancellationToken ct = default) => SendAsync<StopAskingForSprayWindowResponse>(HttpMethod.Delete, V1 + "spray-waits/" + Id(id), null, ct);
    public Task RemoveSprayProductAsync(string id, CancellationToken ct = default) => SendAsync<DeleteSprayProductResponse>(HttpMethod.Delete, V1 + "spray-products/" + Id(id), null, ct);
    public Task RemoveSupportAsync(string id, CancellationToken ct = default) => SendAsync<DeleteSupportResponse>(HttpMethod.Delete, V1 + "supports/" + Id(id), null, ct);
    public Task RemoveAreaAsync(string id, CancellationToken ct = default) => SendAsync<DeleteAreaResponse>(HttpMethod.Delete, V1 + "areas/" + Id(id), null, ct);
    public Task<PlaceBedResponse> PlaceAsync(PlaceBedRequest place, CancellationToken ct = default) => SendAsync<PlaceBedResponse>(HttpMethod.Post, $"{V1}beds/{Id(place.Id)}:place", place, ct);
    public Task<UndoMoveResponse> UndoMoveAsync(string id, CancellationToken ct = default) => SendAsync<UndoMoveResponse>(HttpMethod.Post, $"{V1}garden/moves/{Id(id)}:undo", new UndoMoveRequest { Id = id }, ct);

    public async Task<IReadOnlyList<Plant>> PlantsAsync(CancellationToken ct = default) => (await SendAsync<ListPlantsResponse>(HttpMethod.Get, V1 + "plants", null, ct)).Plants;
    public Task<Plant> SavePlantAsync(Plant plant, CancellationToken ct = default) => plant.Id.Length == 0
        ? SendAsync<Plant>(HttpMethod.Post, V1 + "plants", plant, ct) : SendAsync<Plant>(HttpMethod.Put, V1 + "plants/" + Id(plant.Id), plant, ct);
    public Task<ListClimateMonthsResponse> ClimateMonthsAsync(CancellationToken ct = default) => SendAsync<ListClimateMonthsResponse>(HttpMethod.Get, V1 + "plants:climateMonths", null, ct);
    public async Task<IReadOnlyList<Plant>> UseMonthsAsync(IEnumerable<string> plants, CancellationToken ct = default) =>
        (await SendAsync<UseClimateMonthsResponse>(HttpMethod.Post, V1 + "plants:useClimateMonths", new UseClimateMonthsRequest { PlantIds = { plants } }, ct)).Plants;
    public async Task<IReadOnlyList<Figures>> FiguresAsync(CancellationToken ct = default) => (await SendAsync<ListFiguresResponse>(HttpMethod.Get, V1 + "plants:figures", null, ct)).Plants;
    public async Task<IReadOnlyList<Plant>> UseFiguresAsync(IEnumerable<string> plants, CancellationToken ct = default) =>
        (await SendAsync<UseFiguresResponse>(HttpMethod.Post, V1 + "plants:useFigures", new UseFiguresRequest { PlantIds = { plants } }, ct)).Plants;
    public Task RemovePlantAsync(string id, CancellationToken ct = default) => SendAsync<DeletePlantResponse>(HttpMethod.Delete, V1 + "plants/" + Id(id), null, ct);
    /// <param name="bed">For this one, and the spot in it that matters.</param>
    public Task<GetPlantingGuideResponse> GuideAsync(string bed = "", int? x = null, int? y = null, CancellationToken ct = default) =>
        SendAsync<GetPlantingGuideResponse>(HttpMethod.Get, $"{V1}planting-guide?bed_id={Id(bed)}{(x is { } across && y is { } down ? $"&x_cm={across}&y_cm={down}" : "")}", null, ct);

    public async Task<IReadOnlyList<Planting>> PlantingsAsync(bool growing = false, string readyFrom = "", string readyTo = "", string bed = "", string on = "", CancellationToken ct = default) =>
        (await SendAsync<ListPlantingsResponse>(HttpMethod.Get, $"{V1}plantings?growing={(growing ? "true" : "false")}&ready_from={Id(readyFrom)}&ready_to={Id(readyTo)}&bed_id={Id(bed)}&on={Id(on)}", null, ct)).Plantings;
    public Task<Planting> SavePlantingAsync(Planting planting, CancellationToken ct = default) => planting.Id.Length == 0
        ? SendAsync<Planting>(HttpMethod.Post, V1 + "plantings", planting, ct) : SendAsync<Planting>(HttpMethod.Put, V1 + "plantings/" + Id(planting.Id), planting, ct);
    /// <summary>Records one under an id of the caller's own, so sent twice it's there once.</summary>
    public Task<Planting> PlantAsync(Planting planting, CancellationToken ct = default, bool waited = false) => SendAsync<Planting>(HttpMethod.Post, V1 + "plantings" + (waited ? "?waited=true" : ""), planting, ct);
    public Task<Planting> FinishAsync(FinishPlantingRequest finish, CancellationToken ct = default) => SendAsync<Planting>(HttpMethod.Post, $"{V1}plantings/{Id(finish.Id)}:finish", finish, ct);
    public Task RemovePlantingAsync(string id, CancellationToken ct = default) => SendAsync<DeletePlantingResponse>(HttpMethod.Delete, V1 + "plantings/" + Id(id), null, ct);

    public async Task<IReadOnlyList<SeedPacket>> SeedsAsync(bool usedUp = false, CancellationToken ct = default) => (await SendAsync<ListSeedPacketsResponse>(HttpMethod.Get, $"{V1}seed-packets?used_up={(usedUp ? "true" : "false")}", null, ct)).Packets;
    public Task<GetSeedPacketResponse> SeedAsync(string id, CancellationToken ct = default) => SendAsync<GetSeedPacketResponse>(HttpMethod.Get, V1 + "seed-packets/" + Id(id), null, ct);
    public async Task<IReadOnlyList<SeedPacket>> AddSeedsAsync(IEnumerable<SeedPacket> packets, CancellationToken ct = default) =>
        (await SendAsync<AddSeedPacketsResponse>(HttpMethod.Post, V1 + "seed-packets:add", new AddSeedPacketsRequest { Packets = { packets } }, ct)).Packets;
    public Task<SeedPacket> SaveSeedAsync(SeedPacket packet, CancellationToken ct = default) => SendAsync<SeedPacket>(HttpMethod.Put, V1 + "seed-packets/" + Id(packet.Id), packet, ct);
    public Task RemoveSeedAsync(string id, CancellationToken ct = default) => SendAsync<DeleteSeedPacketResponse>(HttpMethod.Delete, V1 + "seed-packets/" + Id(id), null, ct);
    public async Task<IReadOnlyList<SeedToBuy>> SeedsToBuyAsync(CancellationToken ct = default) => (await SendAsync<ListSeedsToBuyResponse>(HttpMethod.Get, V1 + "seeds-to-buy", null, ct)).Seeds;

    public async Task<IReadOnlyList<Water>> BoxesAsync(CancellationToken ct = default) => (await SendAsync<ListBoxesResponse>(HttpMethod.Get, V1 + "boxes", null, ct)).Boxes;
    public Task<RecordFillResponse> FillAsync(RecordFillRequest fill, CancellationToken ct = default) => SendAsync<RecordFillResponse>(HttpMethod.Post, $"{V1}beds/{Id(fill.BedId)}:fill", fill, ct);
    public async Task<IReadOnlyList<Fill>> FillsAsync(string bedId, CancellationToken ct = default) => (await SendAsync<ListFillsResponse>(HttpMethod.Get, $"{V1}beds/{Id(bedId)}/fills", null, ct)).Fills;
    public Task RemoveFillAsync(string id, CancellationToken ct = default) => SendAsync<DeleteFillResponse>(HttpMethod.Delete, V1 + "fills/" + Id(id), null, ct);

    public async Task<IReadOnlyList<Ground>> GroundsAsync(CancellationToken ct = default) => (await SendAsync<ListGroundsResponse>(HttpMethod.Get, V1 + "grounds", null, ct)).Grounds;
    public Task<Ground> AddGroundAsync(Ground ground, CancellationToken ct = default) => SendAsync<Ground>(HttpMethod.Post, V1 + "grounds", ground, ct);
    public Task<Ground> SaveGroundAsync(Ground ground, CancellationToken ct = default) => SendAsync<Ground>(HttpMethod.Put, V1 + "grounds/" + Id(ground.Id), ground, ct);
    public Task RemoveGroundAsync(string id, CancellationToken ct = default) => SendAsync<DeleteGroundResponse>(HttpMethod.Delete, V1 + "grounds/" + Id(id), null, ct);

    /// <param name="over">Those that were for once and are over as well.</param>
    public Task<ListChoresResponse> ChoresAsync(string ground = "", string bed = "", bool over = false, CancellationToken ct = default) =>
        SendAsync<ListChoresResponse>(HttpMethod.Get, $"{V1}chores?ground_id={Id(ground)}&bed_id={Id(bed)}&over={(over ? "true" : "false")}", null, ct);
    public Task<Chore> AddChoreAsync(Chore chore, CancellationToken ct = default) => SendAsync<Chore>(HttpMethod.Post, V1 + "chores", chore, ct);
    public Task<Chore> SaveChoreAsync(Chore chore, CancellationToken ct = default) => SendAsync<Chore>(HttpMethod.Put, V1 + "chores/" + Id(chore.Id), chore, ct);
    public Task RemoveChoreAsync(string id, CancellationToken ct = default) => SendAsync<DeleteChoreResponse>(HttpMethod.Delete, V1 + "chores/" + Id(id), null, ct);
    public Task<Chore> FinishChoreAsync(FinishChoreRequest done, CancellationToken ct = default) => SendAsync<Chore>(HttpMethod.Post, $"{V1}chores/{Id(done.Id)}:finish", done, ct);
    /// <param name="due">The day it was for, as the page had it, so pressed twice it's skipped once.</param>
    public Task<Chore> SkipChoreAsync(string id, string due = "", CancellationToken ct = default) => SendAsync<Chore>(HttpMethod.Post, $"{V1}chores/{Id(id)}:skip", new SkipChoreRequest { Id = id, Due = due }, ct);
    public Task<Chore> PutOffChoreAsync(string id, string to, CancellationToken ct = default) => SendAsync<Chore>(HttpMethod.Post, $"{V1}chores/{Id(id)}:putOff", new PutOffChoreRequest { Id = id, To = to }, ct);
    public Task<Chore> BookChoreAsync(string id, ChoreBooking booking, CancellationToken ct = default) => SendAsync<Chore>(HttpMethod.Post, $"{V1}chores/{Id(id)}:book", new BookChoreRequest { Id = id, Booking = booking }, ct);
    public Task<Chore> CancelChoreBookingAsync(string id, CancellationToken ct = default) => SendAsync<Chore>(HttpMethod.Post, $"{V1}chores/{Id(id)}:cancelBooking", new CancelChoreBookingRequest { Id = id }, ct);
    public async Task<IReadOnlyList<ChoreRecord>> ChoreRecordsAsync(string chore = "", string ground = "", string bed = "", CancellationToken ct = default) =>
        (await SendAsync<ListChoreRecordsResponse>(HttpMethod.Get, $"{V1}chore-records?chore_id={Id(chore)}&ground_id={Id(ground)}&bed_id={Id(bed)}", null, ct)).Records;
    public Task RemoveChoreRecordAsync(string id, CancellationToken ct = default) => SendAsync<DeleteChoreRecordResponse>(HttpMethod.Delete, V1 + "chore-records/" + Id(id), null, ct);
    public async Task<IReadOnlyList<ChorePerson>> ChorePeopleAsync(CancellationToken ct = default) => (await SendAsync<ListChorePeopleResponse>(HttpMethod.Get, V1 + "chore-people", null, ct)).People;

    public Task<ListJobsResponse> JobsAsync(CancellationToken ct = default) => SendAsync<ListJobsResponse>(HttpMethod.Get, V1 + "jobs", null, ct);
    public Task DoneAsync(string id, string on = "", CancellationToken ct = default) => SendAsync<MarkJobDoneResponse>(HttpMethod.Post, $"{V1}jobs/{Id(id)}:done", new MarkJobDoneRequest { DoneOn = on }, ct);
    public Task UndoAsync(string id, string on = "", CancellationToken ct = default) => SendAsync<UndoJobResponse>(HttpMethod.Post, $"{V1}jobs/{Id(id)}:undo", new UndoJobRequest { DoneOn = on }, ct);

    public Task<ListHarvestsResponse> HarvestsAsync(string on = "", CancellationToken ct = default) => SendAsync<ListHarvestsResponse>(HttpMethod.Get, $"{V1}harvests?on={Id(on)}", null, ct);
    public Task<RecordHarvestResponse> RecordAsync(Harvest harvest, bool pantry, bool saveSeed = false, CancellationToken ct = default, bool waited = false) =>
        SendAsync<RecordHarvestResponse>(HttpMethod.Post, V1 + "harvests", new RecordHarvestRequest { Harvest = harvest, PutInPantry = pantry, SaveSeed = saveSeed, Waited = waited }, ct);
    public Task<PutHarvestInPantryResponse> PutInPantryAsync(string id, CancellationToken ct = default) =>
        SendAsync<PutHarvestInPantryResponse>(HttpMethod.Post, $"{V1}harvests/{Id(id)}:putInPantry", new PutHarvestInPantryRequest(), ct);
    public Task RemoveHarvestAsync(string id, CancellationToken ct = default) => SendAsync<DeleteHarvestResponse>(HttpMethod.Delete, V1 + "harvests/" + Id(id), null, ct);
}
