using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.StartAgain;

/// <summary>Clearing all of Prospera and putting it back. <see cref="KeptCopies"/> does the work; this says who may, and when.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class StartAgainGrpcService(ProsperaDbContext db, CurrentPerson current, KeptCopies copies, TimeProvider clock, ISettings settings, INotifier notifier, ILogger<StartAgainGrpcService> logger)
    : StartAgainService.StartAgainServiceBase
{
    /// <summary>What has to be typed.</summary>
    public const string Phrase = "clear everything";

    /// <summary>Many more than can still be kept.</summary>
    private const int MostShown = 50;

    public override async Task<GetStartAgainResponse> GetStartAgain(GetStartAgainRequest request, ServerCallContext context) =>
        new() { Status = await ReadAsync(context.CancellationToken) };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<StartAgainResponse> StartAgain(StartAgainRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RequestId(request.RequestId);
        if (!string.Equals(request.Phrase.Trim(), Phrase, StringComparison.OrdinalIgnoreCase)) throw RpcErrors.Invalid("phrase", $"Type the words {Phrase} to go on.");
        await RunAsync(id, StartAgainAct.Cleared, null, request.LatestId, request.KeptDays, async () =>
        {
            await current.RequireAsync(ct);
            var most = settings.Get(ProsperaSettings.CopiesKept);
            if (await db.StartAgains.CountAsync(s => s.GoneAt == null, ct) >= most)
            {
                throw RpcErrors.Precondition($"Nothing was cleared. Prospera keeps {ImportWords.Count(most, "copy", "copies")} at most, and has that many. Try again once the oldest is past its days.");
            }

            return await copies.ClearAsync(id, ct);
        }, ct);
        return new() { Status = await ReadAsync(ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<PutBackResponse> PutBack(PutBackRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (id, copy) = (RequestId(request.RequestId), RpcErrors.ParseId("id", request.Id));
        await RunAsync(id, StartAgainAct.PutBack, copy, request.LatestId, request.KeptDays, async () =>
        {
            var now = clock.GetUtcNow();
            var from = await db.StartAgains.SingleOrDefaultAsync(s => s.Id == copy && s.GoneAt == null && s.KeptUntil > now, ct) ?? throw RpcErrors.NotFound("The kept copy was");
            from.GoneAt = now;
            return await copies.PutBackAsync(copy, id, ct);
        }, ct);
        return new() { Status = await ReadAsync(ct) };
    }

    /// <summary>All or nothing, one at a time, and once for each request.</summary>
    private async Task RunAsync(Guid id, StartAgainAct act, Guid? copyOf, string latest, int told, Func<Task<KeptCounts>> work, CancellationToken ct)
    {
        db.Database.SetCommandTimeout(KeptCopies.Longest);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await copies.TakeTurnAsync(ct);
            // The same request again was done already.
            if (await db.StartAgains.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct) is { } done)
            {
                if (done.Act != act || done.CopyOf != copyOf) throw RpcErrors.Stale();
                return;
            }

            if (await LatestAsync(ct) != latest) throw RpcErrors.Precondition("Prospera was cleared, or something was put back, since you opened this page. Nothing more was changed. Look at how it is now first.");
            // Read once: what they were told is what is written down.
            var keptDays = settings.Get(ProsperaSettings.CopiesKeptFor);
            if (told != 0 && told != keptDays) throw RpcErrors.Precondition("How long a copy is kept was changed since you opened this page. Nothing was changed. Look at it again first.");
            // Before the work, which takes the caller away with everybody else.
            var (by, person) = (current.SignIn, await current.GetAsync(ct));
            var notices = await db.BillReminders.Where(r => !r.Over).Select(r => r.Notice).Distinct().ToListAsync(ct);
            var counts = await work();
            var now = clock.GetUtcNow();
            db.StartAgains.Add(new()
            {
                Id = id, Act = act, At = now, ByName = person?.DisplayName ?? by.DisplayName, ByIssuer = by.Issuer, BySubject = by.Subject,
                CopyOf = copyOf, KeptUntil = now.AddDays(keptDays), Accounts = counts.Accounts, Transactions = counts.Transactions,
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            // What people were told of bills that aren't here any more.
            foreach (var notice in notices) await notifier.WithdrawAsync(ProsperaModule.Id, notice, ct: CancellationToken.None);
        }
        catch (ProsperaBusyException)
        {
            throw RpcErrors.Precondition("Prospera is busy just now, so nothing was changed. Try again in a moment.");
        }
        catch (CopyDoesNotFitException)
        {
            throw RpcErrors.Precondition("What was kept doesn't fit Prospera since its last update, so nothing was changed. It is still kept.");
        }

        logger.LogInformation("Prospera: {Act}.", act == StartAgainAct.Cleared ? "everything was cleared, and a copy kept" : "a kept copy was put back");
    }

    private async Task<string> LatestAsync(CancellationToken ct) =>
        await db.StartAgains.OrderByDescending(s => s.Order).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct) is { } id ? id.ToString() : "";

    private async Task<StartAgainStatus> ReadAsync(CancellationToken ct)
    {
        var events = await db.StartAgains.AsNoTracking().OrderByDescending(s => s.Order).Take(MostShown).ToListAsync(ct);
        var putBack = events.Select(e => e.CopyOf).ToHashSet();
        var (caller, now) = (current.SignIn, clock.GetUtcNow());
        return new()
        {
            Events =
            {
                events.Select(e => new StartAgainEvent
                {
                    Id = e.Id.ToString(),
                    Kind = e.Act == StartAgainAct.Cleared ? StartAgainKind.Cleared : StartAgainKind.PutBack,
                    At = e.At.ToTimestamp(),
                    ByName = e.ByName,
                    ByCaller = e.ByIssuer == caller.Issuer && e.BySubject == caller.Subject,
                    Copy = putBack.Contains(e.Id) ? KeptCopyState.PutBack : e.GoneAt is null && e.KeptUntil > now ? KeptCopyState.Kept : KeptCopyState.Deleted,
                    KeptUntil = e.KeptUntil.ToTimestamp(),
                    Accounts = e.Accounts,
                    Transactions = e.Transactions,
                }),
            },
            LatestId = events.Count == 0 ? "" : events[0].Id.ToString(),
            Phrase = Phrase,
        };
    }

    private static Guid RequestId(string value) => RpcErrors.ParseId("request_id", value) is var id && id != Guid.Empty ? id : throw RpcErrors.Invalid("request_id", "This is not a valid id.");
}
