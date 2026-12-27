using System.Globalization;
using Feeding.Module.Api;
using Feeding.Services;
using Microsoft.AspNetCore.SignalR;

namespace Feeding.Module;

/// <summary>
/// Which version of the records is current. A page carries the one it was drawn from, so it can tell whether it missed a change
/// while it wasn't listening. Numbers begin at the time this started: after a restart every open page is behind, and looks again.
/// </summary>
public sealed class Live
{
    private long version = DateTime.UtcNow.Ticks;

    public string Version => Volatile.Read(ref version).ToString(CultureInfo.InvariantCulture);
    internal string Next() => Interlocked.Increment(ref version).ToString(CultureInfo.InvariantCulture);
}

/// <summary>Passes each change, from this program or today's app, to every open page.</summary>
internal sealed class LiveChanges
{
    public LiveChanges(IRealTimeService changes, Live live, IHubContext<FeedingHub> pages) =>
        changes.OnDataChanged += () => pages.Clients.All.SendAsync("changed", live.Next());
}
