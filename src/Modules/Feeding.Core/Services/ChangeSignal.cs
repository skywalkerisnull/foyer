using Foyer;
using Npgsql;

namespace Feeding.Services;

public interface IChangeSignal
{
    /// <summary>Tells the other containers on this database that something of this home's was saved. Call it after saving; it never throws.</summary>
    Task SendAsync();

    /// <summary>Another container saved something of this home's. Of any home's, when it isn't said whose: after nobody listened for a while, or from a version that had one home.</summary>
    event Func<Guid?, Task>? Received;
}

/// <summary>Feeding's own news between containers: a page shows what changed at once, whichever container saved it.</summary>
public sealed class ChangeSignal(NpgsqlDataSource data, ILogger<ChangeSignal> logger) : ContainersSignal(data, "feeding_changed", logger), IChangeSignal
{
    public event Func<Guid?, Task>? Received;

    public Task SendAsync() => SayAsync();

    protected override async Task HeardAsync(Guid? home, string what)
    {
        foreach (var handler in Received?.GetInvocationList().Cast<Func<Guid?, Task>>() ?? [])
        {
            try
            {
                await handler(home);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Something that follows changes failed.");
            }
        }
    }
}
