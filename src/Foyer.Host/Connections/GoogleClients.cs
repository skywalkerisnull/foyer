using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Connections;

/// <summary>Foyer's own client at Google, which each person's Google Calendar is connected through.</summary>
internal sealed record GoogleCredentials(string Id, string Secret);

/// <summary>How the client is, without its secret.</summary>
/// <param name="Id">Empty when there's none.</param>
/// <param name="Unreadable">One is kept whose secret can't be read any more.</param>
internal sealed record GoogleClientState(string Id, bool Set, bool InFiles, bool Unreadable);

/// <summary>
/// Where the client comes from: the server's files (<c>Google:ClientId</c> and <c>Google:ClientSecret</c>) when they give either, and otherwise what whoever runs Foyer gave on Running
/// Foyer, kept as a connection of the household's is, its secret encrypted with them. It's asked of the database each time, so a change holds at once in every container.
/// </summary>
internal sealed class GoogleClients(IConfiguration configuration, ConnectionStore store, IServiceScopeFactory scopes, TimeProvider clock)
{
    /// <summary>Its name in <c>home.connections</c>. No person's, and not one that's listed or disconnected there.</summary>
    public const string Service = "google-client";
    /// <summary>What its changes are called in the history of Running Foyer. It isn't a setting, whose values are shown.</summary>
    public const string History = "home.google_client";
    private const string Suffix = ".apps.googleusercontent.com";

    private string FiledId => configuration["Google:ClientId"]?.Trim() ?? "";
    private string FiledSecret => configuration["Google:ClientSecret"]?.Trim() ?? "";
    public bool InFiles => FiledId.Length > 0 || FiledSecret.Length > 0;

    /// <summary>Null while Google isn't set up.</summary>
    public async Task<GoogleCredentials?> CurrentAsync(CancellationToken ct)
    {
        if (InFiles) return FiledId.Length > 0 && FiledSecret.Length > 0 ? new(FiledId, FiledSecret) : null;
        if (await store.FindAsync(Service, null, ct) is not { } kept) return null;
        try
        {
            return new(kept.Account, store.SecretOf(kept));
        }
        catch (ConnectionException)
        {
            return null;
        }
    }

    public async Task<GoogleClientState> StateAsync(CancellationToken ct)
    {
        var current = await CurrentAsync(ct);
        if (InFiles) return new(FiledId, current is not null, true, false);
        var kept = await store.FindAsync(Service, null, ct);
        return new(kept?.Account ?? "", current is not null, false, kept is not null && current is null);
    }

    /// <summary>What's wrong with what was given, by the name of the field; null when it can be kept. It's never said back.</summary>
    public static (string Field, string Says)? Wrong(string id, string secret) =>
        id.Length is 0 or > 200 || !id.EndsWith(Suffix, StringComparison.Ordinal) || id.Length == Suffix.Length || !Plain(id) ? ("client_id", $"A client ID from Google ends in {Suffix} and has no spaces.")
            : secret.Length > 200 || !Plain(secret) ? ("client_secret", "A client secret has no spaces in it. Copy it again from Google.")
            : null;

    private static bool Plain(string text) => text.All(c => c is > ' ' and <= '~');

    /// <returns>False when the id is another than is kept and no secret came with it; nothing is changed then.</returns>
    public Task<bool> SaveAsync(string id, string secret, Guid? by, CancellationToken ct) => ChangeAsync(async (db, kept) =>
    {
        var same = kept is not null && kept.Account == id;
        if (secret.Length == 0) return same && Readable(kept!);
        // The same two again is no change.
        if (same && Readable(kept!) && store.SecretOf(kept!) == secret) return true;
        await db.UpsertAsync(new ConnectionEntity
        {
            Id = Guid.CreateVersion7(), Service = Service, PersonId = null, Account = id, Secret = store.Protect(secret), State = ConnectionEntity.Working, ConnectedAt = clock.GetUtcNow(),
        }, CancellationToken.None, on: c => new { c.Service, c.PersonId }, change: c => new { c.Id, c.Account, c.Secret, c.State, c.ConnectedAt });
        // What people agreed to was with the client there was.
        if (kept is not null && !same) await AskAgainAsync(db);
        await NoteAsync(db, kept is null ? null : "set", kept is null ? "set" : same ? "secret" : "changed", by);
        return true;
    }, ct);

    public Task RemoveAsync(Guid? by, CancellationToken ct) => ChangeAsync(async (db, kept) =>
    {
        if (kept is null) return true;
        await db.Connections.Where(c => c.Id == kept.Id).ExecuteDeleteAsync(CancellationToken.None);
        await AskAgainAsync(db);
        await NoteAsync(db, "set", null, by);
        return true;
    }, ct);

    private bool Readable(ConnectionEntity kept)
    {
        try
        {
            return store.SecretOf(kept).Length > 0;
        }
        catch (ConnectionException)
        {
            return false;
        }
    }

    /// <summary>All of a change or none of it: the client, who has to connect again, and the note of it.</summary>
    private async Task<bool> ChangeAsync(Func<HomeDbContext, ConnectionEntity?, Task<bool>> change, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var kept = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Service == Service && c.PersonId == null, ct);
        if (!await change(db, kept)) return false;
        // Begun, it isn't stopped by a phone that's gone away.
        await transaction.CommitAsync(CancellationToken.None);
        return true;
    }

    private static Task AskAgainAsync(HomeDbContext db) => db.Connections.Where(c => c.Service == ConnectionStore.Google && c.PersonId != null)
        .ExecuteUpdateAsync(c => c.SetProperty(x => x.State, ConnectionEntity.NeedsAgain), CancellationToken.None);

    /// <summary>That it was changed, and never to what.</summary>
    private Task NoteAsync(HomeDbContext db, string? before, string? after, Guid? by) => db.BulkInsertAsync([new SettingChangeEntity
    {
        Setting = History, Level = (short)Home.From.Platform, Subject = "", ValueBefore = before, Value = after, ChangedBy = by, At = clock.GetUtcNow(),
    }], CancellationToken.None);
}
