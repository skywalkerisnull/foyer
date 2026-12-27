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

namespace Foyer.Host.Assistants;

/// <summary>What people have let their assistants do, what's being asked, and what was done. Nothing here is kept in memory: taking access back counts from the next call.</summary>
public sealed class AssistantStore(HomeDbContext db, IDataProtectionProvider keys, IConfiguration configuration, ModuleSet modules, TimeProvider clock, IServiceProvider services)
{
    public static readonly TimeSpan ActsKept = TimeSpan.FromDays(90);
    private static readonly TimeSpan AccessAskLasts = TimeSpan.FromHours(1), CallAskLasts = TimeSpan.FromHours(1), YesLasts = TimeSpan.FromMinutes(15);
    private const int MostWaiting = 10;
    private static readonly NotificationKind Asking = new("assistant_asks", "An assistant is asking", "", Urgent: true);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.assistant-asks.v1");
    private readonly Dictionary<string, string> names = new(configuration.GetSection(FoyerAuthOptions.Section).Get<FoyerAuthOptions>()?.Assistants ?? [], StringComparer.OrdinalIgnoreCase);

    /// <summary>Those that may connect, by client id.</summary>
    public IReadOnlyDictionary<string, string> Names => names;

    public string NameOf(string assistant) => names.GetValueOrDefault(assistant, "An assistant no longer set up");
    public string PartName(string part) => part == AssistantProof.Home ? "Foyer itself" : modules.Known.FirstOrDefault(m => m.Id == part)?.Name ?? part;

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

    /// <summary>Asks the person, and tells their phone. Null when too much is waiting already. The same access asked for twice is one question.</summary>
    internal async Task<AssistantAskEntity?> AskAsync(Guid person, string assistant, string part, bool change, ToolFacts? tool, string? arguments, string? says, CancellationToken ct)
    {
        var waiting = (await WaitingAsync(person, ct)).Where(a => a.Assistant == assistant).ToList();
        if (tool is null && waiting.FirstOrDefault(a => a.Tool is null && a.Part == part && a.Change == change) is { } already) return already;
        if (waiting.Count >= MostWaiting) return null;
        var now = clock.GetUtcNow();
        var ask = new AssistantAskEntity
        {
            Id = Guid.NewGuid(), PersonId = person, Assistant = assistant, Part = part, Change = change, Tool = tool?.Name, AskedAt = now, RunsOutAt = now + (tool is null ? AccessAskLasts : CallAskLasts),
            Arguments = arguments is null ? null : protector.Protect(arguments), Says = says is null ? null : protector.Protect(says),
        };
        db.AssistantAsks.Add(ask);
        await db.SaveChangesAsync(ct);
        // The words on a locked screen say no more than who's asking.
        await services.GetRequiredService<Notifier>().SendAsync(person, AssistantProof.Home, Asking,
            new Notice($"{NameOf(assistant)} is asking", tool is null ? $"It wants to use {PartName(part)}." : $"It's waiting for your yes in {PartName(part)}.", "/assistants", "assistant-asks"), false, ct);
        return ask;
    }

    public async Task<AssistantAskEntity?> AskedAsync(Guid id, Guid person, string? assistant, CancellationToken ct) =>
        await db.AssistantAsks.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.PersonId == person && (assistant == null || a.Assistant == assistant), ct);

    public bool RanOut(AssistantAskEntity ask) => ask.RunsOutAt <= clock.GetUtcNow();
    public string? SaysOf(AssistantAskEntity ask) => Open(ask.Says);

    public async Task AnswerAsync(Guid id, Guid person, bool yes, bool lookOnly, int hours, CancellationToken ct)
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
            DateTimeOffset? until = hours == 0 ? null : now.AddHours(hours);
            var change = ask.Change && !lookOnly;
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO home.assistant_grants (person_id, assistant, part, may_change, until, given_at) VALUES ({person}, {ask.Assistant}, {ask.Part}, {change}, {until}, {now})
                ON CONFLICT (person_id, assistant, part) DO UPDATE SET may_change = excluded.may_change, until = excluded.until, given_at = excluded.given_at
                """, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Takes a call that was said yes to, so it runs once. Null when it can't be: another took it, or the yes has run out.</summary>
    public async Task<string?> TakeAsync(AssistantAskEntity ask, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var taken = await db.AssistantAsks.Where(a => a.Id == ask.Id && a.State == AssistantAskEntity.Yes && a.RunsOutAt > now)
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.State, AssistantAskEntity.Done).SetProperty(x => x.Arguments, (string?)null).SetProperty(x => x.Says, (string?)null), ct);
        return taken == 1 ? Open(ask.Arguments) ?? "{}" : null;
    }

    public async Task RemoveAsync(Guid person, string assistant, string? part, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.AssistantGrants.Where(g => g.PersonId == person && g.Assistant == assistant && (part == null || g.Part == part)).ExecuteDeleteAsync(ct);
        await db.AssistantAsks.Where(a => a.PersonId == person && a.Assistant == assistant && (part == null || a.Part == part) && (a.State == AssistantAskEntity.Waiting || a.State == AssistantAskEntity.Yes))
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.State, AssistantAskEntity.No).SetProperty(x => x.Arguments, (string?)null).SetProperty(x => x.Says, (string?)null), ct);
        await transaction.CommitAsync(ct);
    }

    internal Task RecordAsync(Guid person, string assistant, ToolFacts tool, short outcome, CancellationToken ct) => db.Database.ExecuteSqlAsync(
        $"INSERT INTO home.assistant_acts (person_id, assistant, part, tool, outcome, at) VALUES ({person}, {assistant}, {tool.Part}, {tool.Name}, {outcome}, {clock.GetUtcNow()})", ct);

    public Task<List<AssistantActEntity>> ActsAsync(Guid person, CancellationToken ct) => db.AssistantActs.AsNoTracking().Where(a => a.PersonId == person).OrderByDescending(a => a.At).ThenByDescending(a => a.Id).Take(100).ToListAsync(ct);

    /// <summary>Forgets what's old. Called now and then by the front.</summary>
    public async Task TidyAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (acts, asks) = (now - ActsKept, now.AddDays(-1));
        await db.AssistantActs.Where(a => a.At < acts).ExecuteDeleteAsync(ct);
        await db.AssistantAsks.Where(a => a.RunsOutAt < asks).ExecuteDeleteAsync(ct);
        await db.AssistantGrants.Where(g => g.Until < now).ExecuteDeleteAsync(ct);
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
