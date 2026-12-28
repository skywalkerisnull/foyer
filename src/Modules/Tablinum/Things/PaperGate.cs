using System.Collections.Concurrent;
using System.Security.Claims;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Tablinum.Contracts.Things.V1;

namespace Tablinum.Things;

/// <summary>
/// Lets a few papers in at a time (<see cref="TablinumSettings.UploadsAtOnce"/>), each from another person. Each is held in memory while it's kept, in a container every part shares. The others
/// wait before any of theirs is read.
/// </summary>
internal static class PaperGate
{
    /// <summary>The largest usually let in takes a little over a minute at this, as JSON; anything slower is told so and lets go of its place.</summary>
    private static readonly MinDataRate Fast = new(bytesPerSecond: 200_000, gracePeriod: TimeSpan.FromSeconds(10));

    public static void AFewAtATime(this IEndpointConventionBuilder papers, ISettings settings)
    {
        var gate = new Room(() => settings.Get(TablinumSettings.UploadsAtOnce, Whom.Platform));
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
                    await gate.EnterAsync(context.RequestAborted);
                    try
                    {
                        // Counted from when it's first read, so the wait isn't held against it. HTTP/2 can't have one; Foyer is only spoken to in HTTP/1.
                        if (HttpProtocol.IsHttp11(context.Request.Protocol) && context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } rate) rate.MinDataRate = Fast;
                        await next(context);
                    }
                    finally
                    {
                        gate.Leave();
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

/// <summary>Lets in as many at once as is said at the time, in the order they came. Said to be fewer, those inside finish and nobody else enters until there's room.</summary>
internal sealed class Room(Func<int> most)
{
    private readonly Lock door = new();
    private readonly LinkedList<TaskCompletionSource> waiting = [];
    private int inside;

    public async Task EnterAsync(CancellationToken ct)
    {
        LinkedListNode<TaskCompletionSource> mine;
        lock (door)
        {
            ct.ThrowIfCancellationRequested();
            if (waiting.Count == 0 && inside < most())
            {
                inside++;
                return;
            }

            mine = waiting.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        await using var _ = ct.Register(() =>
        {
            // One already let in stays in, and leaves as the others do.
            lock (door) if (mine.List is null) return; else waiting.Remove(mine);
            mine.Value.TrySetCanceled(ct);
        });
        await mine.Value.Task;
    }

    public void Leave()
    {
        lock (door)
        {
            inside--;
            // More than one when more are let in than were.
            while (waiting.First is { } next && inside < most())
            {
                waiting.RemoveFirst();
                inside++;
                next.Value.TrySetResult();
            }
        }
    }
}
