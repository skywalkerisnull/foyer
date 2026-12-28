using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Assistants;
using Foyer.Host.Data;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>Which thing that needs a look, and which time round. Only a hash of it is kept: a title can name a medicine or an amount.</summary>
public sealed partial record AttentionKey(string Part, string Item)
{
    /// <summary>The part, path, title and occasion, or the detail where the part gives no occasion: any change is then something new.</summary>
    public static AttentionKey Of(string part, AttentionItem item)
    {
        var occasion = !string.IsNullOrEmpty(item.Occasion);
        // As JSON, so where one ends and the next begins can't be mistaken.
        return new(part, Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes<string?[]>([part, item.Path, item.Title, occasion ? "occasion" : "detail", occasion ? item.Occasion : item.Detail]))));
    }

    /// <summary>Null when it isn't one.</summary>
    public static AttentionKey? Parse(string? key) => Shape().Match(key ?? "") is { Success: true } m ? new(m.Groups[1].Value, m.Groups[2].Value) : null;

    public override string ToString() => $"{Part}.{Item}";

    [GeneratedRegex(@"\A([a-z][a-z0-9-]{0,39})\.([0-9a-f]{64})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}

/// <summary>
/// What each person has taken off their own "Needs a look". It's applied to what the parts answered, here and nowhere else, so no part knows of it, and the bell,
/// Home and the page, which all ask the API, agree.
/// </summary>
public sealed class ClearedAttention(HomeDbContext db, PersonDirectory people, AssistantStore assistants, TimeProvider clock)
{
    public const int MostAtOnce = 500;
    private static readonly TimeSpan Keep = TimeSpan.FromDays(60);

    /// <summary>What was cleared before this is forgotten, and shows again if it's still there.</summary>
    public DateTimeOffset Oldest => clock.GetUtcNow() - Keep;

    /// <summary>What to show, what they've cleared of it, and what they cleared that can be forgotten: it's old, or its part answered without it. A part that didn't answer says nothing about its own.</summary>
    internal static (IReadOnlyList<Finding> Waiting, IReadOnlyList<Finding> Cleared, IReadOnlyList<ClearedAttentionEntity> Gone) Sort(IReadOnlyList<FromPart<List<AttentionItem>>> parts, IReadOnlyList<ClearedAttentionEntity> cleared, DateTimeOffset oldest)
    {
        var off = cleared.Where(c => c.At >= oldest).Select(c => new AttentionKey(c.Part, c.Item)).ToHashSet();
        var all = parts.SelectMany(p => (p.Answer ?? []).Select(i => (Key: AttentionKey.Of(p.Part.Id, i), Item: i))).ToList();
        var there = all.Select(a => a.Key).ToHashSet();
        var answered = parts.Where(p => p.Answer is not null).Select(p => p.Part.Id).ToHashSet(StringComparer.Ordinal);
        var found = all.ToLookup(a => off.Contains(a.Key), a => new Finding { Part = a.Key.Part, Title = a.Item.Title, Detail = a.Item.Detail, Path = a.Item.Path, Action = a.Item.Action, Key = a.Key.ToString() });
        return ([.. found[false]], [.. found[true]], [.. cleared.Where(c => c.At < oldest || (answered.Contains(c.Part) && !there.Contains(new(c.Part, c.Item))))]);
    }

    public async Task<IReadOnlyList<ClearedAttentionEntity>> OfAsync(ClaimsPrincipal user, CancellationToken ct) =>
        await assistants.PersonAsync(user, ct) is { } me ? await db.ClearedAttention.AsNoTracking().Where(c => c.PersonId == me).ToListAsync(ct) : [];

    public async Task ClearAsync(ClaimsPrincipal user, IReadOnlyList<AttentionKey> keys, CancellationToken ct)
    {
        if (await MineAsync(user, keys, ct) is not ({ } me, var parts, var items)) return;
        var (now, oldest) = (clock.GetUtcNow(), Oldest);
        // In one order, so two at once wait for each other rather than lock each other out.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO home.cleared_attention (person_id, part, item, at)
            SELECT {me}, k.part, k.item, {now} FROM unnest({parts}, {items}) AS k(part, item) ORDER BY k.part, k.item
            ON CONFLICT (person_id, part, item) DO UPDATE SET at = EXCLUDED.at
            """, ct);
        // Everyone's: someone who no longer comes never has theirs looked through.
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM home.cleared_attention c USING (SELECT person_id, part, item FROM home.cleared_attention WHERE at < {oldest} FOR UPDATE SKIP LOCKED) old
            WHERE (c.person_id, c.part, c.item) = (old.person_id, old.part, old.item)
            """, ct);
    }

    public async Task PutBackAsync(ClaimsPrincipal user, IReadOnlyList<AttentionKey> keys, CancellationToken ct)
    {
        if (await MineAsync(user, keys, ct) is not ({ } me, var parts, var items)) return;
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM home.cleared_attention c USING (SELECT x.part, x.item FROM home.cleared_attention x JOIN unnest({parts}, {items}) AS k(part, item) ON x.part = k.part AND x.item = k.item
                WHERE x.person_id = {me} ORDER BY x.part, x.item FOR UPDATE OF x) gone
            WHERE c.person_id = {me} AND c.part = gone.part AND c.item = gone.item
            """, ct);
    }

    /// <summary>Unless it has been cleared again since it was read. The bell and the page often ask together, so one leaves to the other what it's already deleting.</summary>
    public async Task ForgetAsync(IReadOnlyList<ClearedAttentionEntity> gone, CancellationToken ct)
    {
        if (gone.Count == 0) return;
        var (me, parts, items, at) = (gone[0].PersonId, gone.Select(g => g.Part).ToArray(), gone.Select(g => g.Item).ToArray(), gone.Select(g => g.At).ToArray());
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM home.cleared_attention c USING (SELECT x.part, x.item FROM home.cleared_attention x JOIN unnest({parts}, {items}, {at}) AS k(part, item, at) ON x.part = k.part AND x.item = k.item AND x.at = k.at
                WHERE x.person_id = {me} FOR UPDATE OF x SKIP LOCKED) old
            WHERE c.person_id = {me} AND c.part = old.part AND c.item = old.item
            """, ct);
    }

    /// <summary>Always the caller's own. An assistant reaches only what's in parts it was let look in.</summary>
    private async Task<(Guid? Me, string[] Parts, string[] Items)> MineAsync(ClaimsPrincipal user, IReadOnlyList<AttentionKey> keys, CancellationToken ct)
    {
        var me = await assistants.PersonAsync(user, ct);
        if (user.IsAssistant())
        {
            var grants = await assistants.GrantsAsync(user, ct);
            keys = [.. keys.Where(k => grants.ContainsKey(k.Part))];
        }
        else if (me is null && PeopleRules.Read(user) is { } signIn)
        {
            me = (await people.EnsureAsync(signIn, ct)).Id;
        }

        return (me, [.. keys.Select(k => k.Part)], [.. keys.Select(k => k.Item)]);
    }
}
