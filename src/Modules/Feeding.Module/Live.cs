using System.Globalization;
using Feeding.Module.Api;
using Feeding.Services;
using Foyer;
using Microsoft.AspNetCore.SignalR;

namespace Feeding.Module;

/// <summary>
/// Which version of a home's records is current. A page carries the one it was drawn from, so it can tell whether it missed a change
/// while it wasn't listening. Numbers begin at the time they're first asked for: after a restart every open page is behind, and looks again.
/// </summary>
public sealed class Live(HomeMemory memory)
{
    private sealed class Counted
    {
        // Later than any before it, so it never comes back to one a page has.
        public long Changes = DateTime.UtcNow.Ticks;
    }

    /// <summary>Changes that could be any home's.</summary>
    private long everybodys;

    public string Version => Text(Volatile.Read(ref Mine.Changes));

    /// <summary>After a change in this home.</summary>
    internal string Next() => Text(Interlocked.Increment(ref Mine.Changes));

    /// <summary>After one in who knows which: every page of every home is behind.</summary>
    internal void NextOfAll() => Interlocked.Increment(ref everybodys);

    private Counted Mine => memory.Of("feeding.live", () => new Counted());
    private string Text(long changes) => (changes + Volatile.Read(ref everybodys)).ToString(CultureInfo.InvariantCulture);
}

/// <summary>Passes each change, from this container or another, to every open page of the home it's in.</summary>
internal sealed class LiveChanges
{
    private readonly Live live;
    private readonly ILivePages open;
    private readonly IHubContext<FeedingHub> pages;

    public LiveChanges(IRealTimeService changes, Live live, ILivePages open, IHubContext<FeedingHub> pages)
    {
        (this.live, this.open, this.pages) = (live, open, pages);
        changes.OnDataChanged += TellAsync;
    }

    private async Task TellAsync(Guid? changed)
    {
        if (changed is { } home)
        {
            using var _ = CurrentHome.Be(home);
            await pages.Clients.Group(LiveGroups.Of(home)).SendAsync("changed", live.Next());
            return;
        }

        live.NextOfAll();
        foreach (var one in open.Homes)
        {
            using var _ = CurrentHome.Be(one);
            await pages.Clients.Group(LiveGroups.Of(one)).SendAsync("changed", live.Version);
        }
    }
}
