using System.Security.Claims;
using System.Security.Cryptography;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace Foyer.Host.Assistants;

/// <summary>What people have let their assistants do, what's being asked, and what was done. Nothing here is kept in memory: taking access back counts from the next call.</summary>
public sealed class AssistantStore(HomeDbContext db, IDataProtectionProvider keys, IConfiguration configuration, ModuleSet modules, TimeProvider clock, IServiceProvider services)
{
    public static readonly TimeSpan ActsKept = TimeSpan.FromDays(90);
    private static readonly TimeSpan AskLasts = TimeSpan.FromHours(1), YesLasts = TimeSpan.FromMinutes(15);
    private const int MostWaiting = 10;
    private const int NoesUntilPause = 3;
    private static readonly TimeSpan NoLasts = TimeSpan.FromHours(1), BetweenPushes = TimeSpan.FromMinutes(5);
    private const long AskLock = 0x466f7965_41736b73; // "FoyeAsks"
    /// <summary>The one kind that's Foyer's own.</summary>
    public static NotificationKind Asking { get; } = new("assistant_asks", "An assistant is asking", "When one wants to use a part, or waits for your yes. Once in five minutes at most.", Urgent: true);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.assistant-asks.v1");
    private readonly Dictionary<string, string> names = new(configuration.GetSection(FoyerAuthOptions.Section).Get<FoyerAuthOptions>()?.Assistants ?? [], StringComparer.OrdinalIgnoreCase);

    /// <summary>Those that may connect, by client id.</summary>
    public IReadOnlyDictionary<string, string> Names => names;

    /// <summary>What Lumen's own looks and changes are recorded under. No client id has a space in it.</summary>
    public const string Lumen = "our lumen";

    public string NameOf(string assistant) => assistant == Lumen ? "Lumen" : names.GetValueOrDefault(assistant, "An assistant no longer set up");
    public string PartName(string part) => part == AssistantProof.Home ? "Notifications" : modules.Known.FirstOrDefault(m => m.Id == part)?.Name ?? part;

    /// <summary>Whose assistant it is. One whose sign-in isn't a person's here has nobody to ask, and gets nothing.</summary>
    public async Task<Guid?> PersonAsync(ClaimsPrincipal user, CancellationToken ct) => PeopleRules.Read(user) is { } signIn
        ? await db.People.AsNoTracking().Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) : null;

    /// <summary>The parts it may use now, and whether it may change things there.</summary>
    public async Task<IReadOnlyDictionary<string, bool>> GrantsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.FindFirst(Roles.AssistantClaim)?.Value is not { } assistant || await PersonAsync(user, ct) is not { } person) return new Dictionary<string, bool>();
        var now = clock.GetUtcNow();
        return await db.AssistantGrants.AsNoTracking().Where(g => g.PersonId == person && g.Assistant == assistant && (g.Until == null || g.Until > now)).ToDictionaryAsync(g => g.Part, g => g.MayChange, ct);
    }

    public Task<List<AssistantGrantEntity>> GrantsOfAsync(Guid person, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.AssistantGrants.AsNoTracking().Where(g => g.PersonId == person && (g.Until == null || g.Until > now)).ToListAsync(ct);
    }

    public Task<List<AssistantAskEntity>> WaitingAsync(Guid person, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.AssistantAsks.AsNoTracking().Where(a => a.PersonId == person && a.State == AssistantAskEntity.Waiting && a.RunsOutAt > now).OrderBy(a => a.AskedAt).ToListAsync(ct);
    }

    /// <summary>
    /// Asks the person, and tells their phone. The same access asked for twice is one question. Refused, with why, when too much is waiting
    /// already or they've lately said no: an assistant can't ask until they give in.
    /// </summary>
    internal async Task<AssistantAskEntity> AskAsync(Guid person, string assistant, string part, bool change, ToolFacts? tool, string? arguments, string? says, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        AssistantAskEntity ask;
        bool tell;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // One at a time, so that many at once are still counted.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AskLock})", ct);
            var (lately, since) = (now - NoLasts, now - BetweenPushes);
            var recent = await db.AssistantAsks.AsNoTracking().Where(a => a.PersonId == person && a.Assistant == assistant && (a.AskedAt > lately || a.State == AssistantAskEntity.Waiting)).ToListAsync(ct);
            var waiting = recent.Where(a => a.State == AssistantAskEntity.Waiting && a.RunsOutAt > now).ToList();
            if (tool is null && waiting.FirstOrDefault(a => a.Tool is null && a.Part == part && a.Change == change) is { } already) return already;
            if (waiting.Count >= MostWaiting) throw new McpException("Too much is waiting for their answer already. Ask them to look in Foyer first.");
            var noes = recent.Where(a => a.State == AssistantAskEntity.No && a.AskedAt > lately).ToList();
            if (tool is null && noes.Any(a => a.Tool is null && a.Part == part && (a.Change == change || change))) throw new McpException("They've just said no to that. Don't ask again now.");
            if (noes.Count >= NoesUntilPause) throw new McpException("They've said no several times. Stop asking for a while, and talk to them instead.");
            tell = recent.All(a => a.AskedAt <= since);
            ask = new AssistantAskEntity
            {
                Id = Guid.NewGuid(), PersonId = person, Assistant = assistant, Part = part, Change = change, Tool = tool?.Name, AskedAt = now, RunsOutAt = now + AskLasts,
                Arguments = arguments is null ? null : protector.Protect(arguments), Says = says is null ? null : protector.Protect(says),
            };
            db.AssistantAsks.Add(ask);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // The words on a locked screen say no more than who's asking.
        var kind = Notifier.Key(AssistantProof.Home, Asking);
        if (tell && !await db.NotificationChoices.AnyAsync(c => c.PersonId == person && c.Kind == kind && !c.Enabled, ct))
        {
            await services.GetRequiredService<Notifier>().SendAsync(person, AssistantProof.Home, Asking,
                new Notice($"{NameOf(assistant)} is asking", tool is null ? $"It wants to use {PartName(part)}." : $"It's waiting for your yes in {PartName(part)}.", "/assistants", "assistant-asks"), false, ct);
        }

        return ask;
    }

    public async Task<AssistantAskEntity?> AskedAsync(Guid id, Guid person, string? assistant, CancellationToken ct) =>
        await db.AssistantAsks.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.PersonId == person && (assistant == null || a.Assistant == assistant), ct);

    public bool RanOut(AssistantAskEntity ask) => ask.RunsOutAt <= clock.GetUtcNow();
    public string? SaysOf(AssistantAskEntity ask) => Open(ask.Says);

    public async Task AnswerAsync(Guid id, Guid person, bool yes, bool lookOnly, int? hours, CancellationToken ct)
    {
        if (hours is < 0 or > 24 * 366) throw RpcErrors.Invalid("hours", "Choose up to a year, or until you take it back.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var ask = await db.AssistantAsks.FromSql($"SELECT * FROM home.assistant_asks WHERE id = {id} AND person_id = {person} FOR UPDATE").FirstOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Question");
        if (ask.State != AssistantAskEntity.Waiting || RanOut(ask)) throw RpcErrors.FailedPrecondition("That has been answered already, or has run out.");
        var now = clock.GetUtcNow();
        ask.State = yes ? AssistantAskEntity.Yes : AssistantAskEntity.No;
        if (!yes) ask.Arguments = ask.Says = null;
        else if (ask.Tool is not null) ask.RunsOutAt = now + YesLasts;
        else
        {
            if (hours is not { } lasts) throw RpcErrors.Invalid("hours", "Say how long it lasts.");
            DateTimeOffset? until = lasts == 0 ? null : now.AddHours(lasts);
            var change = ask.Change && !lookOnly;
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO home.assistant_grants (person_id, assistant, part, may_change, until, given_at) VALUES ({person}, {ask.Assistant}, {ask.Part}, {change}, {until}, {now})
                ON CONFLICT (person_id, assistant, part) DO UPDATE SET may_change = excluded.may_change, until = excluded.until, given_at = excluded.given_at
                """, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Takes a call that was said yes to, so it runs once. False when it can't be: another took it, or the yes has run out.</summary>
    public async Task<bool> TakeAsync(AssistantAskEntity ask, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var taken = await db.AssistantAsks.Where(a => a.Id == ask.Id && a.State == AssistantAskEntity.Yes && a.RunsOutAt > now)
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.State, AssistantAskEntity.Done).SetProperty(x => x.Arguments, (string?)null).SetProperty(x => x.Says, (string?)null), ct);
        return taken == 1;
    }

    /// <summary>It was said yes to and taken, and it didn't work.</summary>
    public Task DidntWorkAsync(AssistantAskEntity ask) => db.AssistantAsks.Where(a => a.Id == ask.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.State, AssistantAskEntity.Failed), CancellationToken.None);

    /// <summary>What was agreed to isn't what it would do now.</summary>
    public Task LetGoAsync(AssistantAskEntity ask, CancellationToken ct) => db.AssistantAsks.Where(a => a.Id == ask.Id && a.State == AssistantAskEntity.Yes)
        .ExecuteUpdateAsync(a => a.SetProperty(x => x.State, AssistantAskEntity.Failed).SetProperty(x => x.Arguments, (string?)null).SetProperty(x => x.Says, (string?)null), ct);

    public string? ArgumentsOf(AssistantAskEntity ask) => Open(ask.Arguments);

    public async Task RemoveAsync(Guid person, string assistant, string? part, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.AssistantGrants.Where(g => g.PersonId == person && g.Assistant == assistant && (part == null || g.Part == part)).ExecuteDeleteAsync(ct);
        await db.AssistantAsks.Where(a => a.PersonId == person && a.Assistant == assistant && (part == null || a.Part == part) && (a.State == AssistantAskEntity.Waiting || a.State == AssistantAskEntity.Yes))
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.State, AssistantAskEntity.No).SetProperty(x => x.Arguments, (string?)null).SetProperty(x => x.Says, (string?)null), ct);
        await transaction.CommitAsync(ct);
    }

    internal Task RecordAsync(Guid person, string assistant, ToolFacts tool, short outcome, CancellationToken ct) => db.Database.ExecuteSqlAsync(
        $"INSERT INTO home.assistant_acts (person_id, assistant, part, tool, looked, outcome, at) VALUES ({person}, {assistant}, {tool.Part}, {tool.Name}, {!tool.Changes && outcome != AssistantActEntity.Refused}, {outcome}, {clock.GetUtcNow()})", ct);

    /// <summary>Newest first, from before <paramref name="before"/>. Looks are asked for apart, so they can't push a change off the page.</summary>
    public Task<List<AssistantActEntity>> ActsAsync(Guid person, bool looks, long? before, int most, CancellationToken ct) => db.AssistantActs.AsNoTracking()
        .Where(a => a.PersonId == person && a.Looked == looks && (before == null || a.Id < before)).OrderByDescending(a => a.Id).Take(most).ToListAsync(ct);

    /// <summary>Forgets what's old. Called now and then by the front.</summary>
    public async Task TidyAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (acts, asks) = (now - ActsKept, now.AddDays(-1));
        await db.AssistantActs.Where(a => a.At < acts).ExecuteDeleteAsync(ct);
        await db.AssistantAsks.Where(a => a.RunsOutAt < asks).ExecuteDeleteAsync(ct);
        await db.AssistantGrants.Where(g => g.Until < now).ExecuteDeleteAsync(ct);
        // Lumen's and the parts': what was used on a day long past, and what a draft that waited too long would have been called with.
        var day = DateOnly.FromDateTime(acts.UtcDateTime);
        await db.LumenUse.Where(u => u.Day < day).ExecuteDeleteAsync(ct);
        await db.ModelUse.Where(u => u.Day < day).ExecuteDeleteAsync(ct);
        await db.LumenDrafts.Where(d => d.RunsOutAt < asks && d.Arguments != null).ExecuteUpdateAsync(d => d.SetProperty(x => x.Arguments, (string?)null).SetProperty(x => x.Lookups, (string?)null).SetProperty(x => x.State, x => x.State == LumenDraftEntity.Waiting ? LumenDraftEntity.OutOfDate : x.State), ct);
    }

    private string? Open(string? closed)
    {
        try
        {
            return closed is null ? null : protector.Unprotect(closed);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
