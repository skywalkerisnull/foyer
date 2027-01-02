using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using Foyer.Host.Auth;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Connections;

/// <summary>Access tokens, an hour long at most, in memory only; what Foyer asks Microsoft for them with; and who has asked Foyer to wait.</summary>
internal sealed class AccessTokens(IOptions<FoyerAuthOptions> auth)
{
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1), Longest = TimeSpan.FromHours(2);
    private readonly Lazy<X509Certificate2?> certificate = new(() => ClientAssertion.Of(auth.Value));

    /// <summary>Read once and never let go: what signs with it is remembered by its thumbprint, and shared with signing in.</summary>
    public X509Certificate2? Certificate => certificate.Value;

    private readonly ConcurrentDictionary<(Guid Home, Guid Connection), (string Token, DateTimeOffset Until)> kept = new();
    private readonly ConcurrentDictionary<(Guid Home, Guid Connection), (DateTimeOffset Until, int Times)> waits = new();

    /// <summary>A connection's id is random, and no home has another's. It's said all the same, so that one got hold of wrongly gives nothing.</summary>
    private static (Guid, Guid) Of(Guid connection) => (CurrentHome.Id, connection);

    public string? Get(Guid connection, DateTimeOffset now) => kept.TryGetValue(Of(connection), out var k) && now < k.Until ? k.Token : null;
    public void Keep(Guid connection, string token, DateTimeOffset until, DateTimeOffset now)
    {
        foreach (var (over, k) in kept) if (k.Until < now) kept.TryRemove(over, out _);
        kept[Of(connection)] = (token, until);
    }

    /// <summary>Whether there was one.</summary>
    public bool Forget(Guid connection) => kept.TryRemove(Of(connection), out _);

    /// <summary>Whether it was asked to wait, and is still to.</summary>
    public bool Waits(Guid connection, DateTimeOffset now) => waits.TryGetValue(Of(connection), out var w) && now < w.Until;

    /// <summary>Told there's been too much asked: twice as long each time over, and never less than was said.</summary>
    public void Slow(Guid connection, DateTimeOffset now, TimeSpan? said) => waits.AddOrUpdate(Of(connection), _ => (now + For(1, said), 1), (_, w) => (now + For(w.Times + 1, said), w.Times + 1));

    public void Answered(Guid connection) => waits.TryRemove(Of(connection), out _);

    internal static TimeSpan For(int times, TimeSpan? said)
    {
        var own = Shortest * Math.Pow(2, Math.Min(times - 1, 10));
        var wait = said is { } asked && asked > own ? asked : own;
        return wait > Longest ? Longest : wait;
    }
}
