using Google.Rpc;
using Grpc.Core;
using Status = Grpc.Core.Status;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// The errors the API answers with. Their messages are logged by the gRPC server, so they never quote what was typed or
/// stored: no names, amounts or descriptions.
/// </summary>
internal static class RpcErrors
{
    /// <summary>INVALID_ARGUMENT carrying google.rpc.BadRequest field violations, so clients can show them per field.</summary>
    public static RpcException Invalid(IReadOnlyDictionary<string, string> errors)
    {
        var badRequest = new BadRequest();
        badRequest.FieldViolations.AddRange(errors.Select(e => new BadRequest.Types.FieldViolation { Field = e.Key, Description = e.Value }));
        var status = new Google.Rpc.Status
        {
            Code = (int)Code.InvalidArgument,
            Message = string.Join(" ", errors.Values),
            Details = { Google.Protobuf.WellKnownTypes.Any.Pack(badRequest) },
        };
        return status.ToRpcException();
    }

    public static RpcException Invalid(string field, string message) => Invalid(new Dictionary<string, string> { [field] = message });

    public static RpcException NotFound(string what) => new(new Status(StatusCode.NotFound, $"{what} not found."));

    /// <summary>FAILED_PRECONDITION: the request is well formed, but not possible as things stand (transcoding renders 400).</summary>
    public static RpcException Precondition(string message) => new(new Status(StatusCode.FailedPrecondition, message));

    /// <summary>ABORTED: someone else saved the record first (transcoding renders 409).</summary>
    public static RpcException Stale() => new(new Status(StatusCode.Aborted, "This changed since you opened it."));

    /// <summary>PERMISSION_DENIED: the caller may not do this (transcoding renders 403).</summary>
    public static RpcException PermissionDenied(string message) => new(new Status(StatusCode.PermissionDenied, message));

    /// <summary>The id in a request, or INVALID_ARGUMENT for that field.</summary>
    public static Guid ParseId(string field, string value) =>
        Guid.TryParse(value, out var id) ? id : throw Invalid(field, "This is not a valid id.");
}
