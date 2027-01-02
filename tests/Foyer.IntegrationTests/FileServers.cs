using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Foyer.Host.Files;
using Microsoft.Extensions.Configuration;

namespace Foyer.Tests;

/// <summary>SeaweedFS and Azurite, each started once for a run by the first test that asks. Put away with the run's other containers.</summary>
internal static class FileServers
{
    public const string AccessKey = "foyer", SecretKey = "for-tests-only-secret";

    /// <summary>The one everyone knows: Azurite's own.</summary>
    public const string AzuriteKey = "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    private static readonly Lazy<Task<Uri>> SharedS3 = new(async () => Of(await StartS3Async()));
    private static readonly Lazy<Task<Uri>> SharedAzure = new(async () =>
    {
        var azurite = new ContainerBuilder("mcr.microsoft.com/azure-storage/azurite:3.38.0").WithPortBinding(10000, true)
            .WithCommand("azurite-blob", "--blobHost", "0.0.0.0", "--inMemoryPersistence", "--skipApiVersionCheck", "--disableTelemetry")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("successfully listen")).OnTestNetwork().Build();
        await azurite.StartAsync();
        return new($"http://{azurite.Hostname}:{azurite.GetMappedPublicPort(10000)}/devstoreaccount1");
    });

    public static Task<Uri> S3 => SharedS3.Value;
    public static Task<Uri> Azure => SharedAzure.Value;

    public static Uri Of(IContainer s3) => new($"http://{s3.Hostname}:{s3.GetMappedPublicPort(8333)}/");

    /// <summary>As deploy/docker-compose.yml has it: one small volume at a time, so that an empty bucket takes no room.</summary>
    public static async Task<IContainer> StartS3Async()
    {
        var weed = new ContainerBuilder("chrislusf/seaweedfs:4.60").WithPortBinding(8333, true)
            .WithEnvironment("AWS_ACCESS_KEY_ID", AccessKey).WithEnvironment("AWS_SECRET_ACCESS_KEY", SecretKey).WithEnvironment("WEED_MASTER_VOLUME_GROWTH_COPY_1", "1")
            .WithCommand("server", "-dir=/data", "-ip=127.0.0.1", "-ip.bind=127.0.0.1", "-s3", "-s3.ip.bind=0.0.0.0", "-s3.port.iceberg=0", "-s3.port.lance=0",
                "-master.telemetry=false", "-master.volumePreallocate=false", "-master.volumeSizeLimitMB=100", "-volume.max=0")
            // It answers a stranger with a refusal.
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8333).ForStatusCode(System.Net.HttpStatusCode.Forbidden))).OnTestNetwork().Build();
        await weed.StartAsync();
        return weed;
    }

    public static S3Store S3At(Uri endpoint, string? bucket = null, string secret = SecretKey) => new(endpoint, bucket ?? "t" + Guid.NewGuid().ToString("N"), AccessKey, secret, S3Store.Usual);

    public static IConfiguration Settings(params (string Key, string Value)[] settings) => new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build();
}
