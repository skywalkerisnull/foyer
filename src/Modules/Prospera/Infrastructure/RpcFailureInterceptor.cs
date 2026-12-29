using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Prospera.Server.Data;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// The API's last word on failures: a save that lost a race is <see cref="RpcErrors.Stale"/>, whether the record itself
/// changed, one it refers to was removed after it was checked, or all of Prospera was cleared meanwhile; a deliberate <see cref="RpcException"/> passes through, and
/// anything else is a bare INTERNAL.
/// </summary>
internal sealed class RpcFailureInterceptor(ILogger<RpcFailureInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            return await continuation(request, context);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || RpcErrors.IsBrokenReference(ex))
        {
            throw RpcErrors.Stale();
        }
        catch (Exception ex) when ((ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState == HouseholdVersion.AnotherHousehold)
        {
            throw RpcErrors.Stale();
        }
        catch (Exception ex) when (ex is not RpcException && !context.CancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "{Method} failed.", context.Method); // Foyer's loggers leave out what it says
            throw new RpcException(new Status(StatusCode.Internal, "Something went wrong."));
        }
    }
}
