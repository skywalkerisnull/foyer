using Foyer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Feeding.Module.Api;

/// <summary>
/// Tells open pages that something changed, so they fetch themselves again. It says nothing of what, and takes no messages: every
/// change goes through the API. Server push is the one thing gRPC's JSON routes can't express (Mise's ADR-0004).
/// </summary>
[Authorize(Policy = Policies.Member)]
internal sealed class FeedingHub(Live live) : Hub
{
    /// <summary>
    /// Not a message a page can send: it's called as one connects, and tells it which container it has, and then which version it should be showing. One that had another container before looks again whatever the
    /// version: that one may have gone between saving something and telling of it.
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync("container", live.Container);
        await Clients.Caller.SendAsync("changed", await live.VersionAsync(Context.ConnectionAborted));
    }
}
