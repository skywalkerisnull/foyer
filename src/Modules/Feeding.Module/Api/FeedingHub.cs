using Feeding.Services;
using Foyer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Feeding.Module.Api;

/// <summary>
/// Tells open pages that something changed in their home, so they fetch themselves again. It says nothing of what, and takes no messages: every
/// change goes through the API. Server push is the one thing gRPC's JSON routes can't express (Mise's ADR-0004).
/// </summary>
[Authorize(Policy = Policies.Member)]
internal sealed class FeedingHub(Live live, IChangeSignal changes) : Hub
{
    /// <summary>The pages open in the home this is for, and no other's. The home is the connection's own, and never something a page says.</summary>
    internal static string OfThisHome => $"home {CurrentHome.Id:N}";

    /// <summary>Not a message a page can send: it's called as one connects, and tells it which version it should be showing. It listens first, or a change in between would be missed.</summary>
    public override async Task OnConnectedAsync()
    {
        changes.Follow();
        await Groups.AddToGroupAsync(Context.ConnectionId, OfThisHome);
        await Clients.Caller.SendAsync("changed", live.Version);
    }
}
