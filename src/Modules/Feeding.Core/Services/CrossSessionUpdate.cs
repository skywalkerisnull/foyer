namespace Feeding.Services;

/// <summary>
/// Represents a cross-session update notification for SignalR push
/// </summary>
public class CrossSessionUpdate
{
    public string Id { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int EntityId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public object? Data { get; set; }
    public string? OriginSessionId { get; set; }
}
