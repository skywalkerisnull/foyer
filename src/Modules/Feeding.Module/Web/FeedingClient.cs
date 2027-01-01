using System.Net;
using Feeding.Contracts.V1;
using Foyer;
using Google.Protobuf;

namespace Feeding.Module.Web;

/// <summary>The record has changed since it was read.</summary>
public sealed class ApiChangedException() : Exception("The record has changed since it was read.");

/// <summary>The API, for Feeding's own pages: the same routes any other client uses. Every call says the child <see cref="CurrentBaby"/> does.</summary>
public sealed class FeedingClient(HttpClient http, CurrentBaby whose) : ApiClient(http)
{
    private const string At = "feeding/v1/";
    /// <summary>For files, which aren't messages.</summary>
    private readonly HttpClient files = http;

    private new async Task<T> SendAsync<T>(HttpMethod method, string url, IMessage? body, CancellationToken ct) where T : IMessage, new() => await base.SendAsync<T>(method, await ForAsync(url, body), body, ct);

    /// <summary>The address with the child in it. A request that's all body takes it there.</summary>
    private async Task<string> ForAsync(string url, IMessage? body = null)
    {
        if (await whose.IdAsync(ListAsync) is not { } baby) return url;
        if (body?.Descriptor.FindFieldByName("baby_id") is not { } field) return $"{url}{(url.Contains('?', StringComparison.Ordinal) ? '&' : '?')}baby_id={baby}";
        field.Accessor.SetValue(body, baby);
        return url;
    }

    private async Task<IReadOnlyList<Baby>> ListAsync() => (await base.SendAsync<ListBabiesResponse>(HttpMethod.Get, At + "babies", null, default)).Babies;

    /// <summary>Every child, those put away too, in the order they're shown. Asked once for a request.</summary>
    public Task<IReadOnlyList<Baby>> BabiesAsync() => whose.AllAsync(ListAsync);

    /// <summary>For a form to carry. Sent without one and refused, it's the only child there is, or it stays without.</summary>
    public async Task<int?> WhoseAsync() => await whose.IdAsync(ListAsync) ?? (await BabiesAsync() is [var one] ? one.Id : null);

    /// <summary>What was sent doesn't say which of several, or says one who has been removed since: there's no child to show anything of.</summary>
    public async Task<bool> NobodysAsync() => await WhoseAsync() is var baby && await BabiesAsync() is var all && (baby is { } id ? all.All(b => b.Id != id) : all.Count > 1);

    /// <summary>For what goes child by child.</summary>
    public IDisposable Only(Baby baby) => whose.Only(baby.Id);

    /// <summary>The child a page is about, for its script to ask again about the same one. Null until something has been asked.</summary>
    public int? Baby => whose.Known;

    /// <summary>The child, when there's more than one to tell apart. One who's put away counts: their records are still here, and may be what's shown.</summary>
    public async Task<int?> OneOfSeveralAsync() => (await BabiesAsync()).Count > 1 ? await WhoseAsync() : null;

    /// <summary>For the end of an address, when it has to say which.</summary>
    public async Task<string> AddressAsync() => await OneOfSeveralAsync() is { } baby ? $"{CurrentBaby.Field}={baby}" : "";

    /// <summary>To a page of the same child's: another tab may have gone on to another since.</summary>
    public async Task<string> ToAsync(string address) => await AddressAsync() is { Length: > 0 } which ? $"{address}{(address.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{which}" : address;

    /// <summary>For a form that only looks, to carry. Known once the page has been answered.</summary>
    public int? OneOfSeveral => whose.OneOfSeveral;

    /// <summary>The same for a link, once the page has been answered about its child, which it has when there's anything to draw.</summary>
    public string To(string address)
    {
        // One that says already, or that isn't Feeding's own, is left as it is.
        if (whose.OneOfSeveral is not { } baby || !address.StartsWith("/feeding", StringComparison.Ordinal) || address.Contains($"?{CurrentBaby.Field}=", StringComparison.Ordinal) || address.Contains($"&{CurrentBaby.Field}=", StringComparison.Ordinal)) return address;
        var (path, part) = address.Split('#', 2) is [var before, var after] ? (before, "#" + after) : (address, "");
        return $"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{CurrentBaby.Field}={baby}{part}";
    }

    /// <summary>What the child is called where it has to be said, or nothing.</summary>
    public async Task<string> NameAsync() => await OneOfSeveralAsync() is { } id && await BabiesAsync() is var all && all.FirstOrDefault(b => b.Id == id) is { } baby ? Words.Name(all, baby) + (baby.PutAway ? ", put away" : "") : "";

    public async Task<IReadOnlyList<Baby>> BabiesWithDeletedAsync(CancellationToken ct) => (await base.SendAsync<ListBabiesResponse>(HttpMethod.Get, At + "babies?show_deleted=true", null, ct)).Babies;
    public Task<Baby> AddAsync(Baby baby, CancellationToken ct) => base.SendAsync<Baby>(HttpMethod.Post, At + "babies", baby, ct);
    public Task DeleteBabyAsync(int id, CancellationToken ct) => base.SendAsync<DeleteBabyResponse>(HttpMethod.Delete, $"{At}babies/{id}", null, ct);
    public Task<Baby> RestoreBabyAsync(int id, CancellationToken ct) => base.SendAsync<Baby>(HttpMethod.Post, $"{At}babies/{id}:restore", null, ct);

    public Task<GetTodayResponse> TodayAsync(string zone, CancellationToken ct) => SendAsync<GetTodayResponse>(HttpMethod.Get, $"{At}today?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    /// <summary>However long ago it was, and nothing else of the day.</summary>
    public async Task<Feed?> LastFeedAsync(CancellationToken ct) => (await SendAsync<ListFeedsResponse>(HttpMethod.Get, At + "feeds?latest=1", null, ct)).Feeds.FirstOrDefault();
    public async Task<IReadOnlyList<TimelineEntry>> TimelineAsync(DateOnly from, DateOnly to, string zone, bool deleted, CancellationToken ct) =>
        (await TimelineAnswerAsync(from, to, zone, deleted, ct)).Entries;
    public Task<ListTimelineResponse> TimelineAnswerAsync(DateOnly from, DateOnly to, string zone, bool deleted, CancellationToken ct) =>
        SendAsync<ListTimelineResponse>(HttpMethod.Get, $"{At}timeline?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&time_zone={Uri.EscapeDataString(zone)}{(deleted ? "&show_deleted=true" : "")}", null, ct);

    public async Task<IReadOnlyList<Medicine>> MedicinesAsync(CancellationToken ct) => (await SendAsync<ListMedicinesResponse>(HttpMethod.Get, At + "medicines", null, ct)).Medicines;

    /// <summary><paramref name="onlyIfDue"/> is about its vitamin D, as for a dose.</summary>
    public Task<Feed> AddAsync(Feed feed, CancellationToken ct, bool onlyIfDue = false, DateTime? logged = null) =>
        SendAsync<Feed>(HttpMethod.Post, $"{At}feeds?only_if_due={(onlyIfDue ? "true" : "false")}{Logged(logged)}", feed, ct);
    public Task<Nappy> AddAsync(Nappy nappy, CancellationToken ct, DateTime? logged = null) => SendAsync<Nappy>(HttpMethod.Post, $"{At}nappies?{Logged(logged).TrimStart('&')}".TrimEnd('?'), nappy, ct);
    private static string Logged(DateTime? at) => at is { } t ? "&logged_time=" + Iso(t) : "";
    public Task<Sleep> AddAsync(Sleep sleep, CancellationToken ct) => SendAsync<Sleep>(HttpMethod.Post, At + "sleeps", sleep, ct);
    /// <summary><paramref name="onlyIfDue"/>: refused, for "only_if_due", when it's too soon or over the most.</summary>
    public Task<Dose> AddAsync(Dose dose, CancellationToken ct, bool onlyIfDue = false) => SendAsync<Dose>(HttpMethod.Post, At + (onlyIfDue ? "doses?only_if_due=true" : "doses"), dose, ct);
    public Task<GetDoseCheckResponse> DoseCheckAsync(int medicine, DateTime? at, CancellationToken ct, int but = 0) => SendAsync<GetDoseCheckResponse>(HttpMethod.Get, $"{At}doses:check?medicine_id={medicine}{(but > 0 ? $"&but_id={but}" : "")}{(at is { } t ? "&time=" + Iso(t) : "")}", null, ct);
    /// <param name="but">The feed it's on already.</param>
    public Task<GetDoseCheckResponse> VitaminDCheckAsync(DateTime? at, CancellationToken ct, int but = 0) => SendAsync<GetDoseCheckResponse>(HttpMethod.Get, $"{At}doses:check?vitamin_d=true{(but > 0 ? $"&but_id={but}" : "")}{(at is { } t ? "&time=" + Iso(t) : "")}", null, ct);
    public Task<GetDoseCheckResponse> DoseCheckAsync(Guid client, CancellationToken ct) => SendAsync<GetDoseCheckResponse>(HttpMethod.Get, $"{At}doses:check?client_id={client}", null, ct);
    public Task<Measurement> AddAsync(Measurement measured, CancellationToken ct) => SendAsync<Measurement>(HttpMethod.Post, At + "measurements", measured, ct);
    public Task<Event> AddAsync(Event happened, CancellationToken ct) => SendAsync<Event>(HttpMethod.Post, At + "events", happened, ct);
    public async Task<IReadOnlyList<Event>> EventsAsync(string words, CancellationToken ct) => (await SendAsync<ListEventsResponse>(HttpMethod.Get, $"{At}events?query={Uri.EscapeDataString(words)}", null, ct)).Events;
    public async Task<IReadOnlyList<Event>> EventsAsync(CancellationToken ct) => (await SendAsync<ListEventsResponse>(HttpMethod.Get, $"{At}events?all_time=true", null, ct)).Events;
    /// <summary><paramref name="also"/>: other children who have it too.</summary>
    public Task<Medicine> AddAsync(Medicine medicine, CancellationToken ct, IReadOnlyList<int>? also = null) =>
        SendAsync<Medicine>(HttpMethod.Post, At + "medicines" + (also is { Count: > 0 } ? "?" + string.Join('&', also.Select(id => $"also_baby_ids={id}")) : ""), medicine, ct);
    public async Task<IReadOnlyList<Medicine>> MedicinesWithDeletedAsync(CancellationToken ct) => (await SendAsync<ListMedicinesResponse>(HttpMethod.Get, At + "medicines?show_deleted=true", null, ct)).Medicines;

    /// <summary>A list of records from an instant until now: 92 days at most.</summary>
    public Task<T> SinceAsync<T>(string list, DateTime from, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Get, $"{At}{list}?from={Iso(from)}", null, ct);
    public Task<GetVitaminDResponse> VitaminDAsync(string zone, CancellationToken ct) => SendAsync<GetVitaminDResponse>(HttpMethod.Get, $"{At}vitamin-d?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    public Task<GetRoomResponse> RoomAsync(CancellationToken ct) => SendAsync<GetRoomResponse>(HttpMethod.Get, At + "room", null, ct);
    public Task<FormulaGuide> FormulaAsync(double? weight, int? months, string zone, CancellationToken ct) => SendAsync<FormulaGuide>(HttpMethod.Get,
        FormattableString.Invariant($"{At}formula-guide?time_zone={Uri.EscapeDataString(zone)}{(weight is null ? "" : FormattableString.Invariant($"&weight_kg={weight}"))}{(months is null ? "" : $"&age_months={months}")}"), null, ct);
    public Task<T> BetweenAsync<T>(string list, DateTime from, DateTime to, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Get, $"{At}{list}?from={Iso(from)}&to={Iso(to)}", null, ct);
    public Task<ListDaysResponse> ChartDaysAsync(DateOnly first, DateOnly last, string zone, CancellationToken ct) => ChartAsync<ListDaysResponse>("days", first, last, zone, ct);
    public Task<ListDoseDaysResponse> ChartDosesAsync(DateOnly first, DateOnly last, string zone, CancellationToken ct) => ChartAsync<ListDoseDaysResponse>("doses", first, last, zone, ct);
    public Task<ListRoomTemperaturesResponse> ChartRoomAsync(DateOnly first, DateOnly last, string zone, CancellationToken ct) => ChartAsync<ListRoomTemperaturesResponse>("room", first, last, zone, ct);
    public Task<ListSolidsWeeksResponse> ChartSolidsAsync(DateOnly first, DateOnly last, CancellationToken ct) => SendAsync<ListSolidsWeeksResponse>(HttpMethod.Get, $"{At}charts/solids?first={first:yyyy-MM-dd}&last={last:yyyy-MM-dd}", null, ct);
    public Task<GetForecastResponse> ForecastAsync(string zone, CancellationToken ct) => SendAsync<GetForecastResponse>(HttpMethod.Get, $"{At}charts/forecast?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    public Task<GetGrowthResponse> GrowthAsync(string zone, CancellationToken ct) => SendAsync<GetGrowthResponse>(HttpMethod.Get, $"{At}charts/growth?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    private Task<T> ChartAsync<T>(string of, DateOnly first, DateOnly last, string zone, CancellationToken ct) where T : IMessage, new() =>
        SendAsync<T>(HttpMethod.Get, $"{At}charts/{of}?first={first:yyyy-MM-dd}&last={last:yyyy-MM-dd}&time_zone={Uri.EscapeDataString(zone)}", null, ct);

    public Task<FormulaSettings> ChangeAsync(FormulaSettings settings, CancellationToken ct) => SendAsync<FormulaSettings>(HttpMethod.Put, At + "formula-guide/settings", settings, ct);

    private static string Iso(DateTime utc) => Uri.EscapeDataString(utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Every kind that's logged here is read, changed, deleted and restored the same way.</summary>
    /// <param name="deleted">One that's been deleted too, of what's logged.</param>
    public Task<T> GetAsync<T>(string kind, int id, CancellationToken ct, bool deleted = false) where T : IMessage, new() => SendAsync<T>(HttpMethod.Get, One(kind, id) + (deleted ? "?show_deleted=true" : ""), null, ct);
    public Task DeleteAsync(string kind, int id, CancellationToken ct) => SendAsync<Google.Protobuf.WellKnownTypes.Empty>(HttpMethod.Delete, One(kind, id), null, ct);
    public Task RestoreAsync(string kind, int id, CancellationToken ct) => SendAsync<Google.Protobuf.WellKnownTypes.Empty>(HttpMethod.Post, One(kind, id) + ":restore", null, ct);
    /// <summary>The zone decides which day a changed time falls on.</summary>
    public Task ChangeAsync<T>(string kind, int id, T record, string zone, CancellationToken ct) where T : IMessage, new() =>
        PutAsync<T>(One(kind, id) + (kind is "solids" or "meal" or "reaction" ? $"?time_zone={Uri.EscapeDataString(zone)}" : ""), record, ct);
    /// <summary>A dose, or a feed or nappy with vitamin D, refused under only_if_due when it would be too soon where it's moved to.</summary>
    public Task ChangeIfDueAsync<T>(string kind, int id, T record, CancellationToken ct) where T : IMessage, new() => PutAsync<T>(One(kind, id) + "?only_if_due=true", record, ct);
    /// <param name="also">Other children to plan it for too.</param>
    /// <param name="yes">What they've reacted to and it's to be planned anyway, as the refusal gave it.</param>
    public Task SetPlanAsync(PlannedMeal planned, CancellationToken ct, IEnumerable<int>? also = null, IEnumerable<string>? yes = null)
    {
        var more = string.Join('&', (also ?? []).Select(id => $"also_for={id}").Concat((yes ?? []).Select(y => $"also_if_reacted={Uri.EscapeDataString(y)}")));
        return PutAsync<PlannedMeal>(At + "plans" + (more.Length > 0 ? "?" + more : ""), planned, ct);
    }

    public async Task<IReadOnlyList<Food>> FoodsAsync(string zone, CancellationToken ct, bool deleted = false) =>
        (await SendAsync<ListFoodsResponse>(HttpMethod.Get, $"{At}foods?time_zone={Uri.EscapeDataString(zone)}{(deleted ? "&show_deleted=true" : "")}", null, ct)).Foods;
    public Task<Food> FoodAsync(int id, string zone, CancellationToken ct) => SendAsync<Food>(HttpMethod.Get, $"{One("food", id)}?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    public async Task<IReadOnlyList<FoodKind>> FoodKindsAsync(CancellationToken ct) => (await SendAsync<ListFoodKindsResponse>(HttpMethod.Get, At + "food-kinds", null, ct)).Kinds;
    public async Task<IReadOnlyList<FirstFood>> FirstFoodsAsync(CancellationToken ct) => (await base.SendAsync<ListFirstFoodsResponse>(HttpMethod.Get, At + "first-foods", null, ct)).Foods;
    public async Task<IReadOnlyList<string>> AddFirstFoodsAsync(IEnumerable<string> names, CancellationToken ct) =>
        (await base.SendAsync<AddFirstFoodsResponse>(HttpMethod.Post, At + "first-foods:add", new AddFirstFoodsRequest { Names = { names } }, ct)).Added;
    public async Task<IReadOnlyList<Allergen>> AllergensAsync(string zone, CancellationToken ct) => (await SendAsync<ListAllergensResponse>(HttpMethod.Get, $"{At}allergens?time_zone={Uri.EscapeDataString(zone)}", null, ct)).Allergens;
    public async Task<IReadOnlyList<Meal>> MealsAsync(CancellationToken ct, bool deleted = false) => (await SendAsync<ListMealsResponse>(HttpMethod.Get, $"{At}meals{(deleted ? "?show_deleted=true" : "")}", null, ct)).Meals;
    public Task<ListMilksResponse> MilksAsync(CancellationToken ct) => SendAsync<ListMilksResponse>(HttpMethod.Get, $"{At}milks", null, ct);

    public async Task<IReadOnlyList<Serving>> ServingsAsync(DateOnly first, DateOnly last, CancellationToken ct, bool withMilk = false) => (await SendAsync<ListServingsResponse>(HttpMethod.Get, $"{At}servings?first={first:yyyy-MM-dd}&last={last:yyyy-MM-dd}{(withMilk ? "&with_milk=true" : "")}", null, ct)).Servings;
    public async Task<IReadOnlyList<PlannedMeal>> PlanAsync(DateOnly first, DateOnly last, CancellationToken ct) => (await SendAsync<ListPlannedMealsResponse>(HttpMethod.Get, $"{At}plans?first={first:yyyy-MM-dd}&last={last:yyyy-MM-dd}", null, ct)).PlannedMeals;
    public async Task<IReadOnlyList<Reaction>> ReactionsAsync(CancellationToken ct) => (await SendAsync<ListReactionsResponse>(HttpMethod.Get, At + "reactions", null, ct)).Reactions;
    public async Task<IReadOnlyList<Serving>> AddAsync(CreateServingsRequest sitting, CancellationToken ct) => (await AddForAllAsync(sitting, ct)).Servings;
    /// <summary>With what was made for each of the others it's also for.</summary>
    public Task<CreateServingsResponse> AddForAllAsync(CreateServingsRequest sitting, CancellationToken ct) => SendAsync<CreateServingsResponse>(HttpMethod.Post, At + "servings", sitting, ct);
    /// <summary>Everything eaten along with a serving, which is named as food-12 or meal-7.</summary>
    public Task<Sitting> SittingAsync(string serving, CancellationToken ct) => SendAsync<Sitting>(HttpMethod.Get, Sat(serving), null, ct);
    public Task<Sitting> ChangeAsync(UpdateSittingRequest sitting, CancellationToken ct) => PutAsync<Sitting>(Sat(sitting.Id), sitting, ct);
    public Task DeleteSittingAsync(string serving, CancellationToken ct) => SendAsync<Google.Protobuf.WellKnownTypes.Empty>(HttpMethod.Delete, Sat(serving), null, ct);
    public Task<Sitting> RestoreSittingAsync(string serving, CancellationToken ct) => SendAsync<Sitting>(HttpMethod.Post, Sat(serving) + ":restore", null, ct);
    private static string Sat(string serving) => $"{At}sittings/{Uri.EscapeDataString(serving)}";
    public Task<Reaction> AddAsync(Reaction reaction, string zone, CancellationToken ct) => SendAsync<Reaction>(HttpMethod.Post, $"{At}reactions?time_zone={Uri.EscapeDataString(zone)}", reaction, ct);
    public Task<Food> AddAsync(Food food, CancellationToken ct) => SendAsync<Food>(HttpMethod.Post, At + "foods", food, ct);
    public Task<Meal> AddAsync(Meal meal, CancellationToken ct) => SendAsync<Meal>(HttpMethod.Post, At + "meals", meal, ct);

    private async Task<T> PutAsync<T>(string path, IMessage record, CancellationToken ct) where T : IMessage, new()
    {
        try
        {
            return await SendAsync<T>(HttpMethod.Put, path, record, ct);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Conflict)
        {
            throw new ApiChangedException();
        }
    }

    /// <summary>The child's own details have no number: they're of whichever child the call is about.</summary>
    private static string One(string kind, int id) => kind == "baby" ? At + "baby" : At + kind switch
    {
        "feed" => "feeds/", "nappy" => "nappies/", "sleep" => "sleeps/", "dose" => "doses/", "measurement" => "measurements/", "event" => "events/", "medicine" => "medicines/", "reaction" => "reactions/",
        // A food or a meal as it was given, and then as something to give.
        "solids" => "servings/food-", "meal" => "servings/meal-", "food" => "foods/", "recipe" => "meals/", "lumen" => "lumen/conversations/", _ => throw new ApiNotFoundException(),
    } + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public Task<Sleep> StartSleepAsync(StartSleepRequest start, CancellationToken ct) => SendAsync<Sleep>(HttpMethod.Post, At + "sleeps:start", start, ct);
    public Task<Sleep> EndSleepAsync(int id, Google.Protobuf.WellKnownTypes.Timestamp? at, CancellationToken ct, string startedAs = "") =>
        SendAsync<Sleep>(HttpMethod.Post, $"{At}sleeps/{id}:end?start_client_id={Uri.EscapeDataString(startedAs)}{(at is null ? "" : "&end_time=" + Iso(at.ToDateTime()))}", null, ct);

    public async Task<(byte[] Data, string Type)> ExportAsync(FileKind kind, string first, string last, string zone, CancellationToken ct)
    {
        var url = await ForAsync($"{At}files/export?kind={(int)kind}&first={Uri.EscapeDataString(first)}&last={Uri.EscapeDataString(last)}&time_zone={Uri.EscapeDataString(zone)}");
        using var response = await files.GetAsync(url, ct);
        // What it refuses is said as for any other call.
        if (!response.IsSuccessStatusCode) await base.SendAsync<Google.Protobuf.WellKnownTypes.Empty>(HttpMethod.Get, url, null, ct);
        return (await response.Content.ReadAsByteArrayAsync(ct), response.Content.Headers.ContentType?.MediaType ?? "");
    }

    public Task<GetExportCountsResponse> ExportCountsAsync(string first, string last, string zone, CancellationToken ct) =>
        SendAsync<GetExportCountsResponse>(HttpMethod.Get, $"{At}files/counts?first={Uri.EscapeDataString(first)}&last={Uri.EscapeDataString(last)}&time_zone={Uri.EscapeDataString(zone)}", null, ct);

    public Task<GetRecordsKeptResponse> RecordsKeptAsync(CancellationToken ct, int only = 0) => SendAsync<GetRecordsKeptResponse>(HttpMethod.Get, At + "files/kept" + (only == 0 ? "" : $"?only_baby_id={only}"), null, ct);

    public Task<ClearDeletedResponse> ClearDeletedAsync(string confirm, Google.Protobuf.WellKnownTypes.Timestamp? before, int only, CancellationToken ct) =>
        SendAsync<ClearDeletedResponse>(HttpMethod.Post, At + "files:clearDeleted", new ClearDeletedRequest { OnlyBabyId = only, Confirm = confirm, DeletedBefore = before }, ct);

    public async Task<ImportRecordsResponse> ImportAsync(byte[] file, bool save, string zone, CancellationToken ct)
    {
        using var content = new ByteArrayContent(file) { Headers = { ContentType = new("application/octet-stream") } };
        using var response = await files.PostAsync(await ForAsync($"{At}files:import?save={(save ? "true" : "false")}&time_zone={Uri.EscapeDataString(zone)}"), content, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized: throw new ApiUnauthorizedException();
            case HttpStatusCode.Forbidden: throw new ApiForbiddenException();
            case HttpStatusCode.NotFound: throw new ApiNotFoundException();
            case HttpStatusCode.BadRequest: throw new ApiValidationException(System.Text.Json.Nodes.JsonNode.Parse(text)?["message"]?.GetValue<string>() ?? "That file can't be read.", new Dictionary<string, string>());
        }

        response.EnsureSuccessStatusCode();
        return JsonParser.Default.Parse<ImportRecordsResponse>(text);
    }

    public Task<GetLumenResponse> LumenAsync(CancellationToken ct) => SendAsync<GetLumenResponse>(HttpMethod.Get, At + "lumen", null, ct);
    public Task<GetLumenPreviewResponse> LumenPreviewAsync(LumenSubject about, string zone, CancellationToken ct) =>
        SendAsync<GetLumenPreviewResponse>(HttpMethod.Get, $"{At}lumen/preview?time_zone={Uri.EscapeDataString(zone)}&subject.range={(int)about.Range}&subject.day={Uri.EscapeDataString(about.Day)}&subject.label={Uri.EscapeDataString(about.Label)}&subject.until={Uri.EscapeDataString(about.Until)}&subject.chart={Uri.EscapeDataString(about.Chart)}", null, ct);
    public Task<ListConversationsResponse> ConversationsAsync(string words, CancellationToken ct) => SendAsync<ListConversationsResponse>(HttpMethod.Get, $"{At}lumen/conversations?query={Uri.EscapeDataString(words)}", null, ct);
    public Task<Conversation> ConversationAsync(int id, string zone, CancellationToken ct) => SendAsync<Conversation>(HttpMethod.Get, $"{One("lumen", id)}?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    public Task<Conversation> AskAsync(AskRequest question, CancellationToken ct) => SendAsync<Conversation>(HttpMethod.Post, At + "lumen:ask", question, ct);
    public Task PinAsync(int id, bool pinned, CancellationToken ct) => SendAsync<PinConversationResponse>(HttpMethod.Post, One("lumen", id) + ":pin", new PinConversationRequest { Pinned = pinned }, ct);
    public Task<LumenDraft> ConfirmAsync(int draft, IEnumerable<int> rows, string zone, CancellationToken ct) =>
        SendAsync<LumenDraft>(HttpMethod.Post, $"{At}lumen/drafts/{draft}:confirm", new ConfirmDraftRequest { Rows = { rows }, TimeZone = zone }, ct);
}
