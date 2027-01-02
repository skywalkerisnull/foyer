using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;

namespace Foyer.Host.Accounts;

/// <summary>
/// Passwords and recovery codes are hashed slowly on purpose, and a recovery code takes ten. Two at a time in each container, so that many strangers trying at once keep each other waiting and not the
/// rest of Foyer. Nobody may have the accounts' one connection while they wait here.
/// </summary>
internal sealed class SlowHashes : IDisposable
{
    /// <summary>Of nothing anyone could type, for a name nobody has: looked at, it takes as long as a real one.</summary>
    public string MadeUp { get; } = new PasswordHasher<Account>().HashPassword(null!, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    private readonly SemaphoreSlim turns = new(2, 2);

    public async Task<T> DoAsync<T>(Func<T> work, CancellationToken ct)
    {
        await turns.WaitAsync(ct);
        try
        {
            return await Task.Run(work, ct);
        }
        finally
        {
            turns.Release();
        }
    }

    public void Dispose() => turns.Dispose();
}
