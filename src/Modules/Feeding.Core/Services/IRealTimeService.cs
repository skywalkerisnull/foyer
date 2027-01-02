namespace Feeding.Services;

/// <summary>
/// Interface for RealTimeService to enable easier testing
/// </summary>
public interface IRealTimeService
{
    /// <summary>In which home; null when it isn't known, and may be any.</summary>
    event Func<Guid?, Task>? OnDataChanged;
    event Func<Task>? OnTimingUpdate;
    /// <summary>Targeted signal for ambient sensor readings (Ecowitt). Only the
    /// nursery-temperature surfaces subscribe, so the ~5-min poll doesn't force a
    /// global dashboard/timeline refresh on every connected circuit.</summary>
    event Func<Task>? OnEnvironmentChanged;

    Task NotifyFeedingEntryAddedAsync(int entryId, string? userName = null, string? originCircuitId = null);
    Task NotifyMeasurementAddedAsync(int measurementId, string measurementType, string? userName = null, string? originCircuitId = null);
    Task NotifySleepSessionChangedAsync(int sessionId, string changeType, string? userName = null, string? originCircuitId = null);
    Task NotifyTimingUpdate();
    Task NotifyDataChanged();
    Task NotifyEnvironmentChangedAsync();
    
    /// <summary>
    /// Format duration in a human-readable way
    /// </summary>
    string FormatDuration(TimeSpan duration);
    
    /// <summary>
    /// Subscribe to timing updates
    /// </summary>
    void SubscribeToTimingUpdates(Func<Task> callback);
    
    /// <summary>
    /// Unsubscribe from timing updates
    /// </summary>
    void UnsubscribeFromTimingUpdates(Func<Task> callback);
    
    /// <summary>
    /// Register a circuit for real-time updates
    /// </summary>
    void RegisterCallback(Func<CrossSessionUpdate, Task> callback);
    
    /// <summary>
    /// Unregister a circuit from real-time updates
    /// </summary>
    void UnregisterCallback(Func<CrossSessionUpdate, Task> callback);
}