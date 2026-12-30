namespace Feeding.Services.Ambient;

/// <summary>
/// Binds the <c>Ecowitt</c> config section. The app polls the gateway's local
/// HTTP API on the LAN (no cloud, no auth) — same posture as the other LAN
/// integrations (camera/MediaMTX).
/// </summary>
public sealed class EcowittOptions
{
    public const string SectionName = "Ecowitt";

    /// <summary>Gateway base URL, e.g. <c>http://192.0.2.13</c>. Empty: nothing is read, and the log says so.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>When false, the capture service does nothing (e.g. where the device is unreachable).</summary>
    public bool Enabled { get; set; }

    /// <summary>How often to capture a reading, in minutes.</summary>
    public int PollMinutes { get; set; } = 15;

    /// <summary>The channel that is the baby's room / nursery (highlighted in UI + to Lumen). Null = none designated.</summary>
    public int? NurseryChannel { get; set; }
}
