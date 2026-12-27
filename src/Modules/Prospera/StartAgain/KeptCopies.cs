namespace Prospera.Server.StartAgain;

/// <summary>Copies of all of Prospera's records, each in a schema of its own.</summary>
public sealed class KeptCopies
{
    /// <summary>Tables that are neither copied nor cleared.</summary>
    public static readonly IReadOnlyList<string> LeftAlone = ["__EFMigrationsHistory", "household_version", "start_agains"];

    public const int Most = 3;
}
