using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Foyer.Host.Infrastructure;

/// <summary>Someone who left before their page was ready isn't a failure: their call ends as cancelled, which isn't logged as an error. Anything else that went wrong still is.</summary>
internal sealed class GoneAway : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            return await continuation(request, context);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.Cancelled, "The caller has gone."));
        }
    }
}
