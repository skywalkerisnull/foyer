using System.Collections.Concurrent;
using System.Globalization;
using Feeding.Module.Api;
using Feeding.Services;
using Foyer;
using Microsoft.AspNetCore.SignalR;

namespace Feeding.Module;

/// <summary>
/// Which version of the home's records is current. A page carries the one it was drawn from, so it can tell whether it missed a change
/// while it wasn't listening. Numbers begin at the time this started: after a restart every open page is behind, and looks again.
/// </summary>
public sealed class Live
{
    private readonly long started = DateTime.UtcNow.Ticks;
    private readonly ConcurrentDictionary<Guid, long> versions = new();

    public string Version => versions.GetValueOrDefault(CurrentHome.Id, started).ToString(CultureInfo.InvariantCulture);
    internal string Next() => versions.AddOrUpdate(CurrentHome.Id, started + 1, (_, was) => was + 1).ToString(CultureInfo.InvariantCulture);
}

/// <summary>Passes each change, from this program or today's app, to every open page of the home it was made in.</summary>
internal sealed class LiveChanges
{
    public LiveChanges(IRealTimeService changes, Live live, IHubContext<FeedingHub> pages) =>
        changes.OnDataChanged += () => pages.Clients.Group(FeedingHub.OfThisHome).SendAsync("changed", live.Next());
}
