using System.Globalization;
using System.Security.Claims;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.ClosingHome;

/// <summary>Closing a home and opening it again (ADR-0028, section 11). Nothing of its records is changed by either.</summary>
[Authorize(Policy = Policies.Member)]
internal sealed class ClosingHomeGrpcService(HomeDbContext db, ClosedHomes closed, HomeDeleting deleting, PersonDirectory people, Notifier notifier, IZones zones, ISettings settings, TimeProvider clock, ILogger<ClosingHomeGrpcService> log)
    : ClosingHomeService.ClosingHomeServiceBase
{
    /// <summary>Not one that can be turned off, so it isn't among those that are listed.</summary>
    private static readonly NotificationKind Told = new("home_closed", "Your home is closed", "", GoodFor: TimeSpan.FromDays(1), Urgent: true) { AnyHour = true };

    [SaysClosed]
    public override async Task<GetClosingResponse> GetClosing(GetClosingRequest request, ServerCallContext context) => new() { Closing = await SayAsync(context.CancellationToken) };

    [Authorize(Policy = Policies.Adult)]
    public override async Task<CloseHomeResponse> CloseHome(CloseHomeRequest request, ServerCallContext context)
    {
        var (me, ct) = (await MeAsync(context), context.CancellationToken);
        if (!request.Sure) throw RpcErrors.Invalid("sure", "Tick that you know what closing does.");
        var (home, now) = (CurrentHome.Id, clock.GetUtcNow());
        // Closed while homes aren't deleted here, it's told that it's kept, and turning that on later doesn't change it.
        DateTimeOffset? until = deleting.IsOn ? now.AddDays(settings.Get(ServerSettings.ClosedKept)) : null;
        // Two who press it at once: the first has closed it, and the second finds it so.
        var done = await db.Households.Where(h => h.Id == home && h.ClosedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(h => h.ClosedAt, now).SetProperty(h => h.ClosedBy, me.Name).SetProperty(h => h.DeletesAt, until), ct) == 1;
        closed.Forget();
        if (done) await TellAsync(me, until);
        return new() { Closing = await SayAsync(ct) };
    }

    [WhileClosed, Authorize(Policy = Policies.Adult)]
    public override async Task<OpenHomeAgainResponse> OpenHomeAgain(OpenHomeAgainRequest request, ServerCallContext context)
    {
        await MeAsync(context);
        var (home, ct) = (CurrentHome.Id, context.CancellationToken);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Held, as what marks it holds it too: it's opened or it's deleted, and never both.
            if (await db.Households.Where(h => h.Id == home).ForUpdate().SingleOrDefaultAsync(ct) is not { } kept || await db.DeletedHomes.AnyAsync(d => d.Home == home, ct)) throw RpcErrors.FailedPrecondition("It can’t be opened again: its days are up, and it’s being deleted.");
            (kept.ClosedAt, kept.ClosedBy, kept.DeletesAt) = (null, null, null);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        closed.Forget();
        return new() { Closing = await SayAsync(ct) };
    }

    private async Task<Closing> SayAsync(CancellationToken ct)
    {
        var said = await closed.OfAsync(CurrentHome.Id, ct);
        var answer = new Closing { State = said switch { null => ClosingState.Open, { IsDeleted: true } => ClosingState.Deleted, _ => ClosingState.Closed }, IsDeletedHere = deleting.IsOn, KeptDays = settings.Get(ServerSettings.ClosedKept) };
        if (said is { IsDeleted: false }) (answer.ClosedAt, answer.ClosedBy, answer.DeletesAt) = (said.At.ToTimestamp(), said.By, said.DeletesAt?.ToTimestamp());
        return answer;
    }

    /// <summary>It's closed already, so nothing that goes wrong here may say that it isn't, and nor may whoever pressed it leaving the page.</summary>
    private async Task TellAsync(PersonEntity me, DateTimeOffset? until)
    {
        try
        {
            foreach (var other in await db.People.AsNoTracking().Where(p => p.Id != me.Id && p.Subject != null && p.SignedInAsAdult == true).ToListAsync(CancellationToken.None))
            {
                var day = until is { } last ? " until " + TimeZoneInfo.ConvertTime(last, await zones.OfAsync(other.Subject!, CancellationToken.None)).ToString("d MMMM", CultureInfo.GetCultureInfo("en-AU")) : "";
                await notifier.SendAsync(other.Id, ModuleSet.Home, Told, new Notice("Your home in Foyer is closed", $"{me.Name} closed it. You can open it again{day}.", ClosedGate.Page, "home-closed"), null, true, CancellationToken.None);
            }
        }
        catch (Exception e)
        {
            log.LogWarning("Couldn't tell everyone that the home is closed. {Why}", e.GetType().Name);
        }
    }

    /// <summary>An assistant speaks as its person, and never does this.</summary>
    private async Task<PersonEntity> MeAsync(ServerCallContext context)
    {
        ClaimsPrincipal user = context.GetHttpContext().User;
        if (user.IsAssistant()) throw RpcErrors.PermissionDenied("Open Foyer in a browser to close your home or open it again.");
        return await people.EnsureAsync(PeopleRules.Read(user) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken);
    }
}
