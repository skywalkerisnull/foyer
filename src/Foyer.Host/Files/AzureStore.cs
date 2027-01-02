using System.Runtime.CompilerServices;
using Azure;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Foyer.Host.Infrastructure;

namespace Foyer.Host.Files;

/// <summary>Azure Blob Storage, in one container of an account. As with <see cref="S3Store"/>, its address is the operator's own.</summary>
internal sealed class AzureStore(BlobContainerClient container) : FileStore
{
    public const string Name = "azure";

    public static BlobClientOptions Options { get; } = new() { Retry = { MaxRetries = 1 }, Transport = new HttpClientTransport(WayOut.Of("files", new HttpClientHandler { AllowAutoRedirect = false }, installations: WholeStore)) };

    public override string Kind => Name;

    protected override async Task KeepAsync(string name, Stream content, string type, CancellationToken ct)
    {
        var from = content.Position;
        try
        {
            await SendAsync();
        }
        catch (RequestFailedException e) when (e.ErrorCode == BlobErrorCode.ContainerNotFound)
        {
            await MakeAsync(ct);
            content.Position = from;
            await SendAsync();
        }

        // With no conditions it replaces what's there.
        Task SendAsync() => container.GetBlobClient(name).UploadAsync(content, new BlobUploadOptions { HttpHeaders = new() { ContentType = type } }, ct);
    }

    protected override async Task<KeptFile?> ReadAsync(string name, CancellationToken ct)
    {
        try
        {
            var found = (await container.GetBlobClient(name).DownloadStreamingAsync(cancellationToken: ct)).Value;
            return new(found.Content, found.Details.ContentType, found.Details.ContentLength, found);
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
            return null;
        }
    }

    protected override async Task DropAsync(string name, CancellationToken ct)
    {
        try
        {
            await container.GetBlobClient(name).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: ct);
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
            // The container isn't there either.
        }
    }

    protected override async IAsyncEnumerable<StoredFile> AllAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var files = container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct).GetAsyncEnumerator(ct);
        while (true)
        {
            try
            {
                if (!await files.MoveNextAsync()) yield break;
            }
            catch (RequestFailedException e) when (e.ErrorCode == BlobErrorCode.ContainerNotFound)
            {
                yield break;
            }

            yield return new(files.Current.Name, files.Current.Properties.ContentLength ?? 0);
        }
    }

    protected override async Task ReadyAsync(CancellationToken ct)
    {
        if (!await container.ExistsAsync(ct)) await MakeAsync(ct);
    }

    /// <summary>Never one that anyone can read from.</summary>
    private Task MakeAsync(CancellationToken ct) => container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);

    protected override string Why(Exception e) => e is RequestFailedException { Status: > 0 } r ? Code(r.Status, r.ErrorCode) : base.Why(e.InnerException ?? e);
}
