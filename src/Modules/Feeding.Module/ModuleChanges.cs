using System.Data.Common;
using Feeding.Module.Api;
using Feeding.Services;
using Foyer;
using Microsoft.Extensions.Logging;

namespace Feeding.Module;

/// <summary>
/// What the shared services call when they've saved something. It tells the other containers, and raises <see cref="OnDataChanged"/> for changes
/// here and there, for whoever tells the open pages. Each is of one home.
/// </summary>
internal sealed partial class ModuleChanges : IRealTimeService, IDisposable
{
    private readonly IChangeSignal signal;
    private readonly Live live;
    private readonly ILogger<ModuleChanges> log;

    public ModuleChanges(IChangeSignal signal, Live live, ILogger<ModuleChanges> log)
    {
        (this.signal, this.live, this.log) = (signal, live, log);
        signal.Received += RaiseAsync;
    }

    public event Func<Guid?, Task>? OnDataChanged;
    public event Func<Task>? OnEnvironmentChanged { add { } remove { } }
    public event Func<Task>? OnTimingUpdate { add { } remove { } }

    public async Task NotifyDataChanged()
    {
        if (Turn.Now is { } turn)
        {
            // Told when it's over: until then nobody would find anything changed.
            turn.Changed = true;
            return;
        }

        if (CurrentHome.IdOrNone is not null)
        {
            try
            {
                // First, so that whoever is told finds it.
                await live.NextAsync();
            }
            catch (Exception e) when (e is DbException or InvalidOperationException or TimeoutException)
            {
                // What was saved is saved, and isn't to look as if it weren't.
                NotCounted(log, e.GetType().Name);
            }
        }

        await signal.SendAsync();
        await RaiseAsync(CurrentHome.IdOrNone);
    }

    private async Task RaiseAsync(Guid? home)
    {
        foreach (var handler in OnDataChanged?.GetInvocationList().Cast<Func<Guid?, Task>>() ?? []) await handler(home);
    }

    public Task NotifyFeedingEntryAddedAsync(int entryId, string? userName = null, string? originCircuitId = null) => NotifyDataChanged();
    public Task NotifyMeasurementAddedAsync(int measurementId, string measurementType, string? userName = null, string? originCircuitId = null) => NotifyDataChanged();
    public Task NotifySleepSessionChangedAsync(int sessionId, string changeType, string? userName = null, string? originCircuitId = null) => NotifyDataChanged();
    public Task NotifyEnvironmentChangedAsync() => Task.CompletedTask;
    public Task NotifyTimingUpdate() => Task.CompletedTask;
    public string FormatDuration(TimeSpan duration) => duration.TotalMinutes < 60 ? $"{(int)duration.TotalMinutes}m"
        : duration.Minutes > 0 ? $"{(int)duration.TotalHours}h {duration.Minutes}m" : $"{(int)duration.TotalHours}h";
    public void SubscribeToTimingUpdates(Func<Task> callback) { }
    public void UnsubscribeFromTimingUpdates(Func<Task> callback) { }
    public void RegisterCallback(Func<CrossSessionUpdate, Task> callback) { }
    public void UnregisterCallback(Func<CrossSessionUpdate, Task> callback) { }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A change was saved, and couldn't be counted for the open pages: {Kind}. They show it at the next one.")]
    private static partial void NotCounted(ILogger log, string kind);

    public void Dispose() => signal.Received -= RaiseAsync;
}
