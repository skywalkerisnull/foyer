namespace Foyer.Host.Home;

/// <summary>Which homes are here: one, until Foyer can hold more (ADR-0028). Known before anything is answered.</summary>
internal sealed class Homes
{
    private Guid? one;

    /// <summary>The one home there is, which every address leads to.</summary>
    public Guid One => one ?? throw new InvalidOperationException("Foyer hasn't started yet: it isn't known which home is here.");

    public bool Has(Guid home) => home == One;

    public void Is(Guid home) => one = home;
}
