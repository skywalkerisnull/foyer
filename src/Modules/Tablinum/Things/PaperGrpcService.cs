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
public sealed class PaperGrpcService(TablinumDbContext db, HomeClock clock) : PaperService.PaperServiceBase
{
    private const short Receipt = (short)PaperKind.Receipt;

    public override async Task<ListPapersResponse> ListPapers(ListPapersRequest request, ServerCallContext context)
    {
        var receipts = SeesReceipts(context);
        var papers = await db.Papers.AsNoTracking().Include(p => p.Thing).Where(p => receipts || p.Kind != Receipt).OrderByDescending(p => p.AddedAt).ToListAsync(context.CancellationToken);
        return new ListPapersResponse { Papers = { papers.OrderBy(p => p.Thing.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.ThingId).Select(p => ToContract(p, p.Thing.Name, clock)) } };
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<AddPaperResponse> AddPaper(AddPaperRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = Checks.Known(request.ThingId, "Thing");
        var thing = await db.Things.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw Checks.NotFound("Thing");
        var check = new Checks();
        var kind = request.Kind == PaperKind.Unspecified ? PaperKind.Other : request.Kind;
        if (!Enum.IsDefined(kind)) check.Wrong("kind", "Choose one of the kinds.");
        // They couldn't see it again.
        else if (kind == PaperKind.Receipt && !SeesReceipts(context)) check.Wrong("kind", "Receipts are for those who can see what things cost.");
        var name = check.Text("name", request.Name, 120);
        var type = PaperFiles.TypeOf(request.Content.Span);
        if (request.Content.IsEmpty) check.Wrong("content", "Choose a file.");
        else if (request.Content.Length > PaperFiles.MaxBytes) check.Wrong("content", "That file is bigger than 10 MB.");
        else if (type is null) check.Wrong("content", "Choose a PDF, or a JPEG, PNG or WebP photo.");
        check.Done();
        if (await db.Papers.CountAsync(p => p.ThingId == id, ct) >= PaperFiles.MaxPerThing) throw Checks.Invalid("content", $"This already has {PaperFiles.MaxPerThing} papers. Remove one first.");

        var paper = new PaperEntity
        {
            Id = Guid.CreateVersion7(), ThingId = id, Kind = (short)kind, Name = name.Length > 0 ? name : kind == PaperKind.Other ? "Paper" : kind.ToString(), ContentType = type!, SizeBytes = request.Content.Length, AddedAt = clock.Now,
        };
        db.Papers.Add(paper);
        db.PaperFiles.Add(new PaperFileEntity { PaperId = paper.Id, Content = request.Content.ToByteArray() });
        await db.SaveChangesAsync(ct);
        return new AddPaperResponse { Paper = ToContract(paper, thing.Name, clock) };
    }

    public override async Task<Google.Api.HttpBody> GetPaperFile(GetPaperFileRequest request, ServerCallContext context)
    {
        var paper = await FindAsync(request.Id, context);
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

    private async Task<PaperEntity> FindAsync(string said, ServerCallContext context)
    {
        var id = Checks.Known(said, "Paper");
        return await db.Papers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, context.CancellationToken) is { } paper && (paper.Kind != Receipt || SeesReceipts(context)) ? paper : throw Checks.NotFound("Paper");
    }

    internal static Paper ToContract(PaperEntity p, string thing, HomeClock clock) => new()
    {
        Id = p.Id.ToString(), ThingId = p.ThingId.ToString(), ThingName = thing, Kind = (PaperKind)p.Kind, Name = p.Name, ContentType = p.ContentType, SizeBytes = p.SizeBytes, AddedOn = clock.DayOf(p.AddedAt).Iso(),
    };
}
