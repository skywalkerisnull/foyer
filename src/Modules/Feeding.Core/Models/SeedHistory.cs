namespace Feeding.Models;

/// <summary>
/// Tracks which data seeders have run and at what version,
/// so seeders are idempotent across restarts and re-deployments.
/// </summary>
public class SeedHistory
{
    public int      Id        { get; set; }
    public string   SeedName  { get; set; } = string.Empty;
    public int      Version   { get; set; }
    public DateTime AppliedAt { get; set; }
}
