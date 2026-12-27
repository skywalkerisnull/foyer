using System.Net;
using System.Security.Cryptography;
using Google.Protobuf;
using Tablinum.Contracts.Things.V1;
using Tablinum.Contracts.Upkeep.V1;

namespace Tablinum.Web;

/// <summary>A paper's file as the API gives it.</summary>
public sealed record PaperFile(byte[] Content, string Type, string Disposition);

/// <summary>Tablinum's API, for its own pages and assistants' tools: the routes any other client uses, called as the person asking.</summary>
public sealed class TablinumClient(HttpClient http) : ApiClient(http)
{
    private const string Root = "tablinum/v1/";
    // The base answers in messages; a paper is a file.
    private readonly HttpClient files = http;

    public async Task<IReadOnlyList<Thing>> ThingsAsync(CancellationToken ct) => (await GetAsync<ListThingsResponse>("things", ct)).Things;
    public Task<Thing> ThingAsync(string id, CancellationToken ct) => GetAsync<Thing>($"things/{Of(id)}", ct);
    public Task<Thing> SaveAsync(Thing thing, CancellationToken ct) => SaveAsync("things", thing.Id, thing, ct);
    public Task DeleteThingAsync(string id, CancellationToken ct) => SendAsync<DeleteThingResponse>(HttpMethod.Delete, $"{Root}things/{Of(id)}", null, ct);

    public async Task<IReadOnlyList<Paper>> PapersAsync(CancellationToken ct) => (await GetAsync<ListPapersResponse>("papers", ct)).Papers;
    /// <summary>Sends the file as it's read, so none of it is held here.</summary>
    public async Task<Paper> AddPaperAsync(AddPaperRequest paper, Stream file, CancellationToken ct)
    {
        using var body = new PaperBody(paper, file);
        return await SendContentAsync<Paper>(HttpMethod.Post, $"{Root}things/{Of(paper.ThingId)}/papers", body, ct);
    }
    public Task DeletePaperAsync(string id, CancellationToken ct) => SendAsync<DeletePaperResponse>(HttpMethod.Delete, $"{Root}papers/{Of(id)}", null, ct);

    public async Task<PaperFile> PaperFileAsync(string id, CancellationToken ct)
    {
        using var answer = await files.GetAsync(new Uri($"{Root}papers/{Of(id)}/file", UriKind.Relative), ct);
        switch (answer.StatusCode)
        {
            case HttpStatusCode.Unauthorized: throw new ApiUnauthorizedException();
            case HttpStatusCode.Forbidden: throw new ApiForbiddenException();
            case HttpStatusCode.NotFound: throw new ApiNotFoundException();
        }

        answer.EnsureSuccessStatusCode();
        return new PaperFile(await answer.Content.ReadAsByteArrayAsync(ct), answer.Content.Headers.ContentType?.MediaType ?? "application/octet-stream", answer.Content.Headers.ContentDisposition?.ToString() ?? "attachment");
    }

    public Task<GetOverviewResponse> OverviewAsync(CancellationToken ct) => GetAsync<GetOverviewResponse>("overview", ct);
    /// <summary>Every job, one thing's, or those due between two days (YYYY-MM-DD).</summary>
    public async Task<IReadOnlyList<Job>> JobsAsync(CancellationToken ct, string? thing = null, string? from = null, string? to = null) =>
        (await GetAsync<ListJobsResponse>("jobs" + Query(("thingId", thing), ("dueFrom", from), ("dueTo", to)), ct)).Jobs;
    public Task<Job> JobAsync(string id, CancellationToken ct) => GetAsync<Job>($"jobs/{Of(id)}", ct);
    public Task<Job> SaveAsync(Job job, CancellationToken ct) => SaveAsync("jobs", job.Id, job, ct);
    public Task DeleteJobAsync(string id, CancellationToken ct) => SendAsync<DeleteJobResponse>(HttpMethod.Delete, $"{Root}jobs/{Of(id)}", null, ct);
    public Task<FinishJobResponse> FinishAsync(FinishJobRequest done, CancellationToken ct) => SendAsync<FinishJobResponse>(HttpMethod.Post, $"{Root}jobs/{Of(done.Id)}:finish", done, ct);

    public async Task<IReadOnlyList<Work>> WorkAsync(CancellationToken ct, string? thing = null, string? job = null, string? trade = null, int limit = 0) =>
        (await GetAsync<ListWorkResponse>("work" + Query(("thingId", thing), ("jobId", job), ("tradeId", trade), ("limit", limit == 0 ? null : limit.ToString(System.Globalization.CultureInfo.InvariantCulture))), ct)).Work;
    public Task<Work> RecordAsync(Work work, CancellationToken ct) => SendAsync<Work>(HttpMethod.Post, Root + "work", work, ct);
    public Task DeleteWorkAsync(string id, CancellationToken ct) => SendAsync<DeleteWorkResponse>(HttpMethod.Delete, $"{Root}work/{Of(id)}", null, ct);
    public async Task<IReadOnlyList<Person>> PeopleAsync(CancellationToken ct) => (await GetAsync<ListPeopleResponse>("people", ct)).People;

    public async Task<IReadOnlyList<Consumable>> ConsumablesAsync(CancellationToken ct) => (await GetAsync<ListConsumablesResponse>("consumables", ct)).Consumables;
    public Task<Consumable> SaveAsync(Consumable one, CancellationToken ct) => SaveAsync("consumables", one.Id, one, ct);
    public Task<Consumable> CountAsync(CountConsumableRequest count, CancellationToken ct) => SendAsync<Consumable>(HttpMethod.Post, $"{Root}consumables/{Of(count.Id)}:count", count, ct);
    public Task DeleteConsumableAsync(string id, CancellationToken ct) => SendAsync<DeleteConsumableResponse>(HttpMethod.Delete, $"{Root}consumables/{Of(id)}", null, ct);

    public async Task<IReadOnlyList<Trade>> TradesAsync(CancellationToken ct) => (await GetAsync<ListTradesResponse>("trades", ct)).Trades;
    public Task<Trade> SaveAsync(Trade trade, CancellationToken ct) => SaveAsync("trades", trade.Id, trade, ct);
    public Task DeleteTradeAsync(string id, CancellationToken ct) => SendAsync<DeleteTradeResponse>(HttpMethod.Delete, $"{Root}trades/{Of(id)}", null, ct);

    private static string Of(string id) => Uri.EscapeDataString(id);
    private static string Query(params (string Name, string? Value)[] parts) => string.Concat(parts.Where(p => !string.IsNullOrEmpty(p.Value)).Select((p, n) => $"{(n == 0 ? '?' : '&')}{p.Name}={Uri.EscapeDataString(p.Value!)}"));
    private Task<T> GetAsync<T>(string path, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Get, Root + path, null, ct);
    /// <summary>Added without an id, replaced with one.</summary>
    private Task<T> SaveAsync<T>(string path, string id, T one, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(id.Length == 0 ? HttpMethod.Post : HttpMethod.Put, Root + path + (id.Length == 0 ? "" : "/" + Of(id)), one, ct);
}

/// <summary>An AddPaperRequest as JSON, with its content written from the file a little at a time.</summary>
internal sealed class PaperBody : HttpContent
{
    private readonly Stream file;
    private readonly byte[] start;

    public PaperBody(AddPaperRequest paper, Stream file)
    {
        this.file = file;
        // The rest of it, and then the content in place of its closing brace.
        var said = JsonFormatter.Default.Format(paper).TrimEnd('}', ' ');
        start = System.Text.Encoding.UTF8.GetBytes(said + ", \"content\": \"");
        Headers.ContentType = new("application/json");
    }

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        await stream.WriteAsync(start);
        using var toText = new ToBase64Transform();
        await using (var text = new CryptoStream(stream, toText, CryptoStreamMode.Write, leaveOpen: true)) await file.CopyToAsync(text);
        await stream.WriteAsync("\"}"u8.ToArray());
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}
