using System.Net;
using System.Net.Sockets;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Lumen;
using Foyer.Host.Models;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Services;

/// <summary>What changing a service does: what may be kept, what has to be given again, and what no longer holds once it's changed.</summary>
internal sealed class ServiceChanges(ServiceStore store, HouseholdSettings settings, SettingsReader reader, IConfiguration configuration)
{
    /// <summary>
    /// Keeps what was given. A secret left empty stays, for the address it was given with and no other. Null when it's done; otherwise what's wrong, and nothing is changed.
    /// </summary>
    public async Task<Wrong?> SaveAsync(ServiceKind kind, ServiceValues given, Guid? by, CancellationToken ct)
    {
        Wrong? wrong = null;
        // A whole address, name and all, pasted in: it's then the whole of it, whatever was there.
        var pasted = kind == ServiceKind.Camera && HomeAddress.Split(given["address"].Trim()) is { UserInfo.Length: > 0 };
        given = kind.Taken(given);
        if (kind.Address is { } field && kind != ServiceKind.Google && await AddressRefusedAsync(given[field], ct) is { } refused) return new(field, refused);
        await settings.ChangeAsync(async (db, cancel) =>
        {
            var row = await store.RowAsync(db, kind, cancel);
            var before = store.Kept(kind, row);
            var values = Merge(kind, given, before, pasted, out wrong);
            if (wrong is not null || (wrong = kind.Check(values)) is not null) return null;
            if (before is not null && Same(before, values)) return null;
            await store.WriteAsync(db, kind, values, cancel);
            var drop = await NoLongerAsync(db, kind, before, values, cancel);
            var secretOnly = before is not null && kind.Address is { } at && before[at] == values[at] && kind.Secrets.Any(s => before[s] != values[s]);
            await store.NoteAsync(db, kind, before is null ? null : "set", before is null ? "set" : secretOnly ? "secret" : "changed", by, cancel);
            return drop;
        }, by, ct);
        if (wrong is null && kind == ServiceKind.Gateway) await SayOnAsync(ct);
        return wrong;
    }

    public Task RemoveAsync(ServiceKind kind, Guid? by, CancellationToken ct) => settings.ChangeAsync(async (db, cancel) =>
    {
        var row = await store.RowAsync(db, kind, cancel);
        var before = store.Kept(kind, row);
        if (row is null || (before is not null && kind.Removed is not null && !kind.IsSet(before))) return null;
        // What has to be told to stop is left an empty one to hear it from.
        if (kind.Removed is { } left) await store.WriteAsync(db, kind, left, cancel);
        else await db.Connections.Where(c => c.Id == row.Id).ExecuteDeleteAsync(cancel);
        var drop = await NoLongerAsync(db, kind, before, ServiceValues.None, cancel);
        await store.NoteAsync(db, kind, "set", null, by, cancel);
        return drop;
    }, by, ct);

    /// <summary>
    /// Copies what the server's files say into Foyer's own keeping, secrets and all, without showing any. It's the same service, so what was agreed and chosen holds. The files go on winning until they're
    /// taken out of them.
    /// </summary>
    public async Task<Wrong?> KeepFromFilesAsync(ServiceKind kind, Guid? by, CancellationToken ct)
    {
        if (!store.InFiles(kind)) return new("", "The server's files don't give it.");
        var values = store.FileValues(kind);
        const string Cant = "What the server's files say can't be kept here as it is. ";
        if (kind.Check(values) is { } wrong) return new("", Cant + wrong.Says);
        // From here it'd be called as anything given on a page is, so it has to be somewhere a page could give.
        if (kind.Address is not null && kind != ServiceKind.Google && await AddressRefusedAsync(values["address"], ct) is { } refused) return new("", Cant + refused);
        await settings.ChangeAsync(async (db, cancel) =>
        {
            var before = store.Kept(kind, await store.RowAsync(db, kind, cancel));
            if (before is not null && Same(before, values)) return null;
            await store.WriteAsync(db, kind, values, cancel);
            await store.NoteAsync(db, kind, before is null ? null : "set", "kept", by, cancel);
            return [];
        }, by, ct);
        // The switch for all of AI stays as it is: copying never turns it on or off.
        if (kind == ServiceKind.Gateway) await settings.KeepAsItIsAsync(LumenSettings.On, ct);
        return null;
    }

    /// <summary>
    /// The switch for all of AI is on by default only where the server's files give a gateway, so for one given here it's said outright, unless somebody has already said. Nothing is sent by that: each app
    /// still has to be agreed to.
    /// </summary>
    private async Task SayOnAsync(CancellationToken ct)
    {
        if (reader.Kept.Says(LumenSettings.On.Id, From.Household) is not null) return;
        try
        {
            await settings.KeepOnAsync(LumenSettings.On, ct);
        }
        catch (SettingRefusedException)
        {
            // The server's files hold it as it is.
        }
    }

    internal const string GatewayFor = "home.gateway_for";

    /// <summary>
    /// A yes is to what's sent going through one gateway, so which one is noted. The server's files can change it without any page knowing, and so can taking their lines out from over an older copy kept here:
    /// looked at as Foyer starts, and on finding another, nothing agreed holds. With none noted yet, the one there is is noted and what's agreed stays.
    /// </summary>
    public async Task NoteGatewayAsync(CancellationToken ct)
    {
        var address = LumenOptions.Of(configuration).BaseUrl.Trim();
        // A copy that's kept and can't be used just now isn't "no gateway": nothing is sent, and nothing is noted.
        if (address.Length == 0 && await store.StateAsync(ServiceKind.Gateway, ct) is { InFiles: false } state && (state.Kept || state.Unreadable)) return;
        await settings.ChangeAsync(async (db, cancel) =>
        {
            var (before, moved) = await NoteGatewayAsync(db, address, cancel);
            if (!moved) return null;
            return before is null || address.Length == 0 ? [] : await db.Set<SettingEntity>().Where(s => s.Id.StartsWith(ModelChoices.Agreement)).Select(s => s.Id).ToListAsync(cancel);
        }, null, ct);
    }

    private static async Task<(string? Before, bool Moved)> NoteGatewayAsync(HomeDbContext db, string address, CancellationToken ct)
    {
        var mark = address.Length == 0 ? "none" : ModelChoices.KeyOf(ServiceKind.Place(address));
        var before = await db.Set<ServerMarkEntity>().Where(s => s.Id == GatewayFor).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (before == mark) return (before, false);
        await db.UpsertAsync(new SettingEntity { Id = GatewayFor, Value = mark, ChangedBy = null, ChangedAt = DateTimeOffset.UtcNow }, ct, change: s => new { s.Value, s.ChangedBy, s.ChangedAt });
        return (before, true);
    }

    internal static bool Same(ServiceValues a, ServiceValues b) =>
        a.Models.SequenceEqual(b.Models) && a.Fields.Where(f => f.Value.Length > 0).OrderBy(f => f.Key).SequenceEqual(b.Fields.Where(f => f.Value.Length > 0).OrderBy(f => f.Key));

    private static ServiceValues Merge(ServiceKind kind, ServiceValues given, ServiceValues? before, bool pasted, out Wrong? wrong)
    {
        wrong = null;
        var fields = given.Fields.ToDictionary(f => f.Key, f => f.Value.Trim(), StringComparer.Ordinal);
        if (kind == ServiceKind.Camera && before is not null && !pasted)
        {
            // Only where it leads is ever shown, so that sent back as it was means the whole of it.
            if (HomeAddress.Split(before["address"]) is var (_, origin, _) && fields.GetValueOrDefault("address") == origin) fields["address"] = before["address"];
            if (before["source"].Length > 0 && fields.GetValueOrDefault("address") == before["address"] && fields.GetValueOrDefault("user") == before["user"] && fields.GetValueOrDefault("password") is not { Length: > 0 })
            {
                fields["source"] = before["source"];
            }
        }

        foreach (var secret in kind.Secrets)
        {
            if (fields.GetValueOrDefault(secret) is { Length: > 0 } || before is null || before[secret].Length == 0) continue;
            if (ServiceKind.SamePlace(before[kind.Address!], fields.GetValueOrDefault(kind.Address!) ?? "")) fields[secret] = before[secret];
            else wrong = new(secret, kind == ServiceKind.Google ? "Give this client ID's secret too." : $"Give the {secret} again: it's only ever sent to the address it was given with.");
        }

        var models = given.Models.Select(m => new ModelLine(m.Alias.Trim(), m.Title.Trim(), m.SentTo.Trim())).ToList();
        if (kind == ServiceKind.Gateway)
        {
            // The usual one is never made by a page: one the files had stays while it's still the model it was.
            var usual = before?["usual"] ?? "";
            var still = before is not null && before.Models.FirstOrDefault(m => m.Alias == usual) is { } was && models.Any(m => m.Alias == was.Alias && m.SentTo == was.SentTo)
                && ServiceKind.SamePlace(before["address"], fields.GetValueOrDefault("address") ?? "");
            fields["usual"] = still ? usual : "";
        }

        return new(fields, models);
    }

    /// <summary>
    /// What was chosen or agreed that no longer holds (ADR-0011). A gateway somewhere else, and what's sent goes another way: nothing agreed holds. A model that's new, gone or sends elsewhere is chosen
    /// nowhere, and a yes to a recipient no model has any more goes with it.
    /// </summary>
    private static async Task<IReadOnlyList<string>> NoLongerAsync(HomeDbContext db, ServiceKind kind, ServiceValues? before, ServiceValues now, CancellationToken ct)
    {
        if (kind == ServiceKind.Google)
        {
            if (before is not null && before["client_id"] != now["client_id"])
            {
                await db.Connections.Where(c => c.Service == ConnectionStore.Google && c.PersonId != null).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, ConnectionEntity.NeedsAgain), ct);
            }

            return [];
        }

        if (kind != ServiceKind.Gateway) return [];
        await NoteGatewayAsync(db, now["address"], ct);
        var rows = await db.Set<SettingEntity>().AsNoTracking().Where(s => s.Id.StartsWith(ModelChoices.Choice) || s.Id.StartsWith(ModelChoices.Agreement)).Select(s => new { s.Id, s.Value }).ToListAsync(ct);
        var elsewhere = before is null || !ServiceKind.SamePlace(before["address"], now["address"]);
        var (had, has) = (before?.Models ?? [], now.Models);
        var changed = had.Where(m => !has.Any(n => n.Alias == m.Alias && n.SentTo == m.SentTo)).Concat(has.Where(n => !had.Any(m => m.Alias == n.Alias && m.SentTo == n.SentTo))).Select(m => m.Alias).ToHashSet(StringComparer.Ordinal);
        var unheld = had.Select(m => m.SentTo).Where(to => !has.Any(n => n.SentTo == to)).Select(to => ":" + ModelChoices.KeyOf(to)).ToList();
        return [.. rows.Where(r => ModelChoices.IsAgreement(r.Id) ? elsewhere || unheld.Any(k => r.Id.EndsWith(k, StringComparison.Ordinal)) : r.Value is { } alias && changed.Contains(alias)).Select(r => r.Id)];
    }

    /// <summary>Why an address can't be called, or null. One that can't be looked up just now is taken: it's looked at again each time something connects.</summary>
    private async Task<string?> AddressRefusedAsync(string address, CancellationToken ct)
    {
        const string Refused = "Foyer can't call that address: it's this server itself, one of Foyer's own containers, or a link-local one.";
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var at) || at.Host.Length == 0) return null;
        var host = at.IdnHost.TrimEnd('.').ToLowerInvariant();
        var ours = HomeAddress.Ours(configuration);
        if (ours.Containers.Contains(host) || ours.Listeners.Any(l => l.Port == (at.Port > 0 ? at.Port : at.Scheme == "rtsps" ? 322 : 554) && l.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) || host.EndsWith(".localhost", StringComparison.Ordinal)) return Refused;
        var addresses = await LookUpAsync(host, ct);
        var port = at.Port > 0 ? at.Port : at.Scheme == "rtsps" ? 322 : 554;
        return (await HomeAddress.AllowedAsync(host, port, addresses, ours, ct)).Length < addresses.Length ? Refused : null;
    }

    private static async Task<IPAddress[]> LookUpAsync(string host, CancellationToken ct)
    {
        // A number needs no looking up, and asking about 0.0.0.0 fails.
        if (IPAddress.TryParse(host, out var said)) return [said];
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            return await Dns.GetHostAddressesAsync(host, wait.Token);
        }
        catch (Exception e) when (e is SocketException or ArgumentException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return [];
        }
    }
}
