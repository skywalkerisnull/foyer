using Tablinum.Contracts.Bins.V1;

namespace Tablinum.Web;

/// <summary>The bins' part of Tablinum's API, as <see cref="TablinumClient"/> is the rest's.</summary>
public sealed class BinClient(HttpClient http) : ApiClient(http)
{
    private const string Root = "tablinum/v1/";

    public async Task<IReadOnlyList<Bin>> BinsAsync(CancellationToken ct) => (await SendAsync<ListBinsResponse>(HttpMethod.Get, Root + "bins", null, ct)).Bins;
    /// <param name="add">It's a new one, whose id was made for the form.</param>
    public Task<Bin> SaveAsync(Bin bin, bool add, CancellationToken ct) => add ? SendAsync<Bin>(HttpMethod.Post, Root + "bins", bin, ct) : SendAsync<Bin>(HttpMethod.Put, $"{Root}bins/{Of(bin.Id)}", bin, ct);
    public Task DeleteAsync(string id, CancellationToken ct) => SendAsync<DeleteBinResponse>(HttpMethod.Delete, $"{Root}bins/{Of(id)}", null, ct);
    public Task<PreviewBinsResponse> PreviewAsync(IEnumerable<Bin> bins, CancellationToken ct) => SendAsync<PreviewBinsResponse>(HttpMethod.Post, Root + "bins:preview", new PreviewBinsRequest { Bins = { bins } }, ct);
    /// <summary>Between two days (YYYY-MM-DD). Left out, they're today and three weeks on.</summary>
    public Task<ListBinDaysResponse> DaysAsync(CancellationToken ct, string first = "", string last = "") => SendAsync<ListBinDaysResponse>(HttpMethod.Get, $"{Root}bin-days?firstDay={Of(first)}&lastDay={Of(last)}", null, ct);
    public Task MoveAsync(MoveBinDayRequest move, CancellationToken ct) => SendAsync<MoveBinDayResponse>(HttpMethod.Post, Day(move.Day, "move"), move, ct);
    public Task RestoreAsync(string day, CancellationToken ct) => SendAsync<RestoreBinDayResponse>(HttpMethod.Post, Day(day, "restore"), new RestoreBinDayRequest { Day = day }, ct);
    public Task HolidayAsync(string day, bool undo, CancellationToken ct) => SendAsync<SetBinHolidayResponse>(HttpMethod.Post, Day(day, "holiday"), new SetBinHolidayRequest { Day = day, Undo = undo }, ct);
    public Task OutAsync(string day, bool undo, CancellationToken ct) => SendAsync<PutBinsOutResponse>(HttpMethod.Post, Day(day, "out"), new PutBinsOutRequest { Day = day, Undo = undo }, ct);
    public Task InAsync(string day, bool undo, CancellationToken ct) => SendAsync<BringBinsInResponse>(HttpMethod.Post, Day(day, "in"), new BringBinsInRequest { Day = day, Undo = undo }, ct);
    public Task PauseAsync(PauseBinsRequest pause, CancellationToken ct) => SendAsync<PauseBinsResponse>(HttpMethod.Post, Root + "bins:pause", pause, ct);
    public Task ResumeAsync(string bin, CancellationToken ct) => SendAsync<ResumeBinsResponse>(HttpMethod.Post, Root + "bins:resume", new ResumeBinsRequest { BinId = bin }, ct);
    public Task<BinTurns> TurnsAsync(CancellationToken ct) => SendAsync<BinTurns>(HttpMethod.Get, Root + "bin-turns", null, ct);
    public Task<BinTurns> SaveTurnsAsync(IEnumerable<string> people, CancellationToken ct) => SendAsync<BinTurns>(HttpMethod.Put, Root + "bin-turns", new BinTurns { PersonIds = { people } }, ct);

    private static string Of(string id) => Uri.EscapeDataString(id);
    private static string Day(string day, string what) => $"{Root}bin-days/{Of(day)}:{what}";
}
