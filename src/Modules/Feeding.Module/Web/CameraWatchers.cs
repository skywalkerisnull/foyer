using Foyer;
using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Web;

/// <summary>
/// Who is watching the camera. The picture goes straight from the gateway to the browser, so Foyer's gate isn't on its way: a browser says every
/// half a minute that it's still watching, through that gate, and one that can't any more has its picture ended at the gateway.
/// </summary>
internal sealed class CameraWatchers(IHttpClientFactory clients, Ways ways, TimeProvider clock, ILogger<CameraWatchers> log) : BackgroundService
{
    private readonly ConcurrentDictionary<(Guid Home, string Session), (string Person, string At, long Seen, bool Shut)> watching = new();

    /// <summary>One the gateway has just begun.</summary>
    public void Began(string session, string person, string at) => watching[(CurrentHome.Id, session)] = (person, at, clock.GetTimestamp(), false);

    /// <summary>False when it's someone else's. One not known here was begun before this server was, if it looks like the gateway's: more than a few aren't.</summary>
    public bool Saw(string session, string person, string at)
    {
        var mine = (Home: CurrentHome.Id, session);
        if (!watching.ContainsKey(mine) && (!Guid.TryParse(session, out _) || watching.Count(w => w.Key.Home == mine.Home && w.Value.Person == person) >= ways.Get(FeedingSettings.CameraWatching))) return false;
        var now = watching.AddOrUpdate(mine, _ => (person, at, clock.GetTimestamp(), false), (_, was) => was.Person == person ? was with { Seen = clock.GetTimestamp() } : was);
        return now.Person == person;
    }

    /// <summary>They may no longer look: all of theirs are ended the next time round, within half a minute.</summary>
    public void Shut(string person)
    {
        var home = CurrentHome.Id;
        foreach (var one in watching.Where(w => w.Key.Home == home && w.Value.Person == person)) watching.TryUpdate(one.Key, one.Value with { Shut = true }, one.Value);
    }

    public void Left(string session) => watching.TryRemove((CurrentHome.Id, session), out _);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) await EndAsync(ways.Get(FeedingSettings.CameraUnwatched), stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Foyer is stopping.
        }
    }

    /// <summary>Ends those shut out, and those not heard from for that long. One the gateway doesn't answer about is tried again next time.</summary>
    public async Task EndAsync(TimeSpan after, CancellationToken ct)
    {
        foreach (var one in watching.Where(w => w.Value.Shut || clock.GetElapsedTime(w.Value.Seen) >= after))
        {
            try
            {
                using var answer = await clients.CreateClient(CameraEndpoints.Client).DeleteAsync($"{one.Value.At}/{one.Key.Session}", ct);
                // Not there, or never was, is as good as ended.
                if (answer.IsSuccessStatusCode || answer.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Gone) watching.TryRemove(one);
                else log.LogWarning("The camera's gateway wouldn't end a picture: {Status}", (int)answer.StatusCode);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "The camera's gateway couldn't be asked to end a picture");
            }
        }
    }
}
