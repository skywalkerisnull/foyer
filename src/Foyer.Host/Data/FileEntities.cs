namespace Foyer.Host.Data;

/// <summary>A file kept in the database, when that's the store chosen (ADR-0024). Only <c>Files/DatabaseStore</c> reads it, and nothing is ever joined to it.</summary>
public sealed class FileEntity
{
    /// <summary>With the id of the part it's one of first.</summary>
    public required string Name { get; set; }
    public required string Type { get; set; }
    public long Size { get; set; }
    public required byte[] Bytes { get; set; }
    public DateTimeOffset KeptAt { get; set; }
}

/// <summary>How it is with one part's files, as the container it runs in last found it: whoever runs Foyer asks the front.</summary>
public sealed class FilesLookedAtEntity
{
    public required string Part { get; set; }

    /// <summary>"volume" and so on; empty when the server's files name none that can be used.</summary>
    public required string Store { get; set; }

    /// <summary>Empty when all is well.</summary>
    public required string Wrong { get; set; }

    /// <summary>How many files its rows name that aren't there.</summary>
    public int Missing { get; set; }
}
