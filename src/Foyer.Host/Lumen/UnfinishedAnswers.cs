using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Lumen;

/// <summary>
/// Tells whoever asked that Foyer stopped before Lumen had answered, as they may have left the page by then. It's known by the question: nothing after it, no reason written down, and longer ago than an answer may
/// take. Lumen isn't asked again: that's sent and counted once more, and they may not want it now.
/// </summary>
internal sealed class UnfinishedAnswers(HomeDbContext db, Notifier notifier, Answers answers, ISettings settings) : IDueWork
{
    public static NotificationKind Kind { get; } = new("lumen_unfinished", "Lumen didn't finish", "When Foyer stopped while Lumen was answering you. It isn't asked again unless you do.", GoodFor: TimeSpan.FromHours(12), ListedFor: TimeSpan.FromDays(1));
    internal const string Stopped = "Lumen was stopped before it finished.";

    /// <summary>For the answer to be saved, or why there's none, once its time is up.</summary>
    private static readonly TimeSpan Saving = TimeSpan.FromMinutes(1);

    public string Part => ModuleSet.Home;
    public string Name => "lumen-unfinished";

    public static string About(Guid talk) => $"lumen:{talk}";

    /// <summary>Questions nobody has answered or said anything of: the last of its conversation, each.</summary>
    private IQueryable<LumenMessageEntity> Open => db.LumenMessages.Where(m => m.Question && m.Problem == null && !db.LumenMessages.Any(l => l.ConversationId == m.ConversationId && l.Id > m.Id));

    public async Task RunAsync(Moments moments, CancellationToken ct)
    {
        var (longest, worth) = (settings.Get(ServerSettings.LumenAnswer) + Saving, Kind.GoodFor!.Value);
        var since = moments.Now - longest - worth;
        // By when it was last asked: one that's asked again is the same question.
        var open = await (from m in Open join c in db.LumenConversations on m.ConversationId equals c.Id where c.AskedAt >= since orderby c.AskedAt select new { m.Id, Talk = c.Id, c.PersonId, c.AskedAt }).AsNoTracking().ToListAsync(ct);
        foreach (var question in open)
        {
            var at = question.AskedAt + longest;
            if (!moments.IsDue(at, worth)) continue;
            // In any container.
            if (await answers.OfAsync(question.Talk, ct) is not null)
            {
                moments.LookAgainAt(moments.Now.AddMinutes(1));
                continue;
            }

            var path = $"/lumen/{question.Talk}";
            await notifier.SendOnceAsync(question.PersonId, Kind, About(question.Talk), at, new("Lumen didn't finish", $"{Stopped} Open it to ask again.", path, About(question.Talk), About(question.Talk)), ct);
            // Told first: if this stops in between, the next look only writes this. And it may have been answered after all, asked again or deleted meanwhile: but not if all that happened is that another look was first to write it.
            if (await Open.Where(m => m.Id == question.Id && db.LumenConversations.Any(c => c.Id == question.Talk && c.AskedAt == question.AskedAt)).ExecuteUpdateAsync(m => m.SetProperty(x => x.Problem, Stopped), ct) == 0
                && !await db.LumenMessages.AnyAsync(m => m.Id == question.Id && m.Problem == Stopped && db.LumenConversations.Any(c => c.Id == question.Talk && c.AskedAt == question.AskedAt), ct))
            {
                await notifier.WithdrawAsync(ModuleSet.Home, About(question.Talk), ct: CancellationToken.None);
            }
        }
    }
}
