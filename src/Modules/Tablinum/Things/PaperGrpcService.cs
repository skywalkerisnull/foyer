using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Tablinum.Contracts.Things.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Things;

/// <summary>Files are kept in the database: a container's disk is read-only, and the nightly backup is of the database.</summary>
[Authorize(Policy = Policies.Member)]
public sealed class PaperGrpcService(TablinumDbContext db, HomeClock clock, ISettings settings) : PaperService.PaperServiceBase
{
    private const short Receipt = (short)PaperKind.Receipt;

    public override async Task<ListPapersResponse> ListPapers(ListPapersRequest request, ServerCallContext context)
    {
        var receipts = SeesReceipts(context);
        var papers = await db.Papers.AsNoTracking().Include(p => p.Thing).Include(p => p.Work).Where(p => receipts || p.Kind != Receipt).OrderByDescending(p => p.AddedAt).ToListAsync(context.CancellationToken);
        return new ListPapersResponse { Papers = { papers.OrderBy(p => p.Thing is null).ThenBy(p => p.Thing?.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.ThingId).Select(p => ToContract(p, clock)) } };
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<AddPaperResponse> AddPaper(AddPaperRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        Guid? done = request.WorkId.Length > 0 ? Checks.Known(request.WorkId, "Record") : null;
        // One about what was done to a thing is that thing's too.
        var id = done is null ? Checks.Known(request.ThingId, "Thing") : await db.Work.Where(w => w.Id == done).Select(w => w.ThingId).FirstOrDefaultAsync(ct);
        var own = Checks.Own("id", request.Id);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.InTurnAsync(own, ct);
        if (id is { } its && !await db.HoldThingAsync(its, ct)) throw Checks.NotFound("Thing");
        var thing = id is null ? null : await db.Things.AsNoTracking().FirstAsync(t => t.Id == id, ct);
        var work = done is null ? null : (await db.Work.Where(w => w.Id == done).ForKeyShare().AsNoTracking().ToListAsync(ct)).SingleOrDefault() ?? throw Checks.NotFound("Record");
        var check = new Checks();
        var kind = request.Kind == PaperKind.Unspecified ? PaperKind.Other : request.Kind;
        if (!Enum.IsDefined(kind)) check.Wrong("kind", "Choose one of the kinds.");
        // They couldn't see it again.
        else if (kind == PaperKind.Receipt && !SeesReceipts(context)) check.Wrong("kind", "Receipts are for those who can see what things cost.");
        var name = check.Text("name", request.Name, 120);
        var type = PaperFiles.TypeOf(request.Content.Span);
        if (request.Content.IsEmpty) check.Wrong("content", "Choose a file.");
        else if (settings.Get(TablinumSettings.PaperSize, Whom.Platform) is var most && request.Content.Length > most) check.Wrong("content", PaperFiles.TooBig(most));
        else if (type is null) check.Wrong("content", "Choose a PDF, or a JPEG, PNG or WebP photo.");
        check.Done();
        if (name.Length == 0) name = kind == PaperKind.Other ? "Paper" : kind.ToString();
        var hash = SHA256.HashData(request.Content.Span);
        if (await db.Papers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == own, ct) is { } there)
        {
            // Sent twice: it's kept, as this.
            return (there.ThingId, there.WorkId, there.Kind, there.Name) == (id, done, (short)kind, name) && hash.AsSpan().SequenceEqual(there.Sha256) ? new AddPaperResponse { Paper = ToContract(there, clock, thing?.Name, work) } : throw Checks.Invalid("id", Checks.Saved);
        }

        var each = settings.Get(TablinumSettings.PapersEach, Whom.Platform);
        if (await db.Papers.CountAsync(p => id != null ? p.ThingId == id : p.WorkId == done, ct) is var has && has >= each) throw Checks.Invalid("content", $"This already has {has} papers. {(has == each ? "Remove one first." : $"Up to {each} are kept now, so it can't take another.")}");

        var paper = new PaperEntity
        {
            Id = own, ThingId = id, WorkId = done, Kind = (short)kind, Name = name, ContentType = type!, SizeBytes = request.Content.Length, Sha256 = hash, AddedAt = clock.Now,
        };
        db.Papers.Add(paper);
        await db.SaveNewAsync("id", ct);
        // As it came, without a copy: they're big. What's read from JSON or gRPC is an array of its own, and it isn't tracked.
        var content = MemoryMarshal.TryGetArray(request.Content.Memory, out var bytes) && bytes.Array is { } whole && whole.Length == bytes.Count ? whole : request.Content.ToByteArray();
        await db.BulkInsertAsync([new PaperFileEntity { PaperId = paper.Id, Content = content }], ct);
        await transaction.CommitAsync(ct);
        return new AddPaperResponse { Paper = ToContract(paper, clock, thing?.Name, work) };
    }

    public override async Task<Google.Api.HttpBody> GetPaperFile(GetPaperFileRequest request, ServerCallContext context)
    {
        // One left with an old home is still there to read.
        var paper = await FindAsync(request.Id, context, leftToo: true);
        var file = await db.PaperFiles.AsNoTracking().FirstAsync(f => f.PaperId == paper.Id, context.CancellationToken);
        var headers = context.GetHttpContext().Response.Headers;
        // Photos show in the browser. Anything else is a download, opened by whatever the phone opens it with, never as part of Foyer.
        var how = new ContentDispositionHeaderValue(paper.ContentType.StartsWith("image/", StringComparison.Ordinal) ? "inline" : "attachment");
        how.SetHttpFileName(PaperFiles.FileName(paper.Name, paper.ContentType));
        headers.ContentDisposition = how.ToString();
        headers.ContentSecurityPolicy = GivenFile.Policy;
        return new Google.Api.HttpBody { ContentType = paper.ContentType, Data = UnsafeByteOperations.UnsafeWrap(file.Content) };
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<DeletePaperResponse> DeletePaper(DeletePaperRequest request, ServerCallContext context)
    {
        var paper = await FindAsync(request.Id, context);
        await db.Papers.Where(p => p.Id == paper.Id).ExecuteDeleteAsync(context.CancellationToken);
        return new DeletePaperResponse();
    }

    private static bool SeesReceipts(ServerCallContext context) => context.GetHttpContext().User.May(TablinumPermissions.Costs);

    private async Task<PaperEntity> FindAsync(string said, ServerCallContext context, bool leftToo = false)
    {
        var id = Checks.Known(said, "Paper");
        var papers = leftToo ? db.Papers.IgnoreQueryFilters([TablinumDbContext.Here]) : db.Papers;
        return await papers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, context.CancellationToken) is { } paper && (paper.Kind != Receipt || SeesReceipts(context)) ? paper : throw Checks.NotFound("Paper");
    }

    internal static Paper ToContract(PaperEntity p, HomeClock clock, string? thing = null, WorkEntity? work = null) => new()
    {
        Id = p.Id.ToString(), ThingId = p.ThingId?.ToString() ?? "", ThingName = thing ?? p.Thing?.Name ?? "", WorkId = p.WorkId?.ToString() ?? "", WorkWhat = (work ?? p.Work)?.What ?? "", JobId = (work ?? p.Work)?.JobId?.ToString() ?? "", Kind = (PaperKind)p.Kind, Name = p.Name, ContentType = p.ContentType, SizeBytes = p.SizeBytes, AddedOn = clock.DayOf(p.AddedAt).Iso(),
    };
}
