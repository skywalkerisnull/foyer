using System.Security.Cryptography;
using Foyer.Host.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Connections;

/// <summary>Why a service couldn't be used, in words for the person.</summary>
internal sealed class ConnectionException(string message, bool again = false) : Exception(message)
{
    /// <summary>It won't come right by itself: it has to be connected again.</summary>
    public bool Again { get; } = again;
}

/// <summary>What's connected, in <c>home.connections</c>. Secrets go in encrypted and come out only to be used.</summary>
internal sealed class ConnectionStore(HomeDbContext db, IDataProtectionProvider keys, TimeProvider clock)
{
    public const string HomeAssistant = "home-assistant", Microsoft365 = "microsoft-365";

    /// <summary>How often that it's still working is written down.</summary>
    private static readonly TimeSpan Note = TimeSpan.FromMinutes(5);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.connections.v1");

    public Task<ConnectionEntity?> FindAsync(string service, Guid? person, CancellationToken ct) =>
        db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Service == service && c.PersonId == person, ct);

    public Task<List<ConnectionEntity>> OfAsync(Guid? person, CancellationToken ct) =>
        db.Connections.AsNoTracking().Where(c => c.PersonId == null || c.PersonId == person).ToListAsync(ct);

    public string SecretOf(ConnectionEntity connection)
    {
        try
        {
            return protector.Unprotect(connection.Secret);
        }
        catch (CryptographicException)
        {
            // Foyer's keys have been lost or replaced.
            throw new ConnectionException("It needs connecting again.", again: true);
        }
    }

    /// <summary>In place of any there was.</summary>
    public async Task SaveAsync(string service, Guid? person, string account, string? address, string secret, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Connections.Where(c => c.Service == service && c.PersonId == person).ExecuteDeleteAsync(ct);
        var now = clock.GetUtcNow();
        db.Connections.Add(new ConnectionEntity
        {
            Id = Guid.CreateVersion7(), Service = service, PersonId = person, Account = account.Length > 200 ? account[..200] : account, Address = address, Secret = protector.Protect(secret),
            State = ConnectionEntity.Working, ConnectedAt = now, WorkedAt = now,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public Task ReplaceSecretAsync(Guid id, string secret, CancellationToken ct)
    {
        var kept = protector.Protect(secret);
        return db.Connections.Where(c => c.Id == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.Secret, kept), ct);
    }

    public Task RemoveAsync(string service, Guid? person, CancellationToken ct) => db.Connections.Where(c => c.Service == service && c.PersonId == person).ExecuteDeleteAsync(ct);

    /// <summary>Uses it, and writes down how that went. One that only a person can put right stays so until they do.</summary>
    public async Task<T> UseAsync<T>(ConnectionEntity connection, Func<Task<T>> use)
    {
        try
        {
            var result = await use();
            var now = clock.GetUtcNow();
            if (connection.State != ConnectionEntity.Working || connection.WorkedAt is not { } worked || now - worked > Note)
            {
                await db.Connections.Where(c => c.Id == connection.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, ConnectionEntity.Working).SetProperty(x => x.WorkedAt, now), CancellationToken.None);
            }

            return result;
        }
        catch (ConnectionException ex)
        {
            var state = ex.Again ? ConnectionEntity.NeedsAgain : ConnectionEntity.Failing;
            if (connection.State != state) await db.Connections.Where(c => c.Id == connection.Id && c.State != ConnectionEntity.NeedsAgain).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, state), CancellationToken.None);
            throw;
        }
    }
}
