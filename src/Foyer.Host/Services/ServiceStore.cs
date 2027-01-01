using System.Security.Cryptography;
using System.Text.Json;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Services;

/// <summary>How a service is.</summary>
/// <param name="Values">What's in use: the files' where they give it, and otherwise what's kept. Secrets among them, so it never leaves the server as it is.</param>
/// <param name="Kept">There are values kept here, used or not.</param>
/// <param name="Unreadable">What's kept can't be read any more.</param>
/// <param name="Differs">The files give it and the copy kept here says something else.</param>
internal sealed record ServiceState(ServiceKind Kind, ServiceValues Values, bool InFiles, bool Kept, bool Unreadable, bool Differs)
{
    public bool Set => Kind.IsSet(Values);
}

/// <summary>What the configuration of this container says of the services kept on pages.</summary>
internal sealed class ServiceOverlay : ConfigurationProvider, IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

    public void Apply(Dictionary<string, string?> kept)
    {
        if (kept.Count == Data.Count && kept.All(c => Data.TryGetValue(c.Key, out var now) && now == c.Value)) return;
        Data = kept;
        OnReload();
    }
}

/// <summary>
/// The services outside Foyer that whoever runs it sets up (ADR-0019's exception), in one place: kept as a household's connection is, with everything of one encrypted together, and noted in Running Foyer's history
/// without a value. The server's files win where they give a service at all. A change moves the settings' version, so each container takes it up within seconds.
/// </summary>
internal sealed class ServiceStore
{
    private readonly ModuleSet modules;
    private readonly IDataProtector protector;
    private readonly IServiceScopeFactory scopes;
    private readonly TimeProvider clock;
    private readonly bool ignoring;
    private readonly ILogger<ServiceStore> log;
    private readonly IConfiguration files;

    public ServiceStore(ModuleSet modules, IConfiguration configuration, IDataProtectionProvider keys, IServiceScopeFactory scopes, SettingsReader reader, TimeProvider clock, ILogger<ServiceStore> log)
    {
        (this.modules, this.scopes, this.clock, this.log, ignoring) = (modules, scopes, clock, log, reader.Ignoring);
        protector = keys.CreateProtector("foyer.connections.v1");
        // As the server was started with it, before anything of ours is laid over it.
        files = new ConfigurationBuilder().AddInMemoryCollection(configuration.AsEnumerable().Where(c => c.Value is not null)).Build();
    }

    public ServiceOverlay Overlay { get; } = new();

    /// <summary>What its row is called in <c>home.connections</c>. Google's was there first.</summary>
    public static string Row(ServiceKind kind) => kind == ServiceKind.Google ? "google-client" : "service:" + kind.Id;
    /// <summary>What its changes are called in the history. Not a setting's name, whose values are shown.</summary>
    public static string History(ServiceKind kind) => kind == ServiceKind.Google ? "home.google_client" : "home.service." + kind.Id;

    public bool InFiles(ServiceKind kind) => kind.InFiles(files);
    public ServiceValues FileValues(ServiceKind kind) => kind.Read(files);

    public async Task<ServiceState> StateAsync(ServiceKind kind, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await RowAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), kind, ct);
        var (kept, unreadable) = Decode(kind, row);
        var inFiles = InFiles(kind);
        return new(kind, inFiles ? FileValues(kind) : ignoring ? ServiceValues.None : kept ?? ServiceValues.None, inFiles, kept is not null && (kind.Removed is null || kind.IsSet(kept)), unreadable,
            inFiles && kept is not null && (kind.Removed is null || kind.IsSet(kept)) && !ServiceChanges.Same(kept, FileValues(kind)));
    }

    /// <summary>What's in use: the files', where they give it at all, and otherwise what's kept. None while Foyer runs without what's chosen on its pages.</summary>
    public async Task<ServiceValues> CurrentAsync(ServiceKind kind, CancellationToken ct) => InFiles(kind) ? FileValues(kind) : (await StateAsync(kind, ct)).Values;

    /// <summary>Whether the gateway this container goes by is still the one kept, with somebody there to receive it. Inside the transaction of a change.</summary>
    public async Task<bool> StillGatewayAsync(HomeDbContext db, string address, string sentTo, CancellationToken ct) =>
        InFiles(ServiceKind.Gateway) || (Kept(ServiceKind.Gateway, await RowAsync(db, ServiceKind.Gateway, ct)) is { } kept && kept["address"] == address && kept.Models.Any(m => m.SentTo == sentTo));

    /// <summary>
    /// What's kept of each this container uses, as it's to be laid over its configuration (<see cref="ServiceOverlay.Apply"/>). Whatever can't be read is left out: it never stops anything.
    /// </summary>
    public async Task<Dictionary<string, string?>> ReadAsync(HomeDbContext db, CancellationToken ct)
    {
        var all = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var mine = ignoring ? [] : ServiceKind.All.Where(k => (k.Part == ModuleSet.Home ? modules.IsFront : modules.Here.Any(m => m.Info.Id == k.Part)) && !InFiles(k)).ToList();
        // Most containers use none, and are asked nothing.
        if (mine.Count == 0) return all;

        var names = mine.Select(Row).ToList();
        var rows = await db.Connections.AsNoTracking().Where(c => c.PersonId == null && names.Contains(c.Service)).ToListAsync(ct);
        foreach (var kind in mine)
        {
            if (Decode(kind, rows.FirstOrDefault(r => r.Service == Row(kind))) is not ({ } values, _)) continue;
            var gone = kind.Removed is not null && !kind.IsSet(values);
            if (!gone && kind.Check(values) is not null)
            {
                log.LogWarning("What's kept for {Service} can't be used, so it's left out", kind.Title);
                continue;
            }

            foreach (var (key, value) in kind.Configuration(values)) all[key] = value;
            // What is the server's files' own, kept exactly, is their business.
            if (values["source"].Length == 0) all[HomeAddress.FromPage(kind.Id)] = "true";
        }

        return all;
    }

    private (ServiceValues? Values, bool Unreadable) Decode(ServiceKind kind, ConnectionEntity? row)
    {
        if (row is null) return (null, false);
        try
        {
            var said = protector.Unprotect(row.Secret);
            // Google's secret was kept by itself, its client ID beside it.
            if (kind == ServiceKind.Google && !said.StartsWith('{')) return (new(new Dictionary<string, string> { ["client_id"] = row.Account, ["client_secret"] = said }, []), false);
            var read = JsonSerializer.Deserialize<ServiceValues>(said);
            return read?.Fields is null || read.Models is null ? (null, true) : (read, false);
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            return (null, true);
        }
    }

    public async Task<ConnectionEntity?> RowAsync(HomeDbContext db, ServiceKind kind, CancellationToken ct)
    {
        var name = Row(kind);
        return await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Service == name && c.PersonId == null, ct);
    }

    public ServiceValues? Kept(ServiceKind kind, ConnectionEntity? row) => Decode(kind, row).Values;

    /// <summary>Inside the transaction of a change: puts the values in place of any there were.</summary>
    public Task WriteAsync(HomeDbContext db, ServiceKind kind, ServiceValues values, CancellationToken ct)
    {
        var secret = protector.Protect(JsonSerializer.Serialize(values));
        var account = kind == ServiceKind.Google ? values["client_id"] : "";
        return db.UpsertAsync(new ConnectionEntity { Id = Guid.CreateVersion7(), Service = Row(kind), PersonId = null, Account = account, Secret = secret, State = ConnectionEntity.Working, ConnectedAt = clock.GetUtcNow() },
            ct, on: c => new { c.Service, c.PersonId }, change: c => new { c.Id, c.Account, c.Secret, c.State, c.ConnectedAt });
    }

    /// <summary>That it was changed, and never to what.</summary>
    public Task NoteAsync(HomeDbContext db, ServiceKind kind, string? before, string? after, Guid? by, CancellationToken ct) => db.BulkInsertAsync([new SettingChangeEntity
    {
        Setting = History(kind), Level = (short)From.Platform, Subject = "", ValueBefore = before, Value = after, ChangedBy = by, At = clock.GetUtcNow(),
    }], ct);
}
