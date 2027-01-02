namespace Foyer.Host.Data;

/// <summary>A copy of everything the home keeps that somebody asked for (ADR-0028, section 11). The file is where files are kept, until its time is up.</summary>
public sealed class HomeExportEntity
{
    public const short Making = 1, Ready = 2, Failed = 3;

    public Guid Id { get; set; }
    /// <summary>Only they can get it: what's in it is what they may open. Null once they've gone.</summary>
    public Guid? AskedBy { get; set; }
    public DateTimeOffset AskedAt { get; set; }
    /// <summary>The parts that go in: those they could open as they asked.</summary>
    public string[] Parts { get; set; } = [];
    public short State { get; set; } = Making;
    /// <summary>The container that's making it has it until then. Past it, another begins again.</summary>
    public DateTimeOffset? TakenUntil { get; set; }
    public int Tries { get; set; }
    /// <summary>When it was made, or wasn't.</summary>
    public DateTimeOffset? DoneAt { get; set; }
    public long Size { get; set; }
    /// <summary>Why it couldn't be made, in words for people.</summary>
    public string Problem { get; set; } = "";
}
