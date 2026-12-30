namespace Prospera.Server.Imports;

/// <summary>The bank file formats Prospera reads.</summary>
public enum ImportFormat
{
    Csv,
    Ofx,
    Qif,
    /// <summary>Not a file: what a bank feed fetched, as Prospera writes it down (<see cref="Feeds.FeedContent"/>).</summary>
    Feed,
}
