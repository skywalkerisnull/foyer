using System.Text;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// An unexpected exception's message can quote the data that caused it. Logs get its type and where it happened, never the
/// message.
/// </summary>
internal static class SafeFailures
{
    public static string Describe(Exception exception)
    {
        var text = new StringBuilder();
        for (var e = exception; e is not null; e = e.InnerException)
        {
            text.Append(e.GetType().FullName).AppendLine().AppendLine(e.StackTrace);
        }

        return text.ToString();
    }
}

/// <summary>
/// The API's last word on failures: a save that lost a race is <see cref="RpcErrors.Stale"/>, whether the record itself
/// changed or one it refers to was removed after it was checked; a deliberate <see cref="RpcException"/> passes through, and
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
        catch (Exception ex) when (ex is not RpcException && !context.CancellationToken.IsCancellationRequested)
        {
            logger.LogError("{Method} failed: {Failure}", context.Method, SafeFailures.Describe(ex));
            throw new RpcException(new Status(StatusCode.Internal, "Something went wrong."));
        }
    }
}

/// <summary>Logs a page's failure without its message; the exception handler then renders the error page.</summary>
internal sealed class PageFailureLog(ILogger<PageFailureLog> logger) : IExceptionHandler
{
    public ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        logger.LogError("{Method} request failed: {Failure}", context.Request.Method, SafeFailures.Describe(exception));
        return ValueTask.FromResult(false);
    }
}
