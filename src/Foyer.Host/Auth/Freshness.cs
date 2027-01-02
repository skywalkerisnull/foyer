using System.Globalization;
using Foyer.Host.Home;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Foyer.Host.Auth;

/// <summary>Whether somebody showed who they are a short while ago (<see cref="FreshRequirement"/>). Only with Foyer's own accounts: with any other provider it's off, and every one is met.</summary>
internal sealed class Freshness(IConfiguration configuration, OwnCall own, TimeProvider clock)
{
    private readonly bool on = FoyerAuthOptions.IsOwnProvider(configuration);

    /// <summary>It's asked of nobody here, whether or not there's a request to go by.</summary>
    public bool IsOff => !on;

    public bool Is(HttpContext http, FreshRequirement asked)
    {
        if (!on) return true;
        // Nobody is there to ask. They were as they let it in (FreshFor.Assistant), and what it may look at is held to that with each call: the proof it comes with, and Prospera's own agreement. Nothing else here is for it.
        if (http.User.IsAssistant()) return asked.For == FreshFor.Money;
        // Lumen asks with the person's own token. It may look where they've been today, and do none of the rest.
        var forThem = http.Request.Headers.ContainsKey(AssistantCall.Header);
        if (forThem && !asked.IsToOpen) return false;
        // Asked at the door of a page, and of anyone who calls the API from outside. Home's cards and what needs a look are no door.
        if (!forThem && asked.IsToOpen && !http.Request.Headers.ContainsKey(OwnCall.FromOutside) && own.Home(http.Request.Headers[OwnCall.Header]) is not null) return true;
        // A container's clock may be a little ahead of another's.
        return ShownAt(http) is { } at && clock.GetUtcNow() - at < asked.Within;
    }

    private static DateTimeOffset? ShownAt(HttpContext http) =>
        long.TryParse(http.User.FindFirst("auth_time")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds < 253402300800 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    /// <summary>For a method that only sometimes needs it (<see cref="FreshSometimesAttribute"/>), before it changes anything.</summary>
    public static void Must(ServerCallContext context, FreshFor what)
    {
        var (http, asked) = (context.GetHttpContext(), new FreshRequirement(what));
        if (http.RequestServices.GetRequiredService<Freshness>().Is(http, asked)) return;
        if (http.User.IsAssistant()) throw Infrastructure.RpcErrors.PermissionDenied("An assistant can't do that.");
        http.Response.Headers.WWWAuthenticate = NotFresh.Says(asked);
        throw new RpcException(new Status(StatusCode.Unauthenticated, "Show who you are again first."));
    }
}

internal sealed class FreshHandler(Freshness freshness, IHttpContextAccessor accessor) : AuthorizationHandler<FreshRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, FreshRequirement requirement)
    {
        if (freshness.IsOff || ((context.Resource as HttpContext ?? accessor.HttpContext) is { } http && freshness.Is(http, requirement))) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>Whoever may do it, and only has to show who they are first, is asked that. Anyone else is refused as ever, and learns nothing of it.</summary>
internal sealed class FreshAnswers : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler usual = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult) =>
        authorizeResult is { Forbidden: true, AuthorizationFailure: { FailCalled: false } why } && !context.User.IsAssistant()
            && why.FailedRequirements.ToList() is { Count: > 0 } left && left.TrueForAll(r => r is FreshRequirement)
                // The stricter of two, so that they're asked once.
                ? AskingAgain.AskAsync(context, left.Cast<FreshRequirement>().MinBy(r => r.Within)!.For)
                : usual.HandleAsync(next, context, policy, authorizeResult);
}
