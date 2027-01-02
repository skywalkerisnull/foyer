using Foyer.Host.Home;
using Foyer.Host.Parts;
using Npgsql;

namespace Foyer.Host.Remembering;

/// <summary>
/// Keeps what this container remembers of homes from being older than what another has just saved (ADR-0028, section 7): each says which home and which kind of thing changed, and the others read that again. Without it, as while
/// the database is away, what's old is found out a little later: who may open what after a second, and settings when they're next looked for.
/// </summary>
internal sealed class MemorySignal(NpgsqlDataSource data, HomeMemory memory, PartsStore parts, SettingsReader reader, HouseholdSettings settings, ILogger<MemorySignal> logger) : ContainersSignal(data, "foyer_changed", logger)
{
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        memory.Changed += Say;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        memory.Changed -= Say;
        return base.StopAsync(cancellationToken);
    }

    // Nobody waits for the others to hear.
    private void Say(Guid home, string what) => _ = SayAsync(home, what);

    /// <summary>The parts here have stopped. Where another container has them too, it says at once that they're still running.</summary>
    public Task SayStoppedAsync() => SayAsync(null, Stopped);

    private const string Stopped = "parts.stopped";

    protected override async Task HeardAsync(Guid? home, string what)
    {
        if (home is null && what == Stopped)
        {
            await parts.BeatAsync(CancellationToken.None);
            return;
        }

        if (home is not { } changed)
        {
            // Anything may have. Settings aren't thrown away for that, as what asks for them doesn't wait.
            memory.ForgetOwn(but: SettingsReader.What);
            foreach (var one in reader.Homes) await TakeUpAsync(one);
            return;
        }

        using var _ = CurrentHome.Be(changed);
        switch (what)
        {
            case SettingsReader.What:
                if (reader.Homes.Contains(changed)) await TakeUpAsync(changed);
                break;
            case PartsStore.Kept:
                parts.ForgetHere();
                break;
            default:
                memory.ForgetOwnOf(what);
                break;
        }
    }

    private async Task TakeUpAsync(Guid home)
    {
        using var _ = CurrentHome.Be(home);
        await settings.TakeUpAsync(CancellationToken.None);
    }
}
