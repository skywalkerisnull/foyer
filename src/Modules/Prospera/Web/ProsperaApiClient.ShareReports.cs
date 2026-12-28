using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>A broker's report of shares.</summary>
public sealed partial class ProsperaApiClient
{
    /// <summary>Uploads a report as a draft. A file that can't be read is an <see cref="ApiValidationException"/> on "content".</summary>
    public Task<ShareReport> StartShareReportAsync(StartShareReportRequest request, CancellationToken ct = default) =>
        SendAsync<ShareReport>(HttpMethod.Post, "v1/share-reports", request, ct);

    public Task<GetShareReportResponse> GetShareReportAsync(string id, CancellationToken ct = default) =>
        SendAsync<GetShareReportResponse>(HttpMethod.Get, $"v1/share-reports/{Uri.EscapeDataString(id)}", null, ct);

    public Task<ShareReport> SetShareReportAccountAsync(SetShareReportAccountRequest request, CancellationToken ct = default) =>
        SendAsync<ShareReport>(HttpMethod.Put, $"v1/share-reports/{Uri.EscapeDataString(request.Id)}/account", request, ct);

    public Task SetMovementWordsAsync(SetMovementWordsRequest request, CancellationToken ct = default) =>
        SendAsync<SetMovementWordsResponse>(HttpMethod.Put, $"v1/share-reports/{Uri.EscapeDataString(request.Id)}/words", request, ct);

    public Task<ShareReport> ConfirmShareReportAsync(ConfirmShareReportRequest request, CancellationToken ct = default) =>
        SendAsync<ShareReport>(HttpMethod.Post, $"v1/share-reports/{Uri.EscapeDataString(request.Id)}:confirm", request, ct);

    public Task DiscardShareReportAsync(string id, CancellationToken ct = default) =>
        SendAsync<DiscardShareReportResponse>(HttpMethod.Post, $"v1/share-reports/{Uri.EscapeDataString(id)}:discard", new DiscardShareReportRequest(), ct);

    public Task<ShareReport> UndoShareReportAsync(string id, CancellationToken ct = default) =>
        SendAsync<ShareReport>(HttpMethod.Post, $"v1/share-reports/{Uri.EscapeDataString(id)}:undo", new UndoShareReportRequest(), ct);

    /// <summary>Newest first, without the dropped ones.</summary>
    public async Task<IReadOnlyList<ShareReport>> ListShareReportsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListShareReportsResponse>(HttpMethod.Get, "v1/share-reports", null, ct)).Reports;
}
