using Grpc.AspNetCore.Server;
using Tablinum.Contracts.Things.V1;

namespace Tablinum.Things;

/// <summary>
/// Lets two papers in at a time. Each is held in memory while it's kept, in a container every part shares. The others wait before any of
/// theirs is read.
/// </summary>
internal static class PaperGate
{
    private const int AtOnce = 2;

    public static void TwoAtATime(this IEndpointConventionBuilder papers)
    {
        var gate = new SemaphoreSlim(AtOnce);
        papers.Add(endpoint =>
        {
            if (endpoint.Metadata.OfType<GrpcMethodMetadata>().FirstOrDefault()?.Method.Name != nameof(PaperService.PaperServiceBase.AddPaper) || endpoint.RequestDelegate is not { } next) return;
            endpoint.RequestDelegate = async context =>
            {
                await gate.WaitAsync(context.RequestAborted);
                try
                {
                    await next(context);
                }
                finally
                {
                    gate.Release();
                }
            };
        });
    }
}
