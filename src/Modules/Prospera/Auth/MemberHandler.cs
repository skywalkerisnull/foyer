using Microsoft.AspNetCore.Authorization;
using Prospera.Server.Assistant;
using Prospera.Server.Data;

namespace Prospera.Server.Auth;

/// <summary>
/// On an API method that an AI assistant's tool may call (ADR-0004). It only reads: a test checks that it changes no row, and
/// another has the whole list by name.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class AssistantMayReadAttribute : Attribute;

/// <summary>
/// On the few API methods by which an AI assistant's tool may change something: categories and rules, and nothing else (Prospera's ADR-0006). They need
/// <see cref="ProsperaPolicies.Change"/> as well, which an assistant has only while its person does. A test has the whole list by name.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class AssistantMayChangeAttribute : Attribute;

/// <summary>
/// On the method that writes an assistant's calls down. An assistant's tool may call it whether or not its person agrees, since refusals are written down too, and it tells no more than that.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class AssistantRecordsAttribute : Attribute;

/// <summary>
/// On a method whose answer is for the person an assistant's tool asks first, and never for the assistant. An assistant's token is refused there, as at any method that isn't
/// marked, unless the call carries the word of <see cref="RuleQuestion"/>. The method itself checks that the word is for what is asked.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class OnlyForTheQuestionAttribute : Attribute;

/// <summary>
/// An adult, or one of their assistants (<see cref="Roles.IsAssistant"/>) on a method marked <see cref="AssistantMayReadAttribute"/> or
/// <see cref="AssistantMayChangeAttribute"/>, while that adult agrees to it. What it is answered from is narrowed to them and whoever else agrees (<see cref="Sight"/>). A child is refused here and nowhere else, whatever Settings opens.
/// </summary>
internal sealed class MemberRequirement : IAuthorizationRequirement;

internal sealed class MemberHandler : AuthorizationHandler<MemberRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, MemberRequirement requirement)
    {
        if (!context.User.IsAdult()) return;
        if (context.User.IsAssistant() && !(context.Resource is HttpContext http && await MayAsync(http))) return;
        context.Succeed(requirement);
    }

    private static async Task<bool> MayAsync(HttpContext http)
    {
        if (http.GetEndpoint()?.Metadata is not { } about) return false;
        if (about.GetMetadata<AssistantRecordsAttribute>() is not null) return true;
        var isMarked = about.GetMetadata<AssistantMayReadAttribute>() is not null || about.GetMetadata<AssistantMayChangeAttribute>() is not null
            || (about.GetMetadata<OnlyForTheQuestionAttribute>() is not null && http.RequestServices.GetRequiredService<RuleQuestion>().IsAsked(http));
        // Narrowing is what lets it in, so nothing can answer an assistant from a context that isn't narrowed.
        return isMarked && await http.NarrowForAssistantAsync();
    }
}
