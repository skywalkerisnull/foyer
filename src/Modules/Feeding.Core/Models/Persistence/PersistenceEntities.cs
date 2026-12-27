namespace Feeding.Models.Persistence;

/// <summary>
/// A DataProtection key (XML), persisted in Postgres so keys survive a
/// container restart/deploy. Without this, every deploy rotates keys — which
/// invalidates auth cookies (forced re-login) and makes any persisted circuit
/// state undecryptable by the new container. See ADR-0010.
/// </summary>
public class DataProtectionKeyRecord
{
    public int Id { get; set; }
    public string FriendlyName { get; set; } = string.Empty;
    public string Xml { get; set; } = string.Empty;
}

/// <summary>
/// A distributed-cache entry. Backs a hand-rolled <c>IDistributedCache</c> (the
/// L2 for <c>HybridCache</c>) so .NET 10 persistent circuits survive a
/// restart/deploy and the client can resume instead of reload. Hand-rolled over
/// EF to avoid a third-party Postgres cache package. See ADR-0010.
/// </summary>
public class DistributedCacheEntry
{
    /// <summary>The cache key.</summary>
    public string Id { get; set; } = string.Empty;
    public byte[] Value { get; set; } = Array.Empty<byte>();
    /// <summary>Effective expiry (advanced by sliding reads, capped by absolute).</summary>
    public DateTime ExpiresAtUtc { get; set; }
    /// <summary>Hard cap for sliding expiration, if any.</summary>
    public DateTime? AbsoluteExpirationUtc { get; set; }
    /// <summary>Sliding window in ticks, if any.</summary>
    public long? SlidingTicks { get; set; }
}
