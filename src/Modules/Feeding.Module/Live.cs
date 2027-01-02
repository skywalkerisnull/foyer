using System.Data.Common;
using System.Globalization;
using Feeding.Data;
using Feeding.Models.Persistence;
using Feeding.Module.Api;
using Feeding.Services;
using Foyer;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Module;

/// <summary>
/// Which version of a home's records is current. A page carries the one it was drawn from, so it can tell whether it missed a change while it wasn't listening. It's in the database, the same for every container: a page
/// drawn by one and told by another would otherwise never have the number it's told. Counted and not remembered: one that came again would hide a change.
/// </summary>
public class Live(IDbContextFactory<FeedingContext> contexts, TimeProvider clock)
{
    /// <summary>Which container this is, for as long as it runs.</summary>
    public string Container { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Ask before the records themselves: behind is only a look too many, ahead would be a change missed.</summary>
    public virtual async Task<string> VersionAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.Versions.AsNoTracking().Where(v => v.What == RecordsVersion.Records).Select(v => v.Number).FirstOrDefaultAsync(ct)).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>After a change in this home has been saved. By itself: whoever saves holds nothing that others wait for.</summary>
    internal virtual async Task NextAsync()
    {
        await using var db = await contexts.CreateDbContextAsync();
        // Never less than the time, so that after a backup is put back no number comes again that a page may have.
        var least = clock.GetUtcNow().Ticks;
        if (await MoveAsync() == 0 && await db.InsertMissingAsync(new RecordsVersion { What = RecordsVersion.Records, Number = least }, CancellationToken.None) == 0) await MoveAsync();

        Task<int> MoveAsync() => db.Versions.Where(v => v.What == RecordsVersion.Records).ExecuteUpdateAsync(v => v.SetProperty(x => x.Number, x => Math.Max(x.Number + 1, least)));
    }
}

/// <summary>Passes each change, from this container or another, to every page of its home that's open in this one.</summary>
internal sealed partial class LiveChanges
{
    private readonly Live live;
    private readonly ILivePages open;
    private readonly IHubContext<FeedingHub> pages;
    private readonly ILogger<LiveChanges> log;

    public LiveChanges(IRealTimeService changes, Live live, ILivePages open, IHubContext<FeedingHub> pages, ILogger<LiveChanges> log)
    {
        (this.live, this.open, this.pages, this.log) = (live, open, pages, log);
        changes.OnDataChanged += TellAsync;
    }

    /// <param name="changed">None when it could be any home's.</param>
    private async Task TellAsync(Guid? changed)
    {
        foreach (var home in open.Homes.Where(h => changed is null || h == changed))
        {
            using var _ = CurrentHome.Be(home);
            await pages.Clients.Group(LiveGroups.Of(home)).SendAsync("changed", await VersionAsync(moves: changed is null));
        }
    }

    /// <param name="moves">Something may have changed that was never counted, as by a version that counted for itself: then every page is behind.</param>
    private async Task<string> VersionAsync(bool moves)
    {
        try
        {
            if (moves) await live.NextAsync();
            return await live.VersionAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or TimeoutException)
        {
            // None that a page has: each looks again. What was saved is saved.
            Unknown(log, e.GetType().Name);
            return "?" + Guid.NewGuid().ToString("N");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Which version the records are at couldn't be read: {Kind}. Open pages look again.")]
    private static partial void Unknown(ILogger log, string kind);
}
