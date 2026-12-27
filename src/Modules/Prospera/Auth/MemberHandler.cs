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
/// An adult, or one of their assistants (<see cref="Roles.IsAssistant"/>) on a method marked <see cref="AssistantMayReadAttribute"/>, while everyone in the
/// household agrees. A child is refused here and nowhere else, whatever Settings opens.
/// </summary>
internal sealed class MemberRequirement : IAuthorizationRequirement;

internal sealed class MemberHandler : AuthorizationHandler<MemberRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, MemberRequirement requirement)
    {
        if (!context.User.IsAdult()) return;
        if (context.User.IsAssistant()
            && !(context.Resource is HttpContext http && http.GetEndpoint()?.Metadata.GetMetadata<AssistantMayReadAttribute>() is not null && await http.AssistantsMayReadAsync())) return;
        context.Succeed(requirement);
    }
}
