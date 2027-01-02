using System.Collections.Concurrent;
using Foyer.Host.Infrastructure;

namespace Foyer.UnitTests;

/// <summary>Which proofs have been used, as the database says it for every container (<see cref="UsedProofs"/>).</summary>
internal sealed class UsedHere : IUsedProofs
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> used = new();
    public Task<bool> UseAsync(Guid once, DateTimeOffset until, CancellationToken ct) => Task.FromResult(used.TryAdd(once, until));
}
