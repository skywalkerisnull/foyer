namespace Prospera.Server.Data;

/// <summary>What money in is when it gives back some of what was spent in its category. Either counts there as that much less spent.</summary>
public enum MoneyBackKind
{
    /// <summary>It isn't money back.</summary>
    None,
    /// <summary>Who was paid gave it back.</summary>
    Refund,
    /// <summary>Somebody else paid part of it, maybe before it was paid.</summary>
    Rebate,
}
