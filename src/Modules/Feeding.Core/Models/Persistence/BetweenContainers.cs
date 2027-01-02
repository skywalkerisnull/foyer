namespace Feeding.Models.Persistence;

/// <summary>How often a home's records have changed, for pages to tell whether they're behind, whichever container they ask. One row for each home.</summary>
public class RecordsVersion
{
    public const string Records = "records";

    public string What { get; set; } = "";
    public long Number { get; set; }
}

/// <summary>What waits for a person's next page, which may come from another container: the next of its kind takes its place, and it's gone when its time is over.</summary>
public class HeldFile
{
    /// <summary>Their sign-in.</summary>
    public string Person { get; set; } = "";
    public string What { get; set; } = "";
    public Guid Id { get; set; }
    public byte[] Content { get; set; } = [];
    public DateTime Until { get; set; }
}
