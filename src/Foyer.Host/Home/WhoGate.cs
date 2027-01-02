using Foyer.Host.Auth;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.WebUtilities;

namespace Foyer.Host.Home;

/// <summary>An address for someone who has yet to say who they are, such as the page that asks.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class BeforeSayingWhoAttribute : Attribute;

/// <summary>
/// Someone in the household whose sign-in isn't known, and who could be one of those here without one, says who they are before anything else
/// (ADR-0014). A page sends them to the question; an app or assistant is refused until they've answered it in a browser. It's the same in
/// each container.
/// </summary>
internal sealed class WhoGate(RequestDelegate next, PartsStore parts)
{
    public const string Page = "/who";
    /// <summary>They're being asked: the frame around the page shows none of the household's.</summary>
    public const string Asking = "foyer.who.asking";

    public async Task InvokeAsync(HttpContext context, PersonDirectory directory)
    {
        if (!context.User.IsMember() || PeopleRules.Read(context.User) is not { } signIn)
        {
            await next(context);
            return;
        }

        var at = context.GetEndpoint()?.Metadata;
        var (anyone, before) = (at?.GetMetadata<IAllowAnonymous>() is not null, at?.GetMetadata<BeforeSayingWhoAttribute>() is not null);
        // A public file or a health check has no frame to leave anything out of.
        if (anyone && at?.GetMetadata<ComponentTypeMetadata>() is null)
        {
            await next(context);
            return;
        }

        SignInAnswer? answer = null;
        try
        {
            // What they are here couldn't be worked out a moment ago, so it was taken from their sign-in. Asked again now it might be somebody whose place here is over.
            if (!context.Items.ContainsKey(PlaceGate.Unknown)) answer = await WhoseAsync(signIn, directory, context.RequestAborted);
        }
        catch (Exception ex) when ((anyone || before) && ex is PartsUnknownException or Npgsql.NpgsqlException or InvalidOperationException { InnerException: Npgsql.NpgsqlException })
        {
            // The page that says something's wrong, and the way out, mustn't need what is. Nothing else opens on a guess.
        }

        if (answer is SignInAnswer.Known or SignInAnswer.New)
        {
            await next(context);
            return;
        }

        if (anyone || before)
        {
            context.Items[Asking] = true;
            await next(context);
            return;
        }

        if (answer == SignInAnswer.Moved && IsPage(context.Request))
        {
            // A session from before Foyer was registered afresh. Signing in again, usually without a word, is what brings it up to date.
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme);
            return;
        }

        await RefuseAsync(context);
    }

    private async Task<SignInAnswer> WhoseAsync(SignIn signIn, PersonDirectory directory, CancellationToken ct)
    {
        var answer = await parts.WhoseAsync(signIn, ct);
        // That's from a moment ago: they may just have answered, or somebody they could be may just have been added.
        return answer == SignInAnswer.Known ? answer : (await directory.LookAsync(signIn, ct)).Answer;
    }

    private static bool IsPage(HttpRequest request) => !AuthSetup.IsApiRequest(request) && !AuthSetup.IsHubRequest(request) && !ComeBack.IsFragment(request.Path) && !request.Headers.ContainsKey(SentChanges.Header);

    internal static async Task RefuseAsync(HttpContext context)
    {
        var (request, response) = (context.Request, context.Response);
        if (request.Headers.ContainsKey(SentChanges.Header))
        {
            // From a phone's queue: only an answer of 500 or more leaves it there, whichever build the phone has. It goes once they've said who they are.
            NoErrorPage(context);
            response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        if (request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true)
        {
            response.ContentType = "application/grpc";
            response.Headers["grpc-status"] = ((int)Grpc.Core.StatusCode.FailedPrecondition).ToString(System.Globalization.CultureInfo.InvariantCulture);
            response.Headers["grpc-message"] = Uri.EscapeDataString(PersonDirectory.NotYet);
            return;
        }

        if (AuthSetup.IsApiRequest(request) || AuthSetup.IsHubRequest(request) || ComeBack.IsFragment(request.Path))
        {
            NoErrorPage(context);
            response.StatusCode = StatusCodes.Status403Forbidden;
            if (!ComeBack.IsFragment(request.Path)) await response.WriteAsJsonAsync(new { code = (int)Grpc.Core.StatusCode.FailedPrecondition, message = PersonDirectory.NotYet, details = Array.Empty<object>() }, context.RequestAborted);
            return;
        }

        var ask = QueryHelpers.AddQueryString(Page, "to", ComeBack.AfterSignIn(context));
        if (ComeBack.WantsNoPage(request))
        {
            // A piece of a page can't be the question: htmx goes to it as a page.
            NoErrorPage(context);
            response.StatusCode = StatusCodes.Status403Forbidden;
            response.Headers["HX-Redirect"] = ask;
            return;
        }

        response.Redirect(ask);
    }

    internal static void NoErrorPage(HttpContext context)
    {
        if (context.Features.Get<IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
    }
}
