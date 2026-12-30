using Microsoft.AspNetCore.Authorization;
using Prospera.Server.Assistant;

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
/// An adult, or one of their assistants (<see cref="Roles.IsAssistant"/>) on a method marked <see cref="AssistantMayReadAttribute"/> or
/// <see cref="AssistantMayChangeAttribute"/>, while everyone in the household agrees. A child is refused here and nowhere else, whatever Settings opens.
/// </summary>
internal sealed class MemberRequirement : IAuthorizationRequirement;

internal sealed class MemberHandler : AuthorizationHandler<MemberRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, MemberRequirement requirement)
    {
        if (!context.User.IsAdult()) return;
        if (context.User.IsAssistant()
            && !(context.Resource is HttpContext http && IsMarked(http.GetEndpoint()) && await http.AssistantsMayReadAsync())) return;
        context.Succeed(requirement);
    }

    private static bool IsMarked(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<AssistantMayReadAttribute>() is not null || endpoint?.Metadata.GetMetadata<AssistantMayChangeAttribute>() is not null;
}
