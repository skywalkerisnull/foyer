using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;

namespace Mise.Server.Recipes;

/// <summary>Photos of recipes and their steps (ADR-0015). They stay here: nothing gives one to a model or to anyone outside the home.</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed class RecipePhotoGrpcService(MiseDbContext db, TimeProvider clock, ISettings settings, [FromKeyedServices(MiseModule.Id)] IFiles files) : RecipePhotoService.RecipePhotoServiceBase
{
    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<AddRecipePhotoResponse> AddRecipePhoto(AddRecipePhotoRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (!files.AreKept) throw new RpcException(new(StatusCode.FailedPrecondition, "This Foyer has nowhere to keep photos."));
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

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The same photo sent twice at once: the second waits, and finds it kept. So nobody else has these files in hand, and they may be removed if this comes to nothing.
        await db.TakeTurnAsync($"mise.recipe-photo.{id}", ct);
        if (await KeptAsync(id, recipeId, ct) is { } meanwhile) return meanwhile;
        var row = false;
        try
        {
            // The files first: a photo is never there without them.
            await db.WantFilesAsync(RecipePhotoFiles.Both(id), ct);
            await files.PutAsync(RecipePhotoFiles.Large(id), new MemoryStream(large.Jpeg, writable: false), RecipePhotoFile.Type, ct);
            await files.PutAsync(RecipePhotoFiles.Small(id), new MemoryStream(small.Jpeg, writable: false), RecipePhotoFile.Type, ct);

            // Everything is checked again now that nobody else can change the recipe: making the pictures and keeping them takes a while.
            if (!await db.HoldRecipeAsync(recipeId, ct)) throw RpcErrors.NotFound("Recipe");
            await CheckRoomAsync(recipeId, request.StepNumber, ct);
            var photo = new RecipePhotoEntity
            {
                Id = id, RecipeId = recipeId, Position = (await db.RecipePhotos.Where(p => p.RecipeId == recipeId).MaxAsync(p => (int?)p.Position, ct) ?? -1) + 1, StepPosition = At(request.StepNumber), Caption = caption,
                Width = large.Width, Height = large.Height, SmallWidth = small.Width, SmallHeight = small.Height, SizeBytes = large.Jpeg.Length, AddedAt = clock.GetUtcNow(),
            };
            db.RecipePhotos.Add(photo);
            await db.SaveChangesAsync(ct);
            // From here it may be kept whatever is heard back.
            row = true;
            await transaction.CommitAsync(ct);
            return new() { Photo = photo.ToContract() };
        }
        catch (FilesAwayException)
        {
            throw Away();
        }
        finally
        {
            if (!row) await RemoveAsync(id);
        }
    }

    public override async Task<Google.Api.HttpBody> GetRecipePhotoFile(GetRecipePhotoFileRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = Id(request.Id, "Photo");
        // One that was removed has its file for a while yet.
        if (!await db.RecipePhotos.AnyAsync(p => p.Id == id, ct)) throw RpcErrors.NotFound("Photo");
        try
        {
            await using var file = await files.OpenAsync(request.Size == RecipePhotoSize.Small ? RecipePhotoFiles.Small(id) : RecipePhotoFiles.Large(id), ct) ?? throw RpcErrors.NotFound("Photo");
            // Whole, as it's a picture made here and never large. A stream of these would have a line's end after each piece over HTTP, and so be no picture.
            var data = await ByteString.FromStreamAsync(file.Content, ct);
            RecipePhotoFile.Say(context.GetHttpContext().Response.Headers);
            return new() { ContentType = RecipePhotoFile.Type, Data = data };
        }
        catch (Exception e) when (e is FilesAwayException or IOException or HttpRequestException)
        {
            throw Away();
        }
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
        var ct = context.CancellationToken;
        var id = Id(request.Id, "Photo");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.RecipePhotos.Where(p => p.Id == id).ExecuteDeleteAsync(ct) == 0) throw RpcErrors.NotFound("Photo");
        await db.LetFilesGoAsync(RecipePhotoFiles.Both(id), clock.GetUtcNow(), ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private static RpcException Away() => new(new(StatusCode.Unavailable, "Photos can't be reached just now."));

    /// <summary>After a photo that came to nothing. If this can't be done either, they're removed with whatever else nothing names.</summary>
    private async Task RemoveAsync(Guid id)
    {
        try
        {
            foreach (var name in RecipePhotoFiles.Both(id)) await files.RemoveAsync(name, CancellationToken.None);
        }
        catch (FilesAwayException)
        {
            // Later, then.
        }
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
