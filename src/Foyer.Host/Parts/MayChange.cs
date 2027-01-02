using Foyer.Host.Auth;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Google.Api;
using Google.Protobuf.Reflection;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Microsoft.AspNetCore.Grpc.JsonTranscoding;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.WebUtilities;

namespace Foyer.Host.Parts;

/// <summary>
/// Refuses what would change something in a home that may only look (docs/design/homes-apart.md, 12a): everything but a question, unless the address says <see cref="OnlyReadsAttribute"/>.
/// It comes after the page's own rules, so nobody hears of a page that isn't theirs, and in every container: the front passes on what's another's, which decides.
/// </summary>
internal sealed class MayChange(RequestDelegate next, PartsStore parts, ModuleSet modules, EndpointDataSource all)
{
    /// <summary>What the answer says it was refused for, in <see cref="RequestLimitsPipeline.Refused"/>'s place (js/foyer.js, js/offline.js).</summary>
    public const string Looking = "LOOKING";
    /// <summary>For the page that says it (Error.razor).</summary>
    public const string Item = "foyer.only-look";

    private readonly Lazy<HashSet<string>> asked = new(() => [.. all.Endpoints.Select(e => e.Metadata.GetMetadata<GrpcJsonTranscodingMetadata>()).OfType<GrpcJsonTranscodingMetadata>()
        .Where(m => m.HttpRule.PatternCase == HttpRule.PatternOneofCase.Get).Select(m => m.MethodDescriptor.FullName)]);

    public async Task InvokeAsync(HttpContext context)
    {
        if (CurrentHome.IdOrNone is null || Reads(context) || PartGate.PartOf(context.Request.Path, modules) is { } part && modules.Remote.ContainsKey(part) || !(await parts.MayAsync(context.RequestAborted)).OnlyLook)
        {
            await next(context);
            return;
        }

        context.Response.Headers[RequestLimitsPipeline.Refused] = Looking;
        // Done before, and the answer lost: "not sent" would have it done twice.
        if (await SentChanges.IsRepeatAsync(context)) context.Response.StatusCode = StatusCodes.Status204NoContent;
        else if (IsNative(context))
        {
            context.Response.ContentType = "application/grpc";
            context.Response.Headers["grpc-status"] = ((int)StatusCode.FailedPrecondition).ToString(System.Globalization.CultureInfo.InvariantCulture);
            context.Response.Headers["grpc-message"] = Uri.EscapeDataString(HomeMay.LookSays);
        }
        else if (AuthSetup.IsApiRequest(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { code = (int)StatusCode.FailedPrecondition, message = HomeMay.LookSays, details = Array.Empty<object>() }, context.RequestAborted);
        }
        else if (context.Request.Headers.ContainsKey(SentChanges.Header))
        {
            // Written down on a phone: it stays there, saying why, and is tried again (js/offline.js).
            context.Response.Redirect(QueryHelpers.AddQueryString("/", new Dictionary<string, string?> { ["error"] = HomeMay.LookSays, ["keep"] = "1" }));
        }
        else
        {
            context.Items[Item] = true;
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
        }
    }

    private bool Reads(HttpContext context)
    {
        var (method, address) = (context.Request.Method, context.GetEndpoint()?.Metadata);
        // No address at all: there's nothing there, which is said further on.
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || address is null) return true;
        // A hub only says that something changed.
        if (address.GetMetadata<OnlyReadsAttribute>() is not null || address.GetMetadata<HubMetadata>() is not null) return true;
        // Everything is a POST to gRPC itself. A question is what the same method is over HTTP.
        return IsNative(context) && address.GetMetadata<GrpcMethodMetadata>() is { } rpc && asked.Value.Contains(rpc.Method.FullName.TrimStart('/').Replace('/', '.'));
    }

    private static bool IsNative(HttpContext context) => context.Request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true;
}
