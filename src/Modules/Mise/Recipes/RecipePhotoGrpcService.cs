using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;

namespace Mise.Server.Recipes;

/// <summary>Photos of recipes and their steps (ADR-0015). They stay here: nothing gives one to a model or to anyone outside the home.</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed class RecipePhotoGrpcService(MiseDbContext db, TimeProvider clock, ISettings settings) : RecipePhotoService.RecipePhotoServiceBase
{
    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<AddRecipePhotoResponse> AddRecipePhoto(AddRecipePhotoRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var recipeId = Id(request.RecipeId, "Recipe");
        var caption = Caption(request.Caption);
        var id = request.Id.Length == 0 ? Guid.CreateVersion7() : Guid.TryParse(request.Id, out var own) && own != Guid.Empty ? own : throw RpcErrors.Invalid("id", "Give a UUID, or leave it out.");
        if (await KeptAsync(id, recipeId, ct) is { } kept) return kept;
        await CheckRoomAsync(recipeId, request.StepNumber, ct);

        var most = settings.Get(MiseSettings.CookPhotoFile, Whom.Platform);
        if (request.Content.IsEmpty) throw RpcErrors.Invalid("content", "Take or choose a photo.");
        if (request.Content.Length > most) throw RpcErrors.Invalid("content", PhotoMaker.TooBig(most));
        var (large, problem) = await PhotoMaker.ReadAsync(request.Content.ToByteArray(), settings.Get(MiseSettings.RecipePhotoSide), ct);
        if (large is null) throw RpcErrors.Invalid("content", problem!);
        var (small, wrong) = await PhotoMaker.ReadAsync(large.Jpeg, RecipePhotos.SmallSide, ct);
        if (small is null) throw RpcErrors.Invalid("content", wrong!);

        // Everything is checked again now that nobody else can change the recipe: making the pictures takes a while.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await db.HoldRecipeAsync(recipeId, ct)) throw RpcErrors.NotFound("Recipe");
        if (await KeptAsync(id, recipeId, ct) is { } meanwhile) return meanwhile;
        await CheckRoomAsync(recipeId, request.StepNumber, ct);
        var photo = new RecipePhotoEntity
        {
            Id = id, RecipeId = recipeId, Position = (await db.RecipePhotos.Where(p => p.RecipeId == recipeId).MaxAsync(p => (int?)p.Position, ct) ?? -1) + 1, StepPosition = At(request.StepNumber), Caption = caption,
            Width = large.Width, Height = large.Height, SmallWidth = small.Width, SmallHeight = small.Height, SizeBytes = large.Jpeg.Length, AddedAt = clock.GetUtcNow(),
        };
        db.RecipePhotos.Add(photo);
        db.RecipePhotoFiles.Add(new RecipePhotoFileEntity { PhotoId = id, Large = large.Jpeg, Small = small.Jpeg });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Photo = photo.ToContract() };
    }

    public override async Task<Google.Api.HttpBody> GetRecipePhotoFile(GetRecipePhotoFileRequest request, ServerCallContext context)
    {
        var id = Id(request.Id, "Photo");
        var files = db.RecipePhotoFiles.AsNoTracking().Where(f => f.PhotoId == id);
        var file = await (request.Size == RecipePhotoSize.Small ? files.Select(f => f.Small) : files.Select(f => f.Large)).FirstOrDefaultAsync(context.CancellationToken) ?? throw RpcErrors.NotFound("Photo");
        RecipePhotoFile.Say(context.GetHttpContext().Response.Headers);
        return new() { ContentType = RecipePhotoFile.Type, Data = UnsafeByteOperations.UnsafeWrap(file) };
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<UpdateRecipePhotoResponse> UpdateRecipePhoto(UpdateRecipePhotoRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var photo = await HeldAsync(Id(request.Id, "Photo"), ct);
        if (request.HasCaption) photo.Caption = Caption(request.Caption);
        if (request.HasStepNumber)
        {
            await CheckStepAsync(photo.RecipeId, request.StepNumber, ct);
            photo.StepPosition = At(request.StepNumber);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Photo = photo.ToContract() };
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<OrderRecipePhotosResponse> OrderRecipePhotos(OrderRecipePhotosRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var recipeId = Id(request.RecipeId, "Recipe");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await db.HoldRecipeAsync(recipeId, ct)) throw RpcErrors.NotFound("Recipe");
        var photos = RecipePhotos.InOrder(await db.RecipePhotos.Where(p => p.RecipeId == recipeId).ToListAsync(ct)).ToList();
        var wanted = request.PhotoIds.Select(p => Guid.TryParse(p, out var id) ? id : Guid.Empty).ToList();
        if (wanted.Except(photos.Select(p => p.Id)).Any()) throw RpcErrors.Invalid("photo_ids", "One of those isn't a photo of this recipe any more.");
        // Those not named keep their order, after the rest.
        var ordered = photos.OrderBy(p => wanted.IndexOf(p.Id) is >= 0 and var at ? at : int.MaxValue).ToList();
        for (var i = 0; i < ordered.Count; i++) ordered[i].Position = i;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Photos = { ordered.Select(p => p.ToContract()) } };
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<DeleteRecipePhotoResponse> DeleteRecipePhoto(DeleteRecipePhotoRequest request, ServerCallContext context)
    {
        var id = Id(request.Id, "Photo");
        return await db.RecipePhotos.Where(p => p.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 1 ? new() : throw RpcErrors.NotFound("Photo");
    }

    private static Guid Id(string id, string what) => Guid.TryParse(id, out var guid) ? guid : throw RpcErrors.NotFound(what);

    private static int? At(int stepNumber) => stepNumber == 0 ? null : stepNumber - 1;

    private static string Caption(string caption) =>
        caption.Trim() is { Length: <= RecipePhotos.MostCaption } text ? text : throw RpcErrors.Invalid("caption", $"Keep it to {RecipePhotos.MostCaption} characters.");

    /// <summary>The one already kept as <paramref name="id"/>: it was sent twice.</summary>
    private async Task<AddRecipePhotoResponse?> KeptAsync(Guid id, Guid recipeId, CancellationToken ct) =>
        await db.RecipePhotos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } kept ? null
        : kept.RecipeId == recipeId ? new() { Photo = kept.ToContract() } : throw RpcErrors.Invalid("id", "That's another recipe's photo.");

    /// <summary>The photo, with its recipe held first, as adding and saving a recipe do: two at once wait for each other.</summary>
    private async Task<RecipePhotoEntity> HeldAsync(Guid id, CancellationToken ct)
    {
        var recipe = await db.RecipePhotos.Where(p => p.Id == id).Select(p => (Guid?)p.RecipeId).FirstOrDefaultAsync(ct);
        if (recipe is null || !await db.HoldRecipeAsync(recipe.Value, ct)) throw RpcErrors.NotFound("Photo");
        return await db.RecipePhotos.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw RpcErrors.NotFound("Photo");
    }

    private async Task CheckRoomAsync(Guid recipeId, int stepNumber, CancellationToken ct)
    {
        await CheckStepAsync(recipeId, stepNumber, ct);
        var each = settings.Get(MiseSettings.RecipePhotosEach);
        if (await db.RecipePhotos.CountAsync(p => p.RecipeId == recipeId, ct) is var has && has >= each)
            throw RpcErrors.Invalid("content", $"This recipe already has {has} {(has == 1 ? "photo" : "photos")}. {(has == each ? "Remove one first." : $"Up to {each} are kept now, so it can't take another.")}");
    }

    private async Task CheckStepAsync(Guid recipeId, int stepNumber, CancellationToken ct)
    {
        if (!await db.Recipes.AnyAsync(r => r.Id == recipeId, ct)) throw RpcErrors.NotFound("Recipe");
        if (stepNumber != 0 && !await db.Set<RecipeStepEntity>().AnyAsync(s => s.RecipeId == recipeId && s.Position == stepNumber - 1, ct)) throw RpcErrors.Invalid("step_number", "The recipe doesn't have that step any more.");
    }
}

/// <summary>How a recipe's picture is answered, by the API and by the pages' own address for it.</summary>
internal static class RecipePhotoFile
{
    public const string Type = "image/jpeg";

    /// <summary>It never changes under its id, so a browser keeps it. Only the browser: it's the household's.</summary>
    public static void Say(IHeaderDictionary headers)
    {
        headers.CacheControl = "private, max-age=31536000, immutable";
        headers.ContentDisposition = "inline; filename=\"photo.jpg\"";
        headers.ContentSecurityPolicy = GivenFile.Policy;
    }
}
