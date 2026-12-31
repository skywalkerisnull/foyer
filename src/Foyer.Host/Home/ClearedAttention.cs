using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Assistants;
using Foyer.Host.Data;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>Which thing that needs a look, and which time round. Only a hash of it is kept: a title can name a medicine or an amount.</summary>
public sealed partial record AttentionKey(string Part, string Item)
{
    /// <summary>The part's own name for it, where it gave one, and which time round: ids, so they can be in the key, and the part can be told of it without being asked. Null otherwise.</summary>
    public string? About { get; private init; }

    public string? Occasion { get; private init; }

    /// <summary>What the hash was made of is no part of which it is.</summary>
    public bool Equals(AttentionKey? other) => other is not null && (Part, Item) == (other.Part, other.Item);

    public override int GetHashCode() => (Part, Item).GetHashCode();

    /// <summary>A kept notice's own.</summary>
    internal static AttentionKey Kept(NoticeEntity notice) => new(notice.Part, notice.Item) { About = notice.About, Occasion = notice.About is null ? null : notice.Occasion ?? "" };

    /// <summary>
    /// The part and what the item is about and its occasion, where it says. Otherwise the part, path, title and occasion, or the detail where the part gives no occasion: any change
    /// is then something new.
    /// </summary>
    public static AttentionKey Of(string part, AttentionItem item)
    {
        if (item.About is { Length: > 0 and <= Notice.LongestAbout } about && !(item.Occasion?.Length > Notice.LongestAbout) && !(about + item.Occasion).Any(char.IsControl))
        {
            var which = item.Occasion ?? "";
            return new(part, Hash([part, "about", about, which])) { About = about, Occasion = which };
        }

        var occasion = !string.IsNullOrEmpty(item.Occasion);
        return new(part, Hash([part, item.Path, item.Title, occasion ? "occasion" : "detail", occasion ? item.Occasion : item.Detail]));

        // As JSON, so where one ends and the next begins can't be mistaken.
        static string Hash(string?[] of) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(of)));
    }

    /// <summary>Null when it isn't one.</summary>
    public static AttentionKey? Parse(string? key)
    {
        if (Shape().Match(key ?? "") is not { Success: true } m) return null;
        var (part, item) = (m.Groups[1].Value, m.Groups[2].Value);
        if (!m.Groups[3].Success) return new(part, item);
        // What it says it's about has to be what it was made of.
        if (Text(m.Groups[3].Value) is not { } about || Text(m.Groups[4].Value) is not { } occasion) return null;
        var made = Of(part, new("", "", "", Occasion: occasion, About: about));
        return made.Item == item ? made : null;

        static string? Text(string sent) => Base64Url.IsValid(sent) ? Encoding.UTF8.GetString(Base64Url.DecodeFromChars(sent)) : null;
    }

    public override string ToString() => About is null ? $"{Part}.{Item}" : $"{Part}.{Item}.{Text(About)}.{Text(Occasion ?? "")}";

    private static string Text(string id) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(id));

    [GeneratedRegex(@"\A([a-z][a-z0-9-]{0,39})\.([0-9a-f]{64})(?:\.([A-Za-z0-9_-]{1,640})\.([A-Za-z0-9_-]{0,640}))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}

/// <summary>
/// What each person has taken off their own "Needs a look". It's applied to what the parts answered, here and nowhere else, so no part knows of it, and the bell,
/// Home and the page, which all ask the API, agree.
/// </summary>
internal sealed class ClearedAttention(HomeDbContext db, PersonDirectory people, AssistantStore assistants, HeardBackQueue queue, ISettings settings, TimeProvider clock)
{
    public const int MostAtOnce = 500;

    /// <summary>What was cleared before this is forgotten, and shows again if it's still there.</summary>
    public DateTimeOffset Oldest => clock.GetUtcNow().AddDays(-settings.Get(HomeSettings.ClearedFor));

    /// <summary>
    /// What to show, what they've cleared of it, and what they cleared that can be forgotten: it's old, or its part answered without it and no notice of it is kept. A part that didn't answer says
    /// nothing about its own. What's waiting comes first, and stands for a notice of the same thing: it's current. Once it's cleared it stands only for what they'd been told by then, so
    /// clearing a dose at 2 pm doesn't hide the one at 8.
    /// </summary>
    internal static (IReadOnlyList<Finding> Waiting, IReadOnlyList<Finding> Cleared, IReadOnlyList<ClearedAttentionEntity> Gone) Sort(IReadOnlyList<FromPart<List<AttentionItem>>> parts, IReadOnlyList<Finding> notices, IReadOnlyList<ClearedAttentionEntity> cleared, DateTimeOffset oldest)
    {
        var off = cleared.Where(c => c.At >= oldest).ToDictionary(c => new AttentionKey(c.Part, c.Item), c => c.At);
        var all = parts.SelectMany(p => (p.Answer ?? []).Select(i => AttentionKey.Of(p.Part.Id, i) is var key ? (Key: key, Item: new Finding { Part = key.Part, Title = i.Title, Detail = i.Detail, Path = i.Path, Action = i.Action, Key = key.ToString() }) : default)).ToList();
        var there = all.Select(a => a.Key).ToHashSet();
        var waiting = all.Where(a => a.Key.About is not null).ToLookup(a => (a.Key.Part, a.Key.About), a => a.Key);
        foreach (var notice in notices)
        {
            if (AttentionKey.Parse(notice.Key) is not { } key || !there.Add(key)) continue;
            if (!waiting[(key.Part, key.About)].Any(w => !off.TryGetValue(w, out var at) || notice.ToldAt?.ToDateTimeOffset() <= at)) all.Add((key, notice));
        }

        var answered = parts.Where(p => p.Answer is not null).Select(p => p.Part.Id).ToHashSet(StringComparer.Ordinal);
        var found = all.ToLookup(a => off.ContainsKey(a.Key), a => a.Item);
        return ([.. found[false]], [.. found[true]], [.. cleared.Where(c => c.At < oldest || (answered.Contains(c.Part) && !there.Contains(new(c.Part, c.Item))))]);
    }

    public async Task<IReadOnlyList<ClearedAttentionEntity>> OfAsync(Guid? person, CancellationToken ct) =>
        person is { } me ? await db.ClearedAttention.AsNoTracking().Where(c => c.PersonId == me).ToListAsync(ct) : [];

    /// <param name="user">Whose list.</param>
    /// <param name="keys">Which things.</param>
    /// <param name="did">What they did, for the parts that want to know; null when an assistant did it, which no part is told of: it may do less than its person.</param>
    /// <param name="ct">Stops it.</param>
    public async Task ClearAsync(ClaimsPrincipal user, IReadOnlyList<AttentionKey> keys, Did? did, CancellationToken ct)
    {
        if (await MineAsync(user, keys, ct) is not ({ } me, var theirs)) return;
        var (now, oldest, items) = (clock.GetUtcNow(), Oldest, theirs.Select(k => k.Item).ToList());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // In one order, so two at once wait for each other rather than lock each other out.
        await db.UpsertAllAsync(theirs.OrderBy(k => k.Part, StringComparer.Ordinal).ThenBy(k => k.Item, StringComparer.Ordinal).Select(k => new ClearedAttentionEntity { PersonId = me, Part = k.Part, Item = k.Item, At = now }), ct);
        // They've seen it, so it isn't among what they're told of after quiet hours.
        await db.NotificationsSent.Where(s => s.Held && s.PersonId == me && s.Item != null && items.Contains(s.Item)).ExecuteUpdateAsync(s => s.SetProperty(x => x.Held, false), ct);
        var told = did is { } what && await queue.AddAsync(me, what, keys, ct);
        await transaction.CommitAsync(ct);
        if (told) queue.Wake();
        // Everyone's: someone who no longer comes never has theirs looked through.
        await using var tidy = await db.Database.BeginTransactionAsync(ct);
        db.ClearedAttention.RemoveRange(await db.ClearedAttention.Where(c => c.At < oldest).ForUpdateSkippingHeld().ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        await tidy.CommitAsync(ct);
    }

    public async Task PutBackAsync(ClaimsPrincipal user, IReadOnlyList<AttentionKey> keys, Did? did, CancellationToken ct)
    {
        if (await MineAsync(user, keys, ct) is not ({ } me, var theirs)) return;
        var (which, items) = (theirs.ToHashSet(), theirs.Select(k => k.Item).ToList());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var gone = await db.ClearedAttention.Where(c => c.PersonId == me && items.Contains(c.Item)).OrderBy(c => c.Part).ThenBy(c => c.Item).ForUpdate().ToListAsync(ct);
        db.ClearedAttention.RemoveRange(gone.Where(c => which.Contains(new(c.Part, c.Item))));
        await db.SaveChangesAsync(ct);
        var told = did is { } what && await queue.AddAsync(me, what, keys, ct);
        await transaction.CommitAsync(ct);
        if (told) queue.Wake();
    }

    /// <summary>Unless it has been cleared again since it was read. The bell and the page often ask together, so one leaves to the other what it's already deleting.</summary>
    public async Task ForgetAsync(IReadOnlyList<ClearedAttentionEntity> gone, CancellationToken ct)
    {
        if (gone.Count == 0) return;
        var (me, items, read) = (gone[0].PersonId, gone.Select(g => g.Item).ToList(), gone.Select(g => (g.Part, g.Item, g.At)).ToHashSet());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var there = await db.ClearedAttention.Where(c => c.PersonId == me && items.Contains(c.Item)).ForUpdateSkippingHeld().ToListAsync(ct);
        db.ClearedAttention.RemoveRange(there.Where(c => read.Contains((c.Part, c.Item, c.At))));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Always the caller's own. An assistant reaches only what's in parts it was let look in.</summary>
    private async Task<(Guid? Me, IReadOnlyList<AttentionKey> Keys)> MineAsync(ClaimsPrincipal user, IReadOnlyList<AttentionKey> keys, CancellationToken ct)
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

        return (me, keys);
    }
}
