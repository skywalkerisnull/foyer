using System.Collections.Concurrent;
using System.Security.Claims;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Tablinum.Contracts.Things.V1;

namespace Tablinum.Things;

/// <summary>
/// Lets two papers in at a time, from two people. Each is held in memory while it's kept, in a container every part shares. The others
/// wait before any of theirs is read.
/// </summary>
internal static class PaperGate
{
    private const int AtOnce = 2;

    /// <summary>The largest takes a little over a minute at this, as JSON; anything slower is told so and lets go of its place.</summary>
    private static readonly MinDataRate Fast = new(bytesPerSecond: 200_000, gracePeriod: TimeSpan.FromSeconds(10));

    public static void TwoAtATime(this IEndpointConventionBuilder papers)
    {
        var gate = new SemaphoreSlim(AtOnce);
        // One for each person who has ever added a paper: a household.
        var own = new ConcurrentDictionary<string, SemaphoreSlim>();
        papers.Add(endpoint =>
        {
            if (endpoint.Metadata.OfType<GrpcMethodMetadata>().FirstOrDefault()?.Method.Name != nameof(PaperService.PaperServiceBase.AddPaper) || endpoint.RequestDelegate is not { } next) return;
            endpoint.RequestDelegate = async context =>
            {
                var mine = own.GetOrAdd((context.User.FindFirst("sub") ?? context.User.FindFirst(ClaimTypes.NameIdentifier))?.Value ?? "", _ => new SemaphoreSlim(1));
                // Their own first, so somebody's second doesn't wait in a place another person could have.
                await mine.WaitAsync(context.RequestAborted);
                try
                {
                    await gate.WaitAsync(context.RequestAborted);
                    try
                    {
                        // Counted from when it's first read, so the wait isn't held against it. HTTP/2 can't have one; Foyer is only spoken to in HTTP/1.
                        if (HttpProtocol.IsHttp11(context.Request.Protocol) && context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } rate) rate.MinDataRate = Fast;
                        await next(context);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }
                finally
                {
                    mine.Release();
                }
            };
        });
    }
}
