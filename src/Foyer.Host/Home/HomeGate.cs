using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>On an address that's the server's and no home's, such as the health checks.</summary>
internal sealed class NoHomeAttribute : Attribute;

/// <summary>
/// Says which home a request is for (ADR-0028), before anything asks who it's from. A call Foyer makes to itself says so in its proof (<see cref="OwnCall"/>); what comes to the front from outside is
/// for the one home there is, whatever it says itself. A part's own container is only ever asked by the others, so there a request without a home is a mistake or somebody else's, and gets the answer
/// of an address that doesn't exist.
/// </summary>
internal sealed class HomeGate(RequestDelegate next, Homes homes, OwnCall own, ModuleSet modules, BuildId build)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<NoHomeAttribute>() is not null)
        {
            await next(context);
            return;
        }

        if (Of(context.Request) is not { } home)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using var _ = CurrentHome.Be(home);
        await next(context);
    }

    private Guid? Of(HttpRequest request)
    {
        if (own.Home(request.Headers[OwnCall.Header]) is { } said) return homes.Has(said) ? said : null;
        return modules.IsFront || IsFromTheVersionBefore(request) ? homes.For(request) : null;
    }

    /// <summary>
    /// Passed on by a front of another version, as for the moments of a deploy. Those from before this don't say the home, and had only the one.
    /// One of this version that didn't say it is refused: it should have. To be taken out once no version before this one is run beside another.
    /// </summary>
    private bool IsFromTheVersionBefore(HttpRequest request) => !request.Headers.ContainsKey(OwnCall.Header) && Pipeline.BuildOf(request.HttpContext, build) != build.Value;
}
