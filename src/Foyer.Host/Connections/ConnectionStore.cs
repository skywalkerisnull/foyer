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
internal sealed class ConnectionStore(IServiceScopeFactory scopes, IDataProtectionProvider keys, TimeProvider clock)
{
    public const string HomeAssistant = "home-assistant", Microsoft365 = "microsoft-365";

    /// <summary>How often that it's still working is written down.</summary>
    private static readonly TimeSpan Note = TimeSpan.FromMinutes(5);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.connections.v1");

    public Task<ConnectionEntity?> FindAsync(string service, Guid? person, CancellationToken ct) =>
        AskAsync(db => db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Service == service && c.PersonId == person, ct));

    public Task<List<ConnectionEntity>> OfAsync(Guid? person, CancellationToken ct) =>
        AskAsync(db => db.Connections.AsNoTracking().Where(c => c.PersonId == null || c.PersonId == person).ToListAsync(ct));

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

    /// <summary>In place of any there was. It's another connection from then on: what's still going on with the old one can't change it.</summary>
    public Task SaveAsync(string service, Guid? person, string account, string? address, string secret, CancellationToken ct)
    {
        var (id, now, called, kept) = (Guid.CreateVersion7(), clock.GetUtcNow(), account.Length > 200 ? account[..200] : account, protector.Protect(secret));
        return AskAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO home.connections (id, service, person_id, account, address, secret, state, connected_at, worked_at) VALUES ({id}, {service}, {person}, {called}, {address}, {kept}, {ConnectionEntity.Working}, {now}, {now})
            ON CONFLICT (service, person_id) DO UPDATE SET id = excluded.id, account = excluded.account, address = excluded.address, secret = excluded.secret, state = excluded.state,
                connected_at = excluded.connected_at, worked_at = excluded.worked_at
            """, ct));
    }

    public Task ReplaceSecretAsync(Guid id, string secret, CancellationToken ct)
    {
        var kept = protector.Protect(secret);
        return AskAsync(db => db.Connections.Where(c => c.Id == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.Secret, kept), ct));
    }

    public Task RemoveAsync(string service, Guid? person, CancellationToken ct) => AskAsync(db => db.Connections.Where(c => c.Service == service && c.PersonId == person).ExecuteDeleteAsync(ct));

    /// <summary>On a connection of its own: a page's pieces may each ask something at once.</summary>
    private async Task<T> AskAsync<T>(Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }

    /// <summary>Uses it, and writes down how that went. One that only a person can put right stays so until they do.</summary>
    public async Task<T> UseAsync<T>(ConnectionEntity connection, Func<Task<T>> use)
    {
        try
        {
            var result = await use();
            var now = clock.GetUtcNow();
            if (connection.State != ConnectionEntity.Working || connection.WorkedAt is not { } worked || now - worked > Note)
            {
                await AskAsync(db => db.Connections.Where(c => c.Id == connection.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, ConnectionEntity.Working).SetProperty(x => x.WorkedAt, now), CancellationToken.None));
            }

            return result;
        }
        catch (ConnectionException ex)
        {
            var state = ex.Again ? ConnectionEntity.NeedsAgain : ConnectionEntity.Failing;
            if (connection.State != state) await AskAsync(db => db.Connections.Where(c => c.Id == connection.Id && c.State != ConnectionEntity.NeedsAgain).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, state), CancellationToken.None));
            throw;
        }
    }
}
