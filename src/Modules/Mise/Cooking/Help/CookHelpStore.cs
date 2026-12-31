using System.Text.Json;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Server.Auth;
using Mise.Server.Data;

namespace Mise.Server.Cooking.Help;

/// <summary>What people have asked while cooking: read only as the person who asked, and removed when its time is up.</summary>
public sealed class CookHelpStore(MiseDbContext db, CookHelpSecrets secrets, IModels models, IZones zones, TimeProvider clock, ISettings settings)
{
    /// <summary>One never sent is only looked at.</summary>
    private static readonly TimeSpan WaitingKept = TimeSpan.FromHours(3), NeverFinished = TimeSpan.FromDays(7);

    /// <summary>Longer than any answer may take: what's still being asked then was cut off, by a restart or worse.</summary>
    private static readonly TimeSpan LostAfter = TimeSpan.FromMinutes(8), PressLostAfter = TimeSpan.FromMinutes(2);

    /// <summary>What the home has said, before anybody looks at a model.</summary>
    public bool On => settings.Get(MiseSettings.CookHelp);

    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zones.Home).DateTime);

    /// <summary>Whether they can ask, and if not, why not.</summary>
    public async Task<(ModelState? State, string WhyNot)> ReadyAsync(CancellationToken ct)
    {
        if (!On) return (null, CookHelpWords.Off);
        var state = await models.StateAsync(CookHelpUse.Id, ct);
        return (state, state.Why is { } why ? CookHelpWords.Of(why) : "");
    }

    public async Task<int> LeftAsync(Guid person, CancellationToken ct) =>
        Math.Max(0, settings.Get(MiseSettings.CookQuestions) - await db.CookHelpUses.Where(u => u.PersonId == person && u.Day == Today).Select(u => u.Asked).FirstOrDefaultAsync(ct));

    /// <summary>All of it, as the API gives it.</summary>
    public async Task<CookHelp> ContractAsync(CookSessionEntity session, Guid person, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct)
    {
        await LoseAsync(person, ct);
        var (state, whyNot) = await ReadyAsync(ct);
        var left = await LeftAsync(person, ct);
        if (session.State != CookSessionEntity.Active) whyNot = CookSessionStore.FinishedMessage;
        else if (whyNot.Length == 0 && left == 0) whyNot = CookHelpWords.EnoughToday;
        var help = new CookHelp
        {
            SessionId = session.Id.ToString(), CanAsk = whyNot.Length == 0, WhyNot = whyNot, SentTo = state?.SentTo ?? "", Photos = whyNot.Length == 0 && state?.ReadsPictures != false, LeftToday = left,
            Kept = CookHelpWords.Kept(settings.Get(MiseSettings.CookPhotosKept)), PhotoSide = settings.Get(MiseSettings.CookPhotoSide), PhotoBytes = settings.Get(MiseSettings.CookPhotoFile, Whom.Platform),
        };
        var photos = await db.CookHelpPhotos.AsNoTracking().Where(p => p.SessionId == session.Id && p.PersonId == person).Select(p => new { p.Id, p.MessageId, p.Width, p.Height, p.SizeBytes }).ToListAsync(ct);
        if (photos.FirstOrDefault(p => p.MessageId is null) is { } waiting) help.Photo = new CookPhoto { Id = waiting.Id.ToString(), Width = waiting.Width, Height = waiting.Height, SizeBytes = waiting.SizeBytes };
        foreach (var m in await db.CookHelpMessages.AsNoTracking().Include(m => m.Drafts).Where(m => m.SessionId == session.Id && m.PersonId == person).OrderBy(m => m.AskedAt).ThenBy(m => m.Id).ToListAsync(ct))
        {
            var question = new CookQuestion
            {
                Id = m.Id.ToString(), StepNumber = m.StepNumber, Text = secrets.Show(m.Question), HadPhoto = m.HadPhoto, PhotoId = photos.FirstOrDefault(p => p.MessageId == m.Id)?.Id.ToString() ?? "",
                State = (CookQuestionState)m.State, Problem = m.Problem, SentTo = m.SentTo, AskTime = Timestamp.FromDateTimeOffset(m.AskedAt),
            };
            if (m.Answer is { } hidden)
            {
                var a = Read(hidden);
                question.Answer = new CookAnswer { Verdict = a.Verdict, Why = a.Why, Sureness = a.Sureness, Unsure = a.Unsure, Safety = a.Safety, FromFoyer = a.FromFoyer };
                question.Answer.Steps.AddRange(a.Steps);
                question.Answer.FollowUps.AddRange(a.FollowUps);
                question.Answer.Drafts.AddRange(m.Drafts.OrderBy(d => d.Position).Select(d => new CookDraft
                {
                    Id = d.Id.ToString(), Kind = (CookDraftKind)d.Kind, Text = secrets.Show(d.Text), Minutes = d.Minutes, State = (CookDraftState)d.State, Problem = d.Problem, MayAccept = MayAccept(d, session, user),
                }));
            }

            help.Questions.Add(question);
        }

        return help;
    }

    /// <summary>The permissions the changes themselves ask for, which check them again.</summary>
    public static bool MayAccept(CookHelpDraftEntity draft, CookSessionEntity session, System.Security.Claims.ClaimsPrincipal user) => draft.State is CookHelpDraftEntity.Waiting or CookHelpDraftEntity.Failed
        && (draft.Kind == CookHelpDraftEntity.Timer ? session.State == CookSessionEntity.Active : user.May(MisePolicies.Recipes));

    public CookHelpAnswer Read(byte[] hidden) => JsonSerializer.Deserialize<CookHelpAnswer>(secrets.Show(hidden))!;
    public byte[] Hide(CookHelpAnswer answer) => secrets.Hide(JsonSerializer.Serialize(answer));

    /// <summary>What was asked in this cook before, with an answer: what goes along with the next question.</summary>
    public async Task<IReadOnlyList<AskedBefore>> BeforeAsync(Guid session, Guid person, CancellationToken ct)
    {
        var rows = await db.CookHelpMessages.AsNoTracking().Where(m => m.SessionId == session && m.PersonId == person && m.State == CookHelpMessageEntity.Answered && m.Answer != null)
            .OrderByDescending(m => m.AskedAt).Take(CookHelpContext.MostBefore).ToListAsync(ct);
        return [.. rows.AsEnumerable().Reverse().Select(m => (Its: m, Answer: Read(m.Answer!))).Select(m => new AskedBefore(secrets.Show(m.Its.Question), m.Its.HadPhoto, string.Join(' ', new[] { m.Answer.Verdict + ".", m.Answer.Why }.Concat(m.Answer.Steps).Where(t => t.Length > 0))))];
    }

    /// <summary>Lets go of what was cut off: a question nobody will answer now, and a suggestion that was being done.</summary>
    public async Task LoseAsync(Guid person, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (asked, pressed) = (now - LostAfter, now - PressLostAfter);
        await db.CookHelpMessages.Where(m => m.PersonId == person && m.State == CookHelpMessageEntity.Asking && m.AskedAt < asked)
            .ExecuteUpdateAsync(m => m.SetProperty(x => x.State, CookHelpMessageEntity.Failed).SetProperty(x => x.Problem, CookHelpWords.Lost), ct);
        await db.CookHelpDrafts.Where(d => d.State == CookHelpDraftEntity.Running && d.PressedAt < pressed && db.CookHelpMessages.Any(m => m.Id == d.MessageId && m.PersonId == person))
            .ExecuteUpdateAsync(d => d.SetProperty(x => x.State, CookHelpDraftEntity.Failed).SetProperty(x => x.Problem, CookHelpWords.MayBeDone), ct);
    }

    /// <summary>Counts one more question, unless they've had enough. The limit is checked as it's added to, so several at once can't all be the last.</summary>
    public async Task<bool> TakeAsync(Guid person, DateOnly day, CancellationToken ct)
    {
        var most = settings.Get(MiseSettings.CookQuestions);
        await db.InsertMissingAsync(new CookHelpUseEntity { PersonId = person, Day = day }, ct);
        return await db.CookHelpUses.Where(u => u.PersonId == person && u.Day == day && u.Asked < most).ExecuteUpdateAsync(u => u.SetProperty(x => x.Asked, x => x.Asked + 1), ct) == 1;
    }

    public Task GiveBackAsync(Guid person, DateOnly day, CancellationToken ct) => db.CookHelpUses.Where(u => u.PersonId == person && u.Day == day && u.Asked > 0).ExecuteUpdateAsync(u => u.SetProperty(x => x.Asked, x => x.Asked - 1), ct);

    /// <summary>These cooks are over: what was asked in them goes now, unless the home keeps it longer. Joins the caller's transaction.</summary>
    public static async Task CookIsOverAsync(MiseDbContext db, ISettings settings, IReadOnlyCollection<Guid> sessions, CancellationToken ct)
    {
        if (sessions.Count == 0) return;
        await db.CookHelpPhotos.Where(p => sessions.Contains(p.SessionId) && p.MessageId == null).ExecuteDeleteAsync(ct);
        if (settings.Get(MiseSettings.CookPhotosKept) != "cook") return;
        await db.CookHelpMessages.Where(m => sessions.Contains(m.SessionId)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Removes everything whose time is up, a cook nobody finished included. Returns how many questions and photos went.</summary>
    public async Task<int> TidyAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (waiting, abandoned, old) = (now - WaitingKept, now - NeverFinished, Today.AddDays(-7));
        var gone = await db.CookHelpPhotos.Where(p => p.MessageId == null && p.AddedAt < waiting).ExecuteDeleteAsync(ct);
        await db.CookHelpUses.Where(u => u.Day < old).ExecuteDeleteAsync(ct);
        var kept = settings.Get(MiseSettings.CookPhotosKept);
        if (kept == "recipe") return gone;
        if (int.TryParse(kept, out var days))
        {
            var since = now.AddDays(-days);
            return gone + await db.CookHelpMessages.Where(m => m.AskedAt < since).ExecuteDeleteAsync(ct);
        }

        return gone + await db.CookHelpMessages.Where(m => m.AskedAt < abandoned || db.CookSessions.Any(s => s.Id == m.SessionId && s.State != CookSessionEntity.Active)).ExecuteDeleteAsync(ct);
    }
}

/// <summary>Runs <see cref="CookHelpStore.TidyAsync"/> now and then: for cooks nobody finishes, days that have passed and a setting made shorter.</summary>
public sealed class CookHelpTidy(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CookHelpTidy> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await Telemetry.RoundAsync(MiseModule.Id, "cooking photos", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<CookHelpStore>().TidyAsync(stoppingToken);
                    });
                }
#pragma warning disable CA1031 // Whatever went wrong, it's tried again next time.
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    log.LogWarning(e, "Removing cooking photos and questions failed; trying again next time");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
