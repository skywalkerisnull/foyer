using System.Net;
using Feeding.Contracts.V1;
using Foyer;
using Google.Protobuf;

namespace Feeding.Module.Web;

/// <summary>The record has changed since it was read.</summary>
public sealed class ApiChangedException() : Exception("The record has changed since it was read.");

/// <summary>The API, for Feeding's own pages: the same routes any other client uses.</summary>
public sealed class FeedingClient(HttpClient http) : ApiClient(http)
{
    private const string At = "feeding/v1/";

    public Task<GetTodayResponse> TodayAsync(string zone, CancellationToken ct) => SendAsync<GetTodayResponse>(HttpMethod.Get, $"{At}today?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    public async Task<IReadOnlyList<TimelineEntry>> TimelineAsync(DateOnly from, DateOnly to, string zone, bool deleted, CancellationToken ct) =>
        (await SendAsync<ListTimelineResponse>(HttpMethod.Get, $"{At}timeline?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&time_zone={Uri.EscapeDataString(zone)}{(deleted ? "&show_deleted=true" : "")}", null, ct)).Entries;

    public async Task<IReadOnlyList<Medicine>> MedicinesAsync(CancellationToken ct) => (await SendAsync<ListMedicinesResponse>(HttpMethod.Get, At + "medicines", null, ct)).Medicines;

    public Task<Feed> AddAsync(Feed feed, CancellationToken ct) => SendAsync<Feed>(HttpMethod.Post, At + "feeds", feed, ct);
    public Task<Nappy> AddAsync(Nappy nappy, CancellationToken ct) => SendAsync<Nappy>(HttpMethod.Post, At + "nappies", nappy, ct);
    public Task<Sleep> AddAsync(Sleep sleep, CancellationToken ct) => SendAsync<Sleep>(HttpMethod.Post, At + "sleeps", sleep, ct);
    public Task<Dose> AddAsync(Dose dose, CancellationToken ct) => SendAsync<Dose>(HttpMethod.Post, At + "doses", dose, ct);
    public Task<Measurement> AddAsync(Measurement measured, CancellationToken ct) => SendAsync<Measurement>(HttpMethod.Post, At + "measurements", measured, ct);
    public Task<Event> AddAsync(Event happened, CancellationToken ct) => SendAsync<Event>(HttpMethod.Post, At + "events", happened, ct);
    public async Task<IReadOnlyList<Event>> EventsAsync(string words, CancellationToken ct) => (await SendAsync<ListEventsResponse>(HttpMethod.Get, $"{At}events?query={Uri.EscapeDataString(words)}", null, ct)).Events;
    public Task<Medicine> AddAsync(Medicine medicine, CancellationToken ct) => SendAsync<Medicine>(HttpMethod.Post, At + "medicines", medicine, ct);
    public async Task<IReadOnlyList<Medicine>> MedicinesWithDeletedAsync(CancellationToken ct) => (await SendAsync<ListMedicinesResponse>(HttpMethod.Get, At + "medicines?show_deleted=true", null, ct)).Medicines;

    /// <summary>A list of records from an instant until now: 92 days at most.</summary>
    public Task<T> SinceAsync<T>(string list, DateTime from, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Get, $"{At}{list}?from={Iso(from)}", null, ct);
    public Task<GetVitaminDResponse> VitaminDAsync(string zone, CancellationToken ct) => SendAsync<GetVitaminDResponse>(HttpMethod.Get, $"{At}vitamin-d?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    public Task<FormulaGuide> FormulaAsync(double? weight, int? months, string zone, CancellationToken ct) => SendAsync<FormulaGuide>(HttpMethod.Get,
        FormattableString.Invariant($"{At}formula-guide?time_zone={Uri.EscapeDataString(zone)}{(weight is null ? "" : FormattableString.Invariant($"&weight_kg={weight}"))}{(months is null ? "" : $"&age_months={months}")}"), null, ct);
    public Task<T> BetweenAsync<T>(string list, DateTime from, DateTime to, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Get, $"{At}{list}?from={Iso(from)}&to={Iso(to)}", null, ct);
    public Task<ListDaysResponse> ChartDaysAsync(DateOnly first, DateOnly last, string zone, CancellationToken ct) => ChartAsync<ListDaysResponse>("days", first, last, zone, ct);
    public Task<ListDoseDaysResponse> ChartDosesAsync(DateOnly first, DateOnly last, string zone, CancellationToken ct) => ChartAsync<ListDoseDaysResponse>("doses", first, last, zone, ct);
    public Task<ListRoomTemperaturesResponse> ChartRoomAsync(DateOnly first, DateOnly last, string zone, CancellationToken ct) => ChartAsync<ListRoomTemperaturesResponse>("room", first, last, zone, ct);
    public Task<ListSolidsWeeksResponse> ChartSolidsAsync(DateOnly first, DateOnly last, CancellationToken ct) => SendAsync<ListSolidsWeeksResponse>(HttpMethod.Get, $"{At}charts/solids?first={first:yyyy-MM-dd}&last={last:yyyy-MM-dd}", null, ct);
    public Task<GetGrowthResponse> GrowthAsync(string zone, CancellationToken ct) => SendAsync<GetGrowthResponse>(HttpMethod.Get, $"{At}charts/growth?time_zone={Uri.EscapeDataString(zone)}", null, ct);
    private Task<T> ChartAsync<T>(string of, DateOnly first, DateOnly last, string zone, CancellationToken ct) where T : IMessage, new() =>
        SendAsync<T>(HttpMethod.Get, $"{At}charts/{of}?first={first:yyyy-MM-dd}&last={last:yyyy-MM-dd}&time_zone={Uri.EscapeDataString(zone)}", null, ct);

    public Task<FormulaSettings> ChangeAsync(FormulaSettings settings, CancellationToken ct) => SendAsync<FormulaSettings>(HttpMethod.Put, At + "formula-guide/settings", settings, ct);

    private static string Iso(DateTime utc) => Uri.EscapeDataString(utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Every kind that's logged here is read, changed, deleted and restored the same way.</summary>
    public Task<T> GetAsync<T>(string kind, int id, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Get, One(kind, id), null, ct);
    public Task DeleteAsync(string kind, int id, CancellationToken ct) => SendAsync<Google.Protobuf.WellKnownTypes.Empty>(HttpMethod.Delete, One(kind, id), null, ct);
    public Task RestoreAsync(string kind, int id, CancellationToken ct) => SendAsync<Google.Protobuf.WellKnownTypes.Empty>(HttpMethod.Post, One(kind, id) + ":restore", null, ct);
    public async Task ChangeAsync<T>(string kind, int id, T record, CancellationToken ct) where T : IMessage, new()
    {
        try
        {
            await SendAsync<T>(HttpMethod.Put, One(kind, id), record, ct);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Conflict)
        {
            throw new ApiChangedException();
        }
    }

    private static string One(string kind, int id) => At + kind switch { "feed" => "feeds", "nappy" => "nappies", "sleep" => "sleeps", "dose" => "doses", "measurement" => "measurements", "event" => "events", "medicine" => "medicines", _ => throw new ApiNotFoundException() } + "/" + id;

    public Task<Sleep> StartSleepAsync(StartSleepRequest start, CancellationToken ct) => SendAsync<Sleep>(HttpMethod.Post, At + "sleeps:start", start, ct);
    public Task<Sleep> EndSleepAsync(int id, Google.Protobuf.WellKnownTypes.Timestamp? at, CancellationToken ct) =>
        SendAsync<Sleep>(HttpMethod.Post, $"{At}sleeps/{id}:end{(at is null ? "" : "?end_time=" + Iso(at.ToDateTime()))}", null, ct);
}
