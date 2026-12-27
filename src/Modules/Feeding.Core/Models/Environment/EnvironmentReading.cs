namespace Feeding.Models.Environment;

/// <summary>
/// A point-in-time ambient reading from an environment sensor (e.g. an Ecowitt
/// WH31 channel). Append-only telemetry — captured on a schedule so Lumen can
/// correlate room conditions with sleep/feeding, and the UI can show "now".
/// </summary>
public class EnvironmentReading
{
    public int Id { get; set; }

    /// <summary>When the reading was captured (UTC, <c>timestamp with time zone</c>).</summary>
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Where it came from, e.g. "ecowitt".</summary>
    public string Source { get; set; } = "ecowitt";

    /// <summary>Sensor channel (0 = the gateway's own indoor sensor).</summary>
    public int Channel { get; set; }

    /// <summary>Human room/sensor name as configured on the device (e.g. "G - Guest Bedroom").</summary>
    public string SensorName { get; set; } = string.Empty;

    public decimal TemperatureCelsius { get; set; }

    public int? HumidityPercent { get; set; }
}
