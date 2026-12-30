using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Household;
using Mise.Server.Infrastructure;
using Mise.Server.Plans;
using Mise.Server.Web;
using Npgsql;

namespace Mise.Server.Cooking.Help;

/// <summary>
/// Asking Lumen about the food while cooking (ADR-0012). Whoever asked is the only one who can read any of it, so everything is looked for with their id. The model is asked through <see cref="IModels"/> alone.
/// </summary>
public sealed class CookHelpGrpcService(MiseDbContext db, CookSessionStore sessions, CookHelpStore store, CookHelpSecrets secrets, PersonDirectory people, IPeople household, MealServings servings, IModels models, MiseApiClient api,
    TimeProvider clock, ISettings settings, ILogger<CookHelpGrpcService> log) : CookHelpService.CookHelpServiceBase
{
    public const int MostText = 500;

    /// <summary>In tokens. Some models think first, and that's counted.</summary>
    private const int Longest = 4000;

    [Authorize(Policy = MisePolicies.CookHelp)]
    public override async Task<GetCookHelpOfferResponse> GetCookHelpOffer(GetCookHelpOfferRequest request, ServerCallContext context)
    {
        if (!store.On) return new() { Offer = new() };
        var state = await models.StateAsync(CookHelpUse.Id, context.CancellationToken);
        return new()
        {
            Offer = new CookHelpOffer
            {
                Available = state.Why is null or NoAnswer.EnoughToday,
                AwaitsYesTo = state.AwaitsYes && context.GetHttpContext().User.IsAdult() ? state.SentTo ?? "" : "",
            },
        };
    }

    [Authorize(Policy = MisePolicies.CookHelp)]
    public override async Task<GetCookHelpResponse> GetCookHelp(GetCookHelpRequest request, ServerCallContext context)
    {
        var (session, me) = await FindAsync(request.SessionId, context);
        return new() { Help = await HelpAsync(session, me, context) };
    }

    [Authorize(Policy = MisePolicies.CookHelp)]
    public override async Task<AddCookPhotoResponse> AddCookPhoto(AddCookPhotoRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (session, me) = await FindAsync(request.SessionId, context);
        Open(session);
        var most = settings.Get(MiseSettings.CookPhotoFile, Whom.Platform);
        if (request.Content.IsEmpty) throw RpcErrors.Invalid("content", "Take or choose a photo.");
        if (request.Content.Length > most) throw RpcErrors.Invalid("content", CookPhotos.TooBig(most));
        var (made, problem) = await CookPhotos.ReadAsync(request.Content.ToByteArray(), settings.Get(MiseSettings.CookPhotoSide), ct);
        if (made is null) throw RpcErrors.Invalid("content", problem!);

        var photo = new CookHelpPhotoEntity
        {
            Id = Guid.CreateVersion7(), SessionId = session.Id, PersonId = me.Id, Content = secrets.HidePhoto(made.Jpeg), Width = made.Width, Height = made.Height, SizeBytes = made.Jpeg.Length, AddedAt = clock.GetUtcNow(),
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Two at once would each take the other's place.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM people WHERE id = {me.Id} FOR UPDATE", ct);
        await db.CookHelpPhotos.Where(p => p.SessionId == session.Id && p.PersonId == me.Id && p.MessageId == null).ExecuteDeleteAsync(ct);
        db.CookHelpPhotos.Add(photo);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Photo = new CookPhoto { Id = photo.Id.ToString(), Width = photo.Width, Height = photo.Height, SizeBytes = photo.SizeBytes } };
    }

    [Authorize(Policy = MisePolicies.CookHelp)]
    public override async Task<Google.Api.HttpBody> GetCookPhotoFile(GetCookPhotoFileRequest request, ServerCallContext context)
    {
        var me = await people.EnsureCallerAsync(context.GetHttpContext().User, context.CancellationToken);
        var id = Guid.TryParse(request.Id, out var g) ? g : throw RpcErrors.NotFound("Photo");
        var photo = await db.CookHelpPhotos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.PersonId == me.Id, context.CancellationToken) ?? throw RpcErrors.NotFound("Photo");
        var headers = context.GetHttpContext().Response.Headers;
        headers.ContentDisposition = "inline; filename=\"photo.jpg\"";
        headers.ContentSecurityPolicy = GivenFile.Policy;
        return new() { ContentType = "image/jpeg", Data = UnsafeByteOperations.UnsafeWrap(secrets.ShowPhoto(photo.Content)) };
    }

    [Authorize(Policy = MisePolicies.CookHelp)]
    public override async Task<DeleteCookPhotoResponse> DeleteCookPhoto(DeleteCookPhotoRequest request, ServerCallContext context)
    {
        var me = await people.EnsureCallerAsync(context.GetHttpContext().User, context.CancellationToken);
        if (Guid.TryParse(request.Id, out var id) && await db.CookHelpPhotos.Where(p => p.Id == id && p.PersonId == me.Id).ExecuteDeleteAsync(context.CancellationToken) == 1) return new();
        throw RpcErrors.NotFound("Photo");
    }

    [Authorize(Policy = MisePolicies.CookHelp)]
    public override async Task<PreviewCookQuestionResponse> PreviewCookQuestion(PreviewCookQuestionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (session, me) = await FindAsync(request.SessionId, context);
        Open(session);
        var asked = await AboutAsync(session, me, request.StepNumber, request.Text, request.PhotoId, ct);
        if (asked.Fixed is not null) return new() { Preview = new CookQuestionPreview { WhyNot = "Foyer answers this one itself, so nothing is sent." } };
        var (state, whyNot) = await store.ReadyAsync(ct);
        if (whyNot.Length > 0) return new() { Preview = new CookQuestionPreview { WhyNot = whyNot, SentTo = state?.SentTo ?? "" } };
        var shown = await models.PreviewAsync<HelpSaid>(CookHelpUse.Id, await QuestionAsync(asked, ct), ct);
        return new() { Preview = new CookQuestionPreview { Body = shown.Value ?? "", SentTo = shown.SentTo ?? "", WhyNot = shown.Why is { } why ? CookHelpWords.Of(why) : "" } };
    }

    [Authorize(Policy = MisePolicies.CookHelp)]
    public override async Task<AskCookHelpResponse> AskCookHelp(AskCookHelpRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (session, me) = await FindAsync(request.SessionId, context);
        Open(session);
        if (!store.On) throw RpcErrors.FailedPrecondition(CookHelpWords.Off);
        await store.LoseAsync(me.Id, ct);
        var asked = await AboutAsync(session, me, request.StepNumber, request.Text, request.PhotoId, ct);
        var message = new CookHelpMessageEntity
        {
            Id = Guid.CreateVersion7(), SessionId = session.Id, PersonId = me.Id, StepNumber = (short)asked.Step, Question = secrets.Hide(asked.Text), HadPhoto = asked.Photo is not null, State = CookHelpMessageEntity.Asking, AskedAt = clock.GetUtcNow(),
        };
        var day = store.Today;
        if (asked.Fixed is not { } own)
        {
            var (state, whyNot) = await store.ReadyAsync(ct);
            if (whyNot.Length > 0) throw RpcErrors.FailedPrecondition(whyNot);
            if (asked.Photo is not null && state!.ReadsPictures == false) throw RpcErrors.FailedPrecondition(CookHelpWords.NoPictures);
            message.SentTo = Cut(state!.SentTo ?? "");
            await BeginAsync(message, asked, day, ct);
            // From here it's for the person's chat, whether or not they're still there: it may be sent and paid for already. How long it may take is the gateway's to say.
            await AnswerAsync(message, asked, day);
        }
        else
        {
            await BeginAsync(message, asked, null, ct);
            await SaveAsync(message, own.Answer, own.Drafts);
        }

        return new() { Help = await HelpAsync(session, me, context) };
    }

    [Authorize(Policy = MisePolicies.CookHelp)]
    public override async Task<AnswerCookDraftResponse> AnswerCookDraft(AnswerCookDraftRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var user = context.GetHttpContext().User;
        var me = await people.EnsureCallerAsync(user, ct);
        await store.LoseAsync(me.Id, ct);
        var id = Guid.TryParse(request.Id, out var g) ? g : throw RpcErrors.NotFound("Suggestion");
        var message = await db.CookHelpMessages.AsNoTracking().Include(m => m.Drafts).FirstOrDefaultAsync(m => m.PersonId == me.Id && m.Drafts.Any(d => d.Id == id), ct) ?? throw RpcErrors.NotFound("Suggestion");
        var draft = message.Drafts.First(d => d.Id == id);
        var session = await db.CookSessions.AsNoTracking().FirstAsync(s => s.Id == message.SessionId, ct);
        if (request.Accept && draft.Kind == CookHelpDraftEntity.RecipeNote && !user.May(MisePolicies.Recipes)) throw RpcErrors.PermissionDenied("Ask an adult to add it to the recipe.");

        var now = clock.GetUtcNow();
        var to = request.Accept ? CookHelpDraftEntity.Running : CookHelpDraftEntity.PutAside;
        // Only one press gets it, however many there are.
        var mine = await db.CookHelpDrafts.Where(d => d.Id == id && (d.State == CookHelpDraftEntity.Waiting || d.State == CookHelpDraftEntity.Failed))
            .ExecuteUpdateAsync(d => d.SetProperty(x => x.State, to).SetProperty(x => x.PressedAt, now).SetProperty(x => x.Problem, ""), ct) == 1;
        if (mine && request.Accept)
        {
            // Begun, it's seen through.
            var problem = await DoAsync(draft, session);
            await db.CookHelpDrafts.Where(d => d.Id == id).ExecuteUpdateAsync(d => d.SetProperty(x => x.State, problem.Length == 0 ? CookHelpDraftEntity.Done : CookHelpDraftEntity.Failed).SetProperty(x => x.Problem, Cut(problem, 300)), CancellationToken.None);
        }

        return new() { Help = await HelpAsync(session, me, context) };
    }

    /// <summary>Does what was accepted through the API anyone uses, as the person, so its rules and permissions are the ones that count. Returns why it couldn't.</summary>
    private async Task<string> DoAsync(CookHelpDraftEntity draft, CookSessionEntity session)
    {
        var text = secrets.Show(draft.Text);
        try
        {
            if (draft.Kind == CookHelpDraftEntity.Timer)
            {
                await api.StartCookTimerAsync(session.Id.ToString(), null, null, text, draft.Minutes, CancellationToken.None);
                return "";
            }

            // The recipe of the dish it was about.
            var message = await db.CookHelpMessages.AsNoTracking().FirstAsync(m => m.Id == draft.MessageId, CancellationToken.None);
            var plan = await sessions.PlanAsync(session.Id, CancellationToken.None);
            var recipeId = CookHelpContext.DishOf(plan, plan.Steps.FirstOrDefault(s => s.Number == message.StepNumber)).Dish?.RecipeId ?? session.RecipeId.ToString();
            if (await api.GetRecipeAsync(recipeId, CancellationToken.None) is not { } recipe) return "The recipe isn't there any more.";
            recipe.Description = $"{recipe.Description.TrimEnd()}\n\nCook's note: {text}".TrimStart();
            await api.UpdateRecipeAsync(recipe, CancellationToken.None);
            return "";
        }
        catch (ApiValidationException e)
        {
            return e.Fields.Count > 0 ? string.Join(' ', e.Fields.Values) : e.Message;
        }
        catch (ApiForbiddenException)
        {
            return "Ask an adult to do that.";
        }
        catch (ApiNotFoundException)
        {
            return "It isn't there any more.";
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return CookHelpWords.MayBeDone;
        }
    }

    /// <param name="Fixed">Set when Foyer answers it by itself.</param>
    private sealed record Asked(int Step, string Text, CookHelpContext About, byte[]? Photo, Guid? PhotoId, (CookHelpAnswer Answer, IReadOnlyList<DraftSaid> Drafts)? Fixed);

    private async Task<Asked> AboutAsync(CookSessionEntity session, PersonEntity me, int stepNumber, string text, string photoId, CancellationToken ct)
    {
        text = text.Trim();
        var errors = new Dictionary<string, string>();
        if (text.Length == 0) errors["text"] = "Ask a question first.";
        else if (text.Length > MostText) errors["text"] = $"Keep the question under {MostText} characters.";
        CookHelpPhotoEntity? photo = null;
        if (photoId.Length > 0 && (!Guid.TryParse(photoId, out var id) || (photo = await db.CookHelpPhotos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.PersonId == me.Id && p.SessionId == session.Id && p.MessageId == null, ct)) is null))
            errors["photo_id"] = "That photo isn't there any more. Take it again.";
        var contract = await sessions.ContractAsync(session.Id, ct);
        if (stepNumber != 0 && contract.Plan.Steps.All(s => s.Number != stepNumber)) errors["step_number"] = "The recipe has changed. Have another look at the step you're on.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        var (dish, _, _) = CookHelpContext.DishOf(contract.Plan, contract.Plan.Steps.FirstOrDefault(s => s.Number == stepNumber));
        var (recipe, profile) = await CookPlanSource.LoadAsync(db, dish is null ? session.RecipeId : Guid.Parse(dish.RecipeId), ct) ?? throw RpcErrors.NotFound("Recipe");
        var before = await store.BeforeAsync(session.Id, me.Id, ct);
        var about = CookHelpContext.Of(contract, stepNumber, recipe, profile, await AllergiesAsync(session, ct), text, photo is not null, before, clock.GetUtcNow());
        return new(stepNumber, text, about, photo is null ? null : secrets.ShowPhoto(photo.Content), photo?.Id,
            FoodSafety.IsForAThermometer(text, about.InHand, out var food) ? CookHelpAnswer.Fixed(food, about.Guide, photo is not null) : null);
    }

    /// <summary>What those eating this meal can't have. A cook with no planned meal says nothing of who eats it.</summary>
    private async Task<IReadOnlyList<string>> AllergiesAsync(CookSessionEntity session, CancellationToken ct)
    {
        if (session.MealEntryId is not { } id || await db.MealEntries.AsNoTracking().Include(m => m.Eaters).Include(m => m.With).FirstOrDefaultAsync(m => m.Id == id, ct) is not { } entry) return [];
        var eating = (await servings.ResolveAsync([entry], ct))[entry.Id].PersonIds;
        return [.. (await db.People.AsNoTracking().Where(p => eating.Contains(p.Id)).Select(p => p.Allergies).ToListAsync(ct)).SelectMany(a => a)];
    }

    private async Task<ModelQuestion> QuestionAsync(Asked asked, CancellationToken ct) => new(CookHelpUse.Rules, asked.About.Text, await NamesAsync(ct), Longest) { Pictures = asked.Photo is { } photo ? [photo] : [] };

    /// <summary>Everybody's names, grown-ups' too: a recipe, a timer and a question can all have one in them. Null when they can't be had, and then nothing is sent.</summary>
    private async Task<Hidden?> NamesAsync(CancellationToken ct)
    {
        try
        {
            var ours = await db.People.AsNoTracking().Select(p => new { p.Name, p.SubjectName }).ToListAsync(ct);
            var all = (await household.AllAsync(ct)).Everyone.Select(p => p.Name).Concat(ours.SelectMany(p => new[] { p.Name, p.SubjectName }));
            return new("person", [.. all.Where(n => n.Trim().Length > 0).SelectMany(n => new[] { n, n.Trim().Split(' ')[0] }).Distinct(StringComparer.Ordinal)]);
        }
#pragma warning disable CA1031 // Whatever the reason, without the names nothing goes.
        catch (Exception) when (!ct.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>Puts it in the chat as being asked, with its photo, and counts it when it's to be sent.</summary>
    private async Task BeginAsync(CookHelpMessageEntity message, Asked asked, DateOnly? day, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (day is { } today && !await store.TakeAsync(message.PersonId, today, ct)) throw RpcErrors.FailedPrecondition(CookHelpWords.EnoughToday);
        db.CookHelpMessages.Add(message);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            throw RpcErrors.FailedPrecondition(CookHelpWords.Busy);
        }

        if (asked.PhotoId is { } photo && await db.CookHelpPhotos.Where(p => p.Id == photo && p.MessageId == null).ExecuteUpdateAsync(p => p.SetProperty(x => x.MessageId, message.Id), ct) == 0)
            throw RpcErrors.Invalid("photo_id", "That photo isn't there any more. Take it again.");
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task AnswerAsync(CookHelpMessageEntity message, Asked asked, DateOnly day)
    {
        ModelAnswer<HelpSaid> said;
        try
        {
            said = await models.AskAsync<HelpSaid>(CookHelpUse.Id, await QuestionAsync(asked, CancellationToken.None), CancellationToken.None);
        }
#pragma warning disable CA1031 // A question left being asked would keep them from asking another. Its words aren't logged.
        catch (Exception e)
#pragma warning restore CA1031
        {
            log.LogWarning("Asking about a cook failed: {What}", e.GetType().Name);
            said = new(null, null, NoAnswer.NotAnswering);
        }

        if (said.Value is { } value)
        {
            var (answer, drafts) = CookHelpAnswer.From(value, asked.About, asked.Photo is not null);
            await SaveAsync(message, answer, drafts);
            return;
        }

        var why = said.Why ?? NoAnswer.NotAnswering;
        // None of these left the house.
        var unsent = why is NoAnswer.Off or NoAnswer.NotAgreed or NoAnswer.NoModel or NoAnswer.NothingHidden or NoAnswer.NobodyAsking or NoAnswer.NotForAssistants or NoAnswer.EnoughToday;
        if (unsent) await store.GiveBackAsync(message.PersonId, day, CancellationToken.None);
        await db.CookHelpMessages.Where(m => m.Id == message.Id && m.State == CookHelpMessageEntity.Asking).ExecuteUpdateAsync(m => m
            .SetProperty(x => x.State, CookHelpMessageEntity.Failed).SetProperty(x => x.Problem, CookHelpWords.Of(why)).SetProperty(x => x.SentTo, x => unsent ? "" : x.SentTo), CancellationToken.None);
        // The photo's there to try again with, unless they've taken another since.
        await db.CookHelpPhotos.Where(p => p.MessageId == message.Id && !db.CookHelpPhotos.Any(o => o.SessionId == p.SessionId && o.PersonId == p.PersonId && o.MessageId == null))
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.MessageId, (Guid?)null).SetProperty(x => x.AddedAt, clock.GetUtcNow()), CancellationToken.None);
    }

    private async Task SaveAsync(CookHelpMessageEntity message, CookHelpAnswer answer, IReadOnlyList<DraftSaid> drafts)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        var hidden = store.Hide(answer);
        // The cook may have been finished meanwhile, and all of this with it.
        if (await db.CookHelpMessages.Where(m => m.Id == message.Id && m.State == CookHelpMessageEntity.Asking).ExecuteUpdateAsync(m => m.SetProperty(x => x.State, CookHelpMessageEntity.Answered).SetProperty(x => x.Answer, hidden), CancellationToken.None) == 0) return;
        db.CookHelpDrafts.AddRange(drafts.Select((d, i) => new CookHelpDraftEntity { Id = Guid.CreateVersion7(), MessageId = message.Id, Position = (short)i, Kind = (short)d.Kind, Text = secrets.Hide(d.Text), Minutes = d.Minutes }));
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        db.ChangeTracker.Clear();
    }

    private async Task<(CookSessionEntity Session, PersonEntity Me)> FindAsync(string sessionId, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = CookSessionStore.ParseId(sessionId);
        var me = await people.EnsureCallerAsync(context.GetHttpContext().User, ct);
        return (await db.CookSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw RpcErrors.NotFound("Cook session"), me);
    }

    private static void Open(CookSessionEntity session)
    {
        if (session.State != CookSessionEntity.Active) throw RpcErrors.FailedPrecondition(CookSessionStore.FinishedMessage);
    }

    private Task<CookHelp> HelpAsync(CookSessionEntity session, PersonEntity me, ServerCallContext context) => store.ContractAsync(session, me.Id, context.GetHttpContext().User, CancellationToken.None);

    private static string Cut(string text, int most = 200) => text.Length <= most ? text : text[..most];
}
