using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Auth;

/// <summary>
/// Part of <see cref="Policies.Adult"/>, so it holds for everything that's for adults: managing people, parts, settings and what the house is
/// connected to. An adult who has only their own word for who they are (ADR-0014) isn't one for that yet, while there's another to confirm them.
/// </summary>
internal sealed class ConfirmedAdult : IAuthorizationRequirement;

internal sealed class ConfirmedAdultHandler(IServiceProvider services) : AuthorizationHandler<ConfirmedAdult>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ConfirmedAdult requirement)
    {
        if (!context.User.IsAdult() || PeopleRules.Read(context.User) is not { } signIn) return;
        var me = await services.GetRequiredService<HomeDbContext>().People.AsNoTracking().FirstOrDefaultAsync(p => p.Subject == signIn.Subject);
        // Nobody yet: someone new, who has claimed nobody's place. One who could be somebody doesn't get this far (WhoGate).
        if (me is null || await services.GetRequiredService<SignIns>().MaySayAsync(null, me, context.User, CancellationToken.None)) context.Succeed(requirement);
    }
}
