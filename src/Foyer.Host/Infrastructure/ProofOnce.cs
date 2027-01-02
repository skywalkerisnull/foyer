using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Foyer.Host.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// Goes with what one of our containers asks another: it's one of ours, for this home and just this question at just this address, once, within half a minute. Made with the keys the containers share, so nothing
/// outside can make one. Whether anyone is signed in doesn't come into it.
/// </summary>
internal abstract class ProofOnce(IDataProtectionProvider keys, string purpose, IUsedProofs used, TimeProvider clock)
{
    private static readonly TimeSpan Lasts = TimeSpan.FromSeconds(30);
    private readonly IDataProtector protector = keys.CreateProtector(purpose);

    private sealed record Said(Guid Once, string Of, DateTimeOffset Until, Guid? Home);

    public string Make(string path, byte[] body) => protector.Protect(JsonSerializer.Serialize(new Said(Guid.NewGuid(), Of(path, body), clock.GetUtcNow() + Lasts, CurrentHome.Id)));

    /// <summary>Whether it's a proof at all, for the home this request is for, before the question it's for is read.</summary>
    public bool IsOne(string? header) => Read(header) is not null;

    /// <summary>Whether it's for this question and hasn't been used, in any container. It has now.</summary>
    public async Task<bool> TakeAsync(string? header, string path, byte[] body, CancellationToken ct) =>
        Read(header) is { } said && said.Of == Of(path, body) && await used.UseAsync(said.Once, said.Until, ct);

    private Said? Read(string? header)
    {
        if (string.IsNullOrEmpty(header)) return null;
        try
        {
            return JsonSerializer.Deserialize<Said>(protector.Unprotect(header)) is { Home: { } home } said && home == CurrentHome.IdOrNone && said.Until >= clock.GetUtcNow() ? said : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static string Of(string path, byte[] body) => Convert.ToHexStringLower(SHA256.HashData([.. Encoding.UTF8.GetBytes(path + "\n"), .. body]));
}

/// <summary>Which proofs have been used.</summary>
internal interface IUsedProofs
{
    /// <summary>Whether it's the first time. When that can't be written down it fails, and the question isn't answered.</summary>
    Task<bool> UseAsync(Guid once, DateTimeOffset until, CancellationToken ct);
}

/// <summary>
/// In <c>home.used_proofs</c>, as the same one may be put to another container of the same part. They're no home's: a random number, and until when it would have been good.
/// </summary>
internal sealed class UsedProofs(IServiceScopeFactory scopes, TimeProvider clock) : IUsedProofs
{
    /// <summary>Kept a little longer than they're good for, as containers' clocks may differ.</summary>
    internal static readonly TimeSpan Longer = TimeSpan.FromMinutes(5);

    public async Task<bool> UseAsync(Guid once, DateTimeOffset until, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var over = clock.GetUtcNow() - Longer;
        await db.UsedProofs.Where(p => p.Until < over).ExecuteDeleteAsync(ct);
        return await db.InsertMissingAsync(new UsedProofEntity { Id = once, Until = until }, ct) == 1;
    }
}
