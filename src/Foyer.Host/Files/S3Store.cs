using System.Net;
using System.Runtime.CompilerServices;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Foyer.Host.Infrastructure;

namespace Foyer.Host.Files;

/// <summary>
/// Any store that speaks S3: SeaweedFS, MinIO, Garage, Cloudflare R2, AWS. Its address is the operator's own, from the server's files and never from a page, and is usually on the home's own network: so SafeHttp's rule on private
/// addresses, which is for addresses people type, isn't for this.
/// </summary>
internal sealed class S3Store : FileStore, IDisposable
{
    public const string Name = "s3";
    private readonly AmazonS3Client client;
    private readonly string bucket, region;

    public S3Store(Uri endpoint, string bucket, string accessKey, string secretKey, string region)
    {
        (this.bucket, this.region) = (bucket, region);
        client = new(new BasicAWSCredentials(accessKey, secretKey), new AmazonS3Config
        {
            ServiceURL = endpoint.AbsoluteUri, AuthenticationRegion = region,
            // A bucket in the path: one in the host's name needs a name of its own in the home's DNS.
            ForcePathStyle = true,
            // Many stores don't know the newer sums that go after a body.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED, ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            MaxErrorRetry = 1, HttpClientFactory = new Out(),
        });
    }

    public override string Kind => Name;

    /// <summary>As the library makes its own, by Foyer's one way out.</summary>
    private sealed class Out : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(WayOut.Of("files", new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None }, installations: WholeStore));
    }

    protected override async Task KeepAsync(string name, Stream content, string type, CancellationToken ct)
    {
        var from = content.Position;
        try
        {
            await SendAsync();
        }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchBucket")
        {
            await MakeAsync(ct);
            content.Position = from;
            await SendAsync();
        }

        Task SendAsync() => client.PutObjectAsync(new() { BucketName = bucket, Key = name, InputStream = content, ContentType = type, AutoCloseStream = false, AutoResetStreamPosition = false, UseChunkEncoding = false }, ct);
    }

    protected override async Task<KeptFile?> ReadAsync(string name, CancellationToken ct)
    {
        try
        {
            var found = await client.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = name }, ct);
            return new(found.ResponseStream, found.Headers.ContentType, found.ContentLength, found);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    protected override async Task DropAsync(string name, CancellationToken ct)
    {
        try
        {
            await client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = name }, ct);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            // Gone already.
        }
    }

    protected override async IAsyncEnumerable<StoredFile> AllAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        string? next = null;
        do
        {
            ListObjectsV2Response page;
            try
            {
                page = await client.ListObjectsV2Async(new() { BucketName = bucket, Prefix = prefix, ContinuationToken = next }, ct);
            }
            catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchBucket")
            {
                yield break;
            }

            foreach (var o in page.S3Objects ?? []) yield return new(o.Key, o.Size ?? 0);
            next = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (next is not null);
    }

    protected override async Task ReadyAsync(CancellationToken ct)
    {
        try
        {
            await client.ListObjectsV2Async(new() { BucketName = bucket, MaxKeys = 1 }, ct);
        }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchBucket")
        {
            await MakeAsync(ct);
        }
    }

    /// <summary>Private, as a store makes one unless it's told otherwise. It never is.</summary>
    private async Task MakeAsync(CancellationToken ct)
    {
        try
        {
            await client.PutBucketAsync(new PutBucketRequest { BucketName = bucket, BucketRegionName = region == Usual ? null : region }, ct);
        }
        catch (AmazonS3Exception e) when (e.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
            // Another container was first. Should it be a stranger's, what comes next is refused.
        }
    }

    public const string Usual = "us-east-1";

    protected override string Why(Exception e) => e is AmazonServiceException { StatusCode: not 0 } s ? Code((int)s.StatusCode, s.ErrorCode) : base.Why(e.InnerException is HttpRequestException inner ? inner : e);

    public void Dispose() => client.Dispose();
}
