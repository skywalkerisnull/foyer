using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Cooking;
using Mise.Server.Cooking.Help;
using Mise.Server.Data;
using Mise.Server.Household;
using Mise.Server.Infrastructure;
using Mise.Server.Plans;

namespace Mise.Server.Recipes;

/// <summary>
/// Notes for the next time a recipe is cooked, and the changes that come of them (Mise's ADR-0020). Notes are family words: nothing here puts one in a log, an error or a trace.
/// </summary>
public sealed class RecipeNoteGrpcService(MiseDbContext db, PersonDirectory people, NamesToHide names, IModels models, ISettings settings, TimeProvider clock) : RecipeNoteService.RecipeNoteServiceBase
{
    public const int MaxNote = 500;
    private const int MostMade = 5;

    /// <summary>In tokens. Some models think first, and that's counted.</summary>
    private const int Longest = 6000;

    public override async Task<ListRecipeNotesResponse> ListRecipeNotes(ListRecipeNotesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.RecipeId, "Recipe");
        var (recipe, _) = await CookPlanSource.LoadAsync(db, id, ct) ?? throw RpcErrors.NotFound("Recipe");
        var notes = await OpenAsync(id, ct);
        var answer = new ListRecipeNotesResponse { Notes = { notes.Select(ToContract) }, Suggesting = new() };
        if (!context.GetHttpContext().User.May(MisePolicies.Recipes)) return answer;

        var all = await db.RecipeChanges.AsNoTracking().Include(c => c.Changes).Where(c => c.RecipeId == id && (c.State == RecipeChangesEntity.Waiting || c.State == RecipeChangesEntity.Made)).OrderByDescending(c => c.MadeAt ?? c.CreatedAt).ThenByDescending(c => c.Id).ToListAsync(ct);
        // One whose lines have all been edited since has nothing left to offer.
        answer.Waiting.AddRange(all.Where(c => c.State == RecipeChangesEntity.Waiting).Select(c => ToContract(c, recipe)).Where(c => c.Changes.Any(x => !x.Left)));
        answer.Made.AddRange(all.Where(c => c.State == RecipeChangesEntity.Made).Take(MostMade).Select(c => ToContract(c, recipe)));
        if (notes.Count > 0 && settings.Get(MiseSettings.SuggestChanges))
        {
            var state = await models.StateAsync(ImproveUse.Id, ct);
            answer.Suggesting = new() { Can = state.Why is null, SentTo = state.SentTo ?? "", WhyNot = state.Why is NoAnswer.EnoughToday ? CookHelpWords.Of(NoAnswer.EnoughToday) : "" };
        }

        return answer;
    }

    public override async Task<AddRecipeNoteResponse> AddRecipeNote(AddRecipeNoteRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.RecipeId, "Recipe");
        var text = request.Text.Trim();
        if (text.Length is 0 or > MaxNote) throw RpcErrors.Invalid("text", text.Length == 0 ? "Write what to change next time." : $"Keep the note under {MaxNote} characters.");
        var me = await people.EnsureCallerAsync(context.GetHttpContext().User, ct);
        Guid? session = null;
        if (request.CookSessionId.Length > 0)
        {
            session = Guid.TryParse(request.CookSessionId, out var s) && await db.CookSessions.AnyAsync(c => c.Id == s && (c.RecipeId == id || c.Dishes.Any(d => d.RecipeId == id)), ct)
                ? s : throw RpcErrors.Invalid("cook_session_id", "That wasn't a cook of this recipe.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await db.HoldRecipeAsync(id, ct)) throw RpcErrors.NotFound("Recipe");
        var most = settings.Get(MiseSettings.RecipeNotesEach);
        if (await db.RecipeNotes.CountAsync(n => n.RecipeId == id && n.ChangesId == null, ct) >= most) throw RpcErrors.FailedPrecondition($"This recipe has {most} notes already. Clear one first.");
        var note = new RecipeNoteEntity { Id = Guid.CreateVersion7(), RecipeId = id, SessionId = session, PersonId = me.Id, Text = text, CreatedAt = clock.GetUtcNow() };
        db.RecipeNotes.Add(note);
        await db.SaveChangesAsync(ct);
        if (session is not null) await db.CookSessions.Where(c => c.Id == session && c.NoteWaitsFor == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.NoteWaitsFor, (Guid?)null), ct);
        await transaction.CommitAsync(ct);
        return new() { Note = ToContract(note) };
    }

    /// <summary>
    /// One written as a cook is finished, which nothing about the recipe may stop. False when the recipe has its most already: the cook keeps it, and
    /// says so until it's kept (AddRecipeNote, with the cook) or the recipe's gone.
    /// </summary>
    internal static async Task<bool> AddIfRoomAsync(MiseDbContext db, ISettings settings, Guid recipe, Guid session, Guid person, string text, DateTimeOffset now, CancellationToken ct)
    {
        if (!await db.HoldRecipeAsync(recipe, ct)) return true;
        if (await db.RecipeNotes.CountAsync(n => n.RecipeId == recipe && n.ChangesId == null, ct) >= settings.Get(MiseSettings.RecipeNotesEach)) return false;
        db.RecipeNotes.Add(new() { Id = Guid.CreateVersion7(), RecipeId = recipe, SessionId = session, PersonId = person, Text = text, CreatedAt = now });
        return true;
    }

    /// <summary>The latest note of each of these, and how many it has.</summary>
    internal static async Task FillAsync(MiseDbContext db, IReadOnlyCollection<Recipe> recipes, CancellationToken ct)
    {
        var ids = recipes.Select(r => Guid.Parse(r.Id)).ToList();
        var found = await db.RecipeNotes.AsNoTracking().Where(n => ids.Contains(n.RecipeId) && n.ChangesId == null).GroupBy(n => n.RecipeId)
            .Select(g => new { g.Key, Count = g.Count(), Latest = g.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).First() }).ToDictionaryAsync(g => g.Key.ToString(), ct);
        foreach (var recipe in recipes)
        {
            if (found.TryGetValue(recipe.Id, out var notes)) (recipe.LatestNote, recipe.NoteCount) = (ToContract(notes.Latest), notes.Count);
        }
    }

    public override async Task<ClearRecipeNoteResponse> ClearRecipeNote(ClearRecipeNoteRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var user = context.GetHttpContext().User;
        var me = await people.EnsureCallerAsync(user, ct);
        var id = ParseId(request.Id, "Note");
        var note = await db.RecipeNotes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id && n.ChangesId == null, ct) ?? throw RpcErrors.NotFound("Note");
        if (note.PersonId != me.Id && !user.May(MisePolicies.Recipes)) throw RpcErrors.PermissionDenied("Ask an adult to clear somebody else's note.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.RecipeNotes.Where(n => n.Id == id).ExecuteDeleteAsync(ct);
        // Gone means gone: a change that came from it no longer says so in its words.
        await db.Set<RecipeChangeEntity>().Where(c => c.NoteId == id).ExecuteUpdateAsync(c => c.SetProperty(x => x.FromNote, "").SetProperty(x => x.NoteId, (Guid?)null), ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<SuggestRecipeChangesResponse> SuggestRecipeChanges(SuggestRecipeChangesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.RecipeId, "Recipe");
        if (!settings.Get(MiseSettings.SuggestChanges)) throw RpcErrors.FailedPrecondition("Changes from notes are turned off.");
        var (recipe, _) = await CookPlanSource.LoadAsync(db, id, ct) ?? throw RpcErrors.NotFound("Recipe");
        var notes = await OpenAsync(id, ct);
        if (notes.Count == 0) throw RpcErrors.FailedPrecondition("There are no notes to go by.");
        var state = await models.StateAsync(ImproveUse.Id, ct);
        if (state.Why is { } whyNot) throw RpcErrors.FailedPrecondition(CookHelpWords.Of(whyNot));

        // From here it's kept whether or not they're still there: it may be sent and paid for already.
        var said = await models.AskAsync<ImproveSaid>(ImproveUse.Id, new(ImproveUse.Rules, ImproveUse.Text(recipe, notes), await names.AllAsync(ct), Longest), CancellationToken.None);
        if (said.Value is not { } value) throw RpcErrors.FailedPrecondition(CookHelpWords.Of(said.Why ?? NoAnswer.NotAnswering));
        var changes = ImproveUse.Read(value, recipe, notes);
        if (changes.Count == 0) throw RpcErrors.FailedPrecondition("Lumen found nothing in the notes to change. You can change the recipe yourself.");

        var made = new RecipeChangesEntity { Id = Guid.CreateVersion7(), RecipeId = id, Source = RecipeChangesEntity.FromLumen, SentTo = Cut(said.SentTo ?? state.SentTo ?? ""), CreatedAt = clock.GetUtcNow(), Changes = [.. changes] };
        await using (var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None))
        {
            if (!await db.HoldRecipeAsync(id, CancellationToken.None)) throw RpcErrors.NotFound("Recipe");
            // A note cleared while it was being read isn't quoted.
            var there = await db.RecipeNotes.Where(n => n.RecipeId == id && n.ChangesId == null).Select(n => n.Id).ToListAsync(CancellationToken.None);
            foreach (var change in changes.Where(c => c.NoteId is { } note && !there.Contains(note))) (change.NoteId, change.FromNote) = (null, "");
            await db.RecipeChanges.Where(c => c.RecipeId == id && c.Source == RecipeChangesEntity.FromLumen && c.State == RecipeChangesEntity.Waiting).ExecuteDeleteAsync(CancellationToken.None);
            db.RecipeChanges.Add(made);
            await db.SaveChangesAsync(CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
        }

        return new() { Changes = ToContract(made, recipe) };
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<GetRecipeChangesResponse> GetRecipeChanges(GetRecipeChangesRequest request, ServerCallContext context)
    {
        var changes = await FindAsync(request.Id, tracking: false, context.CancellationToken);
        var (recipe, _) = await CookPlanSource.LoadAsync(db, changes.RecipeId, context.CancellationToken) ?? throw RpcErrors.NotFound("Recipe");
        return new() { Changes = ToContract(changes, recipe) };
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<ApplyRecipeChangesResponse> ApplyRecipeChanges(ApplyRecipeChangesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var me = await people.EnsureCallerAsync(context.GetHttpContext().User, ct);
        return new()
        {
            Changes = await ChangeAsync(request.Id, RecipeChangesEntity.Waiting, "Those changes have been dealt with already.", async (changes, recipe) =>
            {
                var chosen = changes.Changes.Where(c => request.Numbers.Contains(c.Number)).ToList();
                if (chosen.Count == 0) throw RpcErrors.Invalid("numbers", "Tick what to change.");
                var (changed, left) = RecipeChanging.Make(recipe, chosen);
                if (left.Count == chosen.Count) throw RpcErrors.FailedPrecondition("The recipe has been edited since, so nothing was changed.");
                foreach (var change in chosen) change.Made = !left.Contains(change.Number);
                (changes.State, changes.MadeAt, changes.MadeBy) = (RecipeChangesEntity.Made, clock.GetUtcNow(), me.Id);
                var used = chosen.Where(c => c is { Made: true, NoteId: not null }).Select(c => c.NoteId!.Value).ToList();
                foreach (var note in await db.RecipeNotes.Where(n => used.Contains(n.Id) && n.ChangesId == null).ToListAsync(ct)) note.ChangesId = changes.Id;
                return changed;
            }, ct),
        };
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<DropRecipeChangesResponse> DropRecipeChanges(DropRecipeChangesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.Id, "Changes");
        // What a cook said is remembered, so the same isn't offered after the next one.
        if (await db.RecipeChanges.Where(c => c.Id == id && c.State == RecipeChangesEntity.Waiting && c.Source == RecipeChangesEntity.FromCook).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, RecipeChangesEntity.Dropped), ct)
            + await db.RecipeChanges.Where(c => c.Id == id && c.State == RecipeChangesEntity.Waiting).ExecuteDeleteAsync(ct) == 0) throw RpcErrors.NotFound("Changes");
        return new();
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<PutBackRecipeChangesResponse> PutBackRecipeChanges(PutBackRecipeChangesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        return new()
        {
            Changes = await ChangeAsync(request.Id, RecipeChangesEntity.Made, "Those changes aren't in the recipe.", async (changes, recipe) =>
            {
                var made = changes.Changes.Where(c => c.Made).ToList();
                var (changed, left) = RecipeChanging.Make(recipe, made, back: true);
                if (left.Count == made.Count) throw RpcErrors.FailedPrecondition("The recipe has been edited since, so nothing was put back.");
                changes.State = RecipeChangesEntity.PutBack;
                // Those that stay as they were changed still say so.
                foreach (var change in made) change.Made = left.Contains(change.Number);
                foreach (var note in await db.RecipeNotes.Where(n => n.ChangesId == changes.Id).ToListAsync(ct)) note.ChangesId = null;
                return changed;
            }, ct),
        };
    }

    /// <summary>One change to a recipe and to what's known of it, under the recipe's lock.</summary>
    private async Task<RecipeChanges> ChangeAsync(string id, short from, string otherwise, Func<RecipeChangesEntity, Recipe, Task<Recipe>> change, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var recipeId = (await FindAsync(id, tracking: false, ct)).RecipeId;
        await db.HoldRecipeAsync(recipeId, ct);
        // Again, now that nobody else can be at it.
        var changes = await FindAsync(id, tracking: true, ct);
        if (changes.State != from) throw RpcErrors.FailedPrecondition(otherwise);
        var entity = await db.Recipes.Include(r => r.Ingredients).Include(r => r.Steps).Include(r => r.Photos).AsSplitQuery().FirstAsync(r => r.Id == recipeId, ct);
        var changed = await change(changes, entity.ToContract());
        await RecipeSaving.ReplaceAsync(db, entity, changed, clock.GetUtcNow(), ct);
        await transaction.CommitAsync(ct);
        return ToContract(changes, entity.ToContract());
    }

    private async Task<RecipeChangesEntity> FindAsync(string id, bool tracking, CancellationToken ct)
    {
        var key = ParseId(id, "Changes");
        return await (tracking ? db.RecipeChanges : db.RecipeChanges.AsNoTracking()).Include(c => c.Changes).FirstOrDefaultAsync(c => c.Id == key && c.State != RecipeChangesEntity.Dropped, ct) ?? throw RpcErrors.NotFound("Changes");
    }

    private Task<List<RecipeNoteEntity>> OpenAsync(Guid recipe, CancellationToken ct) =>
        db.RecipeNotes.AsNoTracking().Where(n => n.RecipeId == recipe && n.ChangesId == null).OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).ToListAsync(ct);

    /// <summary>
    /// What a cook that's being finished says for certain about its recipes, suggested and not saved yet. An older suggestion for the same line goes, and one somebody has said no to isn't made again.
    /// </summary>
    internal static async Task OfferAsync(MiseDbContext db, CookSessionEntity session, CookPlan plan, DateTimeOffset now, CancellationToken ct)
    {
        var timers = await db.CookSessionTimers.AsNoTracking().Where(t => t.SessionId == session.Id && t.StepNumber != null).ToListAsync(ct);
        foreach (var id in plan.Steps.Select(s => s.RecipeId).Append(session.RecipeId.ToString()).Where(r => r.Length > 0).Distinct().Select(Guid.Parse))
        {
            // Edited while it was cooked: what's timed may not be the step that's there now.
            if (await db.Recipes.Where(r => r.Id == id).Select(r => (DateTimeOffset?)r.UpdatedAt).FirstOrDefaultAsync(ct) is not { } edited || edited > session.CreatedAt) continue;
            if (await CookPlanSource.LoadAsync(db, id, ct) is not { } source) continue;
            var main = id == session.RecipeId;
            var before = main ? await db.CookSessions.AsNoTracking().Where(s => s.RecipeId == id && s.Id != session.Id && s.State == CookSessionEntity.Finished).OrderByDescending(s => s.FinishedAt).Select(s => new { s.Picks }).FirstOrDefaultAsync(ct) : null;
            var kept = main && session.Picks is not null ? await FavouriteMade.PicksAsync(db, id, source.Recipe.Ingredients, ct) : [];
            var offers = CookOffers.Of(source.Recipe, session, plan, timers, (before?.Picks, before is not null), (session.RecipeServings ?? session.Servings) + session.ExtraToFreeze + session.LaterServings, main, kept).ToList();
            if (offers.Count == 0) continue;

            await db.HoldRecipeAsync(id, ct);
            var earlier = await db.RecipeChanges.Include(c => c.Changes).Where(c => c.RecipeId == id && c.Source == RecipeChangesEntity.FromCook && (c.State == RecipeChangesEntity.Waiting || c.State == RecipeChangesEntity.Dropped)).ToListAsync(ct);
            foreach (var offer in offers)
            {
                if (earlier.Exists(e => e.State == RecipeChangesEntity.Dropped && e.Changes.Exists(c => Same(c, offer)))) continue;
                db.RecipeChanges.RemoveRange(earlier.Where(e => e.State == RecipeChangesEntity.Waiting && e.Changes.Exists(c => c.Kind == offer.Kind && c.Line == offer.Line && c.PickGroup == offer.PickGroup)));
                offer.Number = 1;
                db.RecipeChanges.Add(new() { Id = Guid.CreateVersion7(), RecipeId = id, Source = RecipeChangesEntity.FromCook, CreatedAt = now, Changes = [offer] });
            }
        }
    }

    private static bool Same(RecipeChangeEntity a, RecipeChangeEntity b) => a.Kind == b.Kind && a.PickGroup == b.PickGroup && a.Before == b.Before && a.After == b.After && a.BeforeMinutes == b.BeforeMinutes && a.AfterMinutes == b.AfterMinutes;

    private static RecipeNote ToContract(RecipeNoteEntity n) => new()
    {
        Id = n.Id.ToString(), RecipeId = n.RecipeId.ToString(), Text = n.Text, PersonId = n.PersonId?.ToString() ?? "", CreateTime = Timestamp.FromDateTimeOffset(n.CreatedAt), CookSessionId = n.SessionId?.ToString() ?? "",
    };

    private static RecipeChanges ToContract(RecipeChangesEntity c, Recipe recipe)
    {
        var all = c.Changes.OrderBy(x => x.Number).ToList();
        var its = new RecipeChanges
        {
            Id = c.Id.ToString(), RecipeId = recipe.Id, RecipeTitle = recipe.Title, Source = (RecipeChangesSource)c.Source, State = (RecipeChangesState)c.State, SentTo = c.SentTo, CreateTime = Timestamp.FromDateTimeOffset(c.CreatedAt),
            MakeTime = c.MadeAt is { } at ? Timestamp.FromDateTimeOffset(at) : null, MadeByPersonId = c.MadeBy?.ToString() ?? "",
        };
        if (c.Source == RecipeChangesEntity.FromCook && all.Count > 0) (its.Says, its.Yes) = CookOffers.Words(all[0], recipe.Servings);
        its.Changes.AddRange(all.Select(x => new RecipeChange
        {
            Number = x.Number, Kind = (RecipeChangeKind)x.Kind, Line = x.Line, PickGroup = x.PickGroup, Before = x.Before, After = x.After, BeforeMinutes = x.BeforeMinutes, AfterMinutes = x.AfterMinutes, FromNote = x.FromNote, Made = x.Made,
            Left = c.State switch { RecipeChangesEntity.Waiting => !RecipeChanging.Can(recipe, x), RecipeChangesEntity.Made => x.Made && !RecipeChanging.Can(recipe, x, back: true), _ => x.Made },
        }));
        return its;
    }

    private static string Cut(string text) => text.Length > 200 ? text[..200] : text;

    private static Guid ParseId(string id, string what) => Guid.TryParse(id, out var g) ? g : throw RpcErrors.NotFound(what);
}
