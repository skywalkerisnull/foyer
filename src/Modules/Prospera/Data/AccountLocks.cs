using Microsoft.EntityFrameworkCore;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Data;

/// <summary>
/// Locks account rows until the current transaction ends, so what is checked about them still holds when it commits. Rows are
/// taken in one order, so two requests never wait for each other.
/// </summary>
internal static class AccountLocks
{
    /// <summary>Locks and loads these accounts, with their owners; one that doesn't exist is absent.</summary>
    public static async Task<IReadOnlyDictionary<Guid, AccountEntity>> LockAccountsAsync(this ProsperaDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("A lock needs a transaction to hold it.");
        var wanted = ids.Distinct().ToArray();
        await db.Accounts.Where(a => wanted.Contains(a.Id)).OrderBy(a => a.Id).ForUpdate().Select(a => a.Id).ToListAsync(ct);
        // Read after the lock is held, so this is what the last writer left.
        return await db.Accounts.Include(a => a.Shares).ThenInclude(s => s.Person).Where(a => wanted.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
    }

    /// <summary>Locks and loads one account. NOT_FOUND when it doesn't exist.</summary>
    public static async Task<AccountEntity> LockAccountAsync(this ProsperaDbContext db, Guid id, CancellationToken ct) =>
        (await db.LockAccountsAsync([id], ct)).GetValueOrDefault(id) ?? throw RpcErrors.NotFound("Account");

    /// <summary>FAILED_PRECONDITION when the account is closed: nothing on it changes until it is reopened.</summary>
    public static AccountEntity RequireOpen(this AccountEntity account) =>
        account.ClosedOn is null ? account : throw RpcErrors.Precondition("This account is closed. Reopen it first.");
}
