namespace Prospera.Server.Transactions;

/// <summary>
/// The rules for what Prospera links or settles without asking. A home may look nearer or further than usual, and that must never have it do by itself what it would otherwise ask about. So it
/// acts only where the home's own rules, the usual ones, and the tighter and the wider of the two all say the same: near enough for the tighter, and with no rival in the wider.
/// </summary>
/// <param name="Tight">The tighter of the chosen and the usual.</param>
/// <param name="Usual">The usual.</param>
/// <param name="Wide">The wider of the two.</param>
public sealed record ByItself<T>(T Tight, T Usual, T Wide) where T : class
{
    /// <summary>Each of them once: only one in a home that chose nothing else.</summary>
    public IReadOnlyList<T> Each => [.. new[] { Usual, Tight, Wide }.Distinct()];
}
