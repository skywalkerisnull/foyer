using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Foyer.Host.TakingHome;

/// <summary>A home's own copy of everything it keeps (ADR-0028, section 11). Each adult's is their own: it has what they may open, and nobody else can get it.</summary>
[Authorize(Policy = Policies.Adult), ClosingHome.WhileClosed]
internal sealed class TakingHomeGrpcService(HomeDbContext db, HomeExports exports, PersonDirectory people, PartsStore parts, ModuleSet modules, ISettings settings, [FromKeyedServices(ModuleSet.Home)] IFiles files, TimeProvider clock)
    : TakingHomeService.TakingHomeServiceBase
{
    public override async Task<GetHomeExportResponse> GetHomeExport(GetHomeExportRequest request, ServerCallContext context)
    {
        var (me, ct) = (await MeAsync(context), context.CancellationToken);
        var (_, closed) = await OpenAsync(parts, modules, context.GetHttpContext().User, ct);
        var answer = new GetHomeExportResponse { CanBeMade = files.AreKept, KeptDays = settings.Get(HomeSettings.ExportKept) };
        answer.NotOpen.Add(closed.Select(m => m.Name));
        if (await LastAsync(db, me, ct) is { } export) answer.Export = ToContract(export);
        return answer;
    }

    public override async Task<StartHomeExportResponse> StartHomeExport(StartHomeExportRequest request, ServerCallContext context)
    {
        var (me, ct) = (await MeAsync(context), context.CancellationToken);
        if (!files.AreKept) throw RpcErrors.FailedPrecondition("There’s nowhere to keep a copy: files aren’t kept in this Foyer. Whoever runs it can set that up.");
        var (open, _) = await OpenAsync(parts, modules, context.GetHttpContext().User, ct);
        foreach (var before in await db.Exports.AsNoTracking().Where(e => e.AskedBy == me).ToListAsync(ct))
        {
            // Pressed twice, it's the same one.
            if (before.State == HomeExportEntity.Making) return new() { Export = ToContract(before) };
            await exports.RemoveAsync(before.Id, ct);
        }

        var export = new HomeExportEntity { Id = Guid.CreateVersion7(), AskedBy = me, AskedAt = clock.GetUtcNow(), Parts = [.. open.Select(m => m.Id)] };
        db.Exports.Add(export);
        await db.SaveChangesAsync(ct);
        exports.Ring();
        return new() { Export = ToContract(export) };
    }

    public override async Task<DeleteHomeExportResponse> DeleteHomeExport(DeleteHomeExportRequest request, ServerCallContext context)
    {
        var (me, ct) = (await MeAsync(context), context.CancellationToken);
        foreach (var id in await db.Exports.Where(e => e.AskedBy == me).Select(e => e.Id).ToListAsync(ct)) await exports.RemoveAsync(id, ct);
        return new();
    }

    private HomeExport ToContract(HomeExportEntity e) => new()
    {
        Id = e.Id.ToString(), State = (HomeExportState)e.State, AskedAt = e.AskedAt.ToTimestamp(), Problem = e.Problem, SizeBytes = e.Size,
        MadeAt = e.State == HomeExportEntity.Ready ? e.DoneAt?.ToTimestamp() : null, GoesAt = e.State == HomeExportEntity.Ready ? exports.GoesAt(e).ToTimestamp() : null,
    };

    private Task<Guid> MeAsync(ServerCallContext context) => MeAsync(people, context.GetHttpContext().User, context.CancellationToken);

    /// <summary>An assistant speaks as its person, and is never given this.</summary>
    internal static async Task<Guid> MeAsync(PersonDirectory people, ClaimsPrincipal user, CancellationToken ct) => user.IsAssistant() ? throw RpcErrors.PermissionDenied("Open Foyer in a browser to take a copy of your home.") :
        (await people.EnsureAsync(PeopleRules.Read(user) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), ct)).Id;

    internal static Task<HomeExportEntity?> LastAsync(HomeDbContext db, Guid me, CancellationToken ct) => db.Exports.AsNoTracking().Where(e => e.AskedBy == me).OrderByDescending(e => e.AskedAt).FirstOrDefaultAsync(ct);

    /// <summary>The parts somebody may open, and those they may not. One that's turned off has its records still, so it's among them by who it would be open to.</summary>
    internal static async Task<(List<ModuleInfo> Open, List<ModuleInfo> Closed)> OpenAsync(PartsStore parts, ModuleSet modules, ClaimsPrincipal user, CancellationToken ct)
    {
        var (all, may) = (modules.Known.Where(m => modules.IsInstalled(m.Id)).ToList(), await parts.MayOpenAsync(user, ct));
        return ([.. all.Where(m => may.Contains(m.Id))], [.. all.Where(m => !may.Contains(m.Id))]);
    }
}
