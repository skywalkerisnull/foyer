using System.Security.Cryptography;
using Foyer.Host.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Connections;

/// <summary>Why a service couldn't be used, in words for the person.</summary>
internal sealed class ConnectionException(string message, bool again = false, bool onlyThis = false, bool slow = false) : Exception(message)
{
    /// <summary>Too much has been asked: nothing more for a while.</summary>
    public bool Slow { get; } = slow;

    /// <summary>It's the one thing asked for that can't be had. The connection itself is as it was.</summary>
    public bool OnlyThis { get; } = onlyThis;

    /// <summary>It won't come right by itself: it has to be connected again.</summary>
    public bool Again { get; } = again;
}

/// <summary>What's connected, in <c>home.connections</c>. Secrets go in encrypted and come out only to be used.</summary>
internal sealed class ConnectionStore(IServiceScopeFactory scopes, IDataProtectionProvider keys, TimeProvider clock)
{
    public const string HomeAssistant = "home-assistant", Microsoft365 = "microsoft-365", Google = "google";
    /// <summary>Before the source id of each calendar from Google. Microsoft's have none, as they were here before there was a second service.</summary>
    public const string GooglePrefix = "google:";

    /// <summary>The services with calendars.</summary>
    public static readonly string[] WithCalendars = [Microsoft365, Google];

    /// <summary>How often that it's still working is written down.</summary>
    private static readonly TimeSpan Note = TimeSpan.FromMinutes(5);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.connections.v1");

    public Task<ConnectionEntity?> FindAsync(string service, Guid? person, CancellationToken ct) =>
        AskAsync(db => db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Service == service && c.PersonId == person, ct));

    public Task<List<ConnectionEntity>> OfAsync(Guid? person, CancellationToken ct) =>
        AskAsync(db => db.Connections.AsNoTracking().Where(c => c.PersonId == null || c.PersonId == person).ToListAsync(ct));

    public Task<bool> IsAnothersAsync(string service, string account, Guid person, CancellationToken ct) =>
        AskAsync(db => db.Connections.AnyAsync(c => c.Service == service && c.PersonId != person && c.Account == account, ct));

    /// <summary>As a secret is kept.</summary>
    public string Protect(string secret) => protector.Protect(secret);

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
        return AskAsync(db => db.UpsertAsync(new ConnectionEntity { Id = id, Service = service, PersonId = person, Account = called, Address = address, Secret = kept, State = ConnectionEntity.Working, ConnectedAt = now, WorkedAt = now }, ct,
            on: c => new { c.Service, c.PersonId }, change: c => new { c.Id, c.Account, c.Address, c.Secret, c.State, c.ConnectedAt, c.WorkedAt }));
    }

    public Task ReplaceSecretAsync(Guid id, string secret, CancellationToken ct)
    {
        var kept = protector.Protect(secret);
        return AskAsync(db => db.Connections.Where(c => c.Id == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.Secret, kept), ct));
    }

    /// <summary>With everything read through it, all or nothing: begun, it isn't stopped by a phone that's gone away.</summary>
    public Task RemoveAsync(string service, Guid? person) => AskAsync(async db =>
    {
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        // First, so anything being kept just then is finished and goes too.
        await db.Connections.Where(c => c.Service == service && c.PersonId == person).ExecuteDeleteAsync(CancellationToken.None);
        if (WithCalendars.Contains(service)) await db.Calendars.ComingFrom(service).Where(c => c.PersonId == person).ExecuteDeleteAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        return true;
    });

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
        catch (ConnectionException ex) when (!ex.OnlyThis)
        {
            var state = ex.Again ? ConnectionEntity.NeedsAgain : ConnectionEntity.Failing;
            if (connection.State != state) await AskAsync(db => db.Connections.Where(c => c.Id == connection.Id && c.State != ConnectionEntity.NeedsAgain).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, state), CancellationToken.None));
            throw;
        }
    }
}
