namespace Foyer.Host.Home;

/// <summary>Which homes are here: one, until Foyer can hold more (ADR-0028). Known before anything is answered.</summary>
internal sealed class Homes
{
    private Guid? one;

    /// <summary>The one home there is, which every address leads to.</summary>
    public Guid One => one ?? throw new InvalidOperationException("Foyer hasn't started yet: it isn't known which home is here.");

    /// <summary>For what's the whole installation's and has to ask each home.</summary>
    public IReadOnlyList<Guid> All => [One];

    public bool Has(Guid home) => home == One;

    /// <summary>A second is refused. Before that changes, nothing may be begun in the one home as Foyer starts (StartFoyerAsync).</summary>
    public void Is(Guid home) => one = one is null || one == home ? home : throw new InvalidOperationException("There's a home here already, and Foyer can't hold a second yet.");
}
