using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Assistants;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Lumen;

/// <summary>Conversations with Lumen, each its owner's alone. No tool names these methods, so no assistant can call them.</summary>
[Authorize(Policy = Policies.Member)]
internal sealed class LumenGrpcService(HomeDbContext db, PersonDirectory people, LumenParts parts, ModelChoices choices, LumenCalls calls, Answers answers, ToolSet tools, AssistantStore record, IReadOnlyList<IModule> catalogue, LumenSubjects subjects, Notifications.Notifier notifier, ISettings settings, Models.IModelCount count, IZones zones, TimeProvider clock, IEnumerable<ModelContextProtocol.Server.McpServerTool> offered, IHttpContextAccessor accessor) : LumenService.LumenServiceBase
{
    public override async Task<GetLumenResponse> GetLumen(GetLumenRequest request, ServerCallContext context)
    {
        var (me, ct) = (await MeAsync(context), context.CancellationToken);
        var day = await TodayAsync(context);
        var use = await db.LumenUse.AsNoTracking().FirstOrDefaultAsync(u => u.PersonId == me && u.Day == day, ct);
        var user = context.GetHttpContext().User;
        var able = await parts.WithRightsAsync(user, ct);
        var from = request.ConversationId.Length > 0 ? (await TheirsAsync(request.ConversationId, me, ct)).Part : await BegunInAsync(user, request.Part, ct);
        var sentTo = choices.ForTalk(from).Model?.SentTo;
        var here = await parts.HereAsync(user, request.ConversationId.Length > 0 ? from ?? "" : request.Part, ct);
        return new()
        {
            Here = here is not var (its, state, to) ? null : new() { Id = its.Id, Name = its.Name, State = state, SentTo = to, Note = Of(its.Id)?.Note is { } note ? HouseSettings.WithEmergency(note, settings) : "" },
            LeftOut = { sentTo is null ? [] : (await parts.LeftOutAsync(user, sentTo, ct)).Select(p => new LumenLeftOut { Id = p.Part.Id, Name = p.Part.Name, SentTo = { p.Only } }) },
            Parts = { (sentTo is null ? [] : await parts.ForAsync(user, sentTo, ct)).Select(p => ToContract(p, able)) },
            SentTo = sentTo ?? "", AnswersToday = use?.Answers ?? 0, AnswersADay = ADay, TokensSent = use?.TokensSent ?? 0, TokensWritten = use?.TokensWritten ?? 0,
        };
    }

    public override async Task<GetLumenSubjectResponse> GetLumenSubject(GetLumenSubjectRequest request, ServerCallContext context)
    {
        var (me, ct, http) = (await MeAsync(context), context.CancellationToken, context.GetHttpContext());
        if (request.About.Length is 0 or > LumenSubjects.LongestCode) throw RpcErrors.Invalid("about", "Say what it's about.");
        if (await parts.HereAsync(http.User, request.Part, ct) is not var (part, state, to) || state is not (LumenHereState.On or LumenHereState.Off) || Of(part.Id) is not { } its) throw RpcErrors.NotFound("Subject");
        var seen = await its.SeenAsync(http.RequestServices, request.About, ct) ?? throw RpcErrors.NotFound("Subject");
        return new() { Subject = subjects.Show(me, part.Id, to, seen) };
    }

    private LumenPart ToContract(ModuleInfo part, System.Security.Claims.ClaimsPrincipal user)
    {
        var starters = Of(part.Id)!.Starters(accessor.HttpContext!.RequestServices, user);
        return new() { Id = part.Id, Name = part.Name, Questions = { starters.Where(s => !s.Fills).Select(s => s.Text) }, Starters = { starters.Where(s => s.Fills).Select(s => new Contracts.Home.V1.LumenStarter { Text = s.Text, About = s.About }) } };
    }

    private ILumen? Of(string part) => catalogue.FirstOrDefault(m => m.Info.Id == part) as ILumen;

    public override async Task<ListLumenConversationsResponse> ListLumenConversations(ListLumenConversationsRequest request, ServerCallContext context)
    {
        var me = await MeAsync(context);
        if (request.PageSize is < 0 or > 100) throw RpcErrors.Invalid("page_size", "Ask for 1 to 100.");
        var from = request.PageToken.Length == 0 ? 0 : int.TryParse(request.PageToken, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw RpcErrors.Invalid("page_token", "That isn't from a page before.");
        var most = request.PageSize == 0 ? 30 : request.PageSize;
        var all = await db.LumenConversations.AsNoTracking().Where(c => c.PersonId == me).OrderByDescending(c => c.AskedAt).ThenBy(c => c.Id).Skip(from).Take(most + 1).ToListAsync(context.CancellationToken);
        return new()
        {
            Conversations = { all.Take(most).Select(c => new LumenConversationSummary { Id = c.Id.ToString(), Title = c.Title, AskedAt = c.AskedAt.ToTimestamp() }) },
            NextPageToken = all.Count > most ? (from + most).ToString(CultureInfo.InvariantCulture) : "",
        };
    }

    public override async Task<GetLumenConversationResponse> GetLumenConversation(GetLumenConversationRequest request, ServerCallContext context)
    {
        var talk = await TheirsAsync(request.Id, await MeAsync(context), context.CancellationToken);
        // Before the messages: one that ends in between is then among them.
        var live = await answers.OfAsync(talk.Id, context.CancellationToken);
        var messages = await db.LumenMessages.AsNoTracking().Where(m => m.ConversationId == talk.Id).OrderBy(m => m.Id).ToListAsync(context.CancellationToken);
        var ids = messages.Select(m => m.Id).ToList();
        var drafts = (await db.LumenDrafts.AsNoTracking().Where(d => ids.Contains(d.MessageId)).OrderBy(d => d.Place).ThenBy(d => d.RunsOutAt).ToListAsync(context.CancellationToken)).ToLookup(d => d.MessageId);
        var conversation = new LumenConversation
        {
            Id = talk.Id.ToString(), Title = talk.Title,
            Messages =
            {
                messages.Select(m => new LumenMessage { Id = m.Id.ToString(CultureInfo.InvariantCulture), Question = m.Question, Text = m.Text, At = m.At.ToTimestamp(), CutShort = m.CutShort, About = m.About ?? "", Seen = m.Seen ?? "", LookedAt = { m.LookedAt }, Drafts = { drafts[m.Id].Select(ToContract) } }),
            },
            State = messages.LastOrDefault() is not { Question: true } ? LumenState.Answered : live is null ? LumenState.Unfinished : LumenState.Answering,
        };
        conversation.LeftBehind = choices.ForTalk(talk.Part).Model is { } now && messages.Any(m => Outgoing.WentElsewhere(m.Kept, now.SentTo));
        if (conversation.State == LumenState.Answering)
        {
            conversation.SoFar = live!.Text;
            conversation.LookedAt.Add(live.LookedAt);
        }
        else if (conversation.State == LumenState.Unfinished) (conversation.Problem, conversation.AskAfresh) = (messages[^1].Problem ?? "", Afresh(messages[^1]));

        return new() { Conversation = conversation };
    }

    public override async Task<AskLumenResponse> AskLumen(AskLumenRequest request, ServerCallContext context)
    {
        var (me, ct, user) = (await MeAsync(context), context.CancellationToken, context.GetHttpContext().User);
        var text = LumenText.Clean(request.Text).Trim();
        if (!request.Again && text.Length == 0) throw RpcErrors.Invalid("text", "Ask something.");
        if (settings.Get(ServerSettings.LumenQuestion) is var longest && text.Length > longest) throw RpcErrors.Invalid("text", $"Keep it to {longest} characters.");
        if (request.Again && request.ConversationId.Length == 0) throw RpcErrors.Invalid("conversation_id", "Say which conversation.");
        LumenSubjects.Sealed? about = null;
        if (request.About.Length > 0)
        {
            if (request.Again || request.ConversationId.Length > 0) throw RpcErrors.Invalid("about", "Records go with the first question of a conversation.");
            about = subjects.Open(me, request.About) ?? throw RpcErrors.FailedPrecondition(LumenSays.Older);
        }

        var talk = request.ConversationId.Length > 0 ? await TheirsAsync(request.ConversationId, me, ct)
            : new LumenConversationEntity { Id = Guid.CreateVersion7(), PersonId = me, Title = Title(text), Part = await BegunInAsync(user, about?.Part ?? request.Part, ct) };
        if ((await parts.ForAsync(user, null, ct)).Count == 0) throw RpcErrors.FailedPrecondition(LumenSays.Off);
        if (choices.ForTalk(talk.Part).Model is not { } to) throw RpcErrors.FailedPrecondition(LumenSays.NoModel);
        var open = await parts.ForAsync(user, to.SentTo, ct);
        if (open.Count == 0) throw RpcErrors.FailedPrecondition(LumenSays.Off);
        // A part's records go only from that part, and to who the person was told: never by Home's model because the part has been turned off meanwhile.
        if (about is not null && (talk.Part != about.Part || to.SentTo != about.SentTo || open.All(p => p.Id != about.Part))) throw RpcErrors.FailedPrecondition(LumenSays.Older);
        if (!await answers.TakeAsync(talk.Id, me, PeopleRules.Read(user)?.Subject)) throw RpcErrors.FailedPrecondition(LumenSays.Busy);
        var started = false;
        try
        {
            var question = request.Again ? await db.LumenMessages.Where(m => m.ConversationId == talk.Id).OrderByDescending(m => m.Id).FirstOrDefaultAsync(ct) : null;
            if (request.Again && question is not { Question: true }) throw RpcErrors.FailedPrecondition(LumenSays.Answered);
            if (question is not null && Afresh(question)) throw RpcErrors.FailedPrecondition(LumenSays.Afresh);
            var (day, now) = (await TodayAsync(context), clock.GetUtcNow());
            if (!await Models.ModelDesk.IsLeftAsync(count, settings, day, ct)) throw RpcErrors.FailedPrecondition(LumenSays.HomeEnough);
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // Counted as it's asked, only while there's one left, so several at once can't all be the last.
                var most = ADay;
                await db.InsertMissingAsync(new LumenUseEntity { PersonId = me, Day = day }, ct);
                if (await db.LumenUse.Where(u => u.PersonId == me && u.Day == day && u.Answers < most).ExecuteUpdateAsync(u => u.SetProperty(x => x.Answers, x => x.Answers + 1), ct) == 0)
                {
                    throw RpcErrors.FailedPrecondition(LumenSays.Enough(most));
                }

                if (request.ConversationId.Length == 0) db.LumenConversations.Add(talk);
                else db.LumenConversations.Attach(talk);
                talk.AskedAt = now;
                if (question is null) db.LumenMessages.Add(question = new() { ConversationId = talk.Id, Question = true, Text = text, About = about?.Label, Seen = about?.Text, Kept = [Outgoing.ToOf(to.SentTo), .. open.Select(p => p.Id)], At = now });
                else question.Problem = null;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            if (request.ConversationId.Length > 0) await notifier.WithdrawAsync(ModuleSet.Home, UnfinishedAnswers.About(talk.Id), ct: CancellationToken.None);
            answers.Start(new(talk, question.Id, me, day, user, (await AccessTokenHandler.TokenAsync(context.GetHttpContext()))!));
            started = true;
            return new() { ConversationId = talk.Id.ToString() };
        }
        finally
        {
            if (!started) await answers.ReleaseAsync(talk.Id);
        }
    }

    public override async Task<DeleteLumenConversationResponse> DeleteLumenConversation(DeleteLumenConversationRequest request, ServerCallContext context)
    {
        var talk = await TheirsAsync(request.Id, await MeAsync(context), context.CancellationToken);
        await answers.StopAsync(talk.Id, context.CancellationToken);
        await db.LumenConversations.Where(c => c.Id == talk.Id).ExecuteDeleteAsync(context.CancellationToken);
        await notifier.WithdrawAsync(ModuleSet.Home, UnfinishedAnswers.About(talk.Id), ct: CancellationToken.None);
        return new();
    }

    public override async Task<AnswerLumenDraftResponse> AnswerLumenDraft(AnswerLumenDraftRequest request, ServerCallContext context)
    {
        var (me, ct) = (await MeAsync(context), context.CancellationToken);
        if (!Guid.TryParse(request.Id, out var id)) throw RpcErrors.NotFound("Draft");
        var mine = db.LumenDrafts.Where(d => d.Id == id && db.LumenMessages.Any(m => m.Id == d.MessageId && db.LumenConversations.Any(c => c.Id == m.ConversationId && c.PersonId == me)));
        var draft = await mine.AsNoTracking().FirstOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Draft");
        if (draft.State != LumenDraftEntity.Waiting) return new() { Draft = await AnswerAsync() };
        if (request.Changes.Count > 0 && draft.RunsOutAt > clock.GetUtcNow()) await ChangeAsync();
        else if (!request.Yes) await EndAsync(LumenDraftEntity.Waiting, LumenDraftEntity.PutAside, null);
        else if (draft.RunsOutAt <= clock.GetUtcNow()) await EndAsync(LumenDraftEntity.Waiting, LumenDraftEntity.OutOfDate, null);
        else await DoAsync();
        return new() { Draft = await AnswerAsync() };

        // The second of two presses is told what came of the first.
        async Task<LumenDraftEntity> SettledAsync()
        {
            for (var i = 0; ; i++)
            {
                if (await mine.AsNoTracking().FirstOrDefaultAsync(ct) is not { } now) throw RpcErrors.NotFound("Draft");
                if (now.State != LumenDraftEntity.Running || i == 20) return now;
                await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
            }
        }

        async Task DoAsync()
        {
            // Everything that could stop it comes before it's taken.
            if (await calls.FindAsync(draft.Tool, ct) is not var (facts, tool)) throw RpcErrors.FailedPrecondition(LumenSays.PartOff);
            var arguments = JsonNode.Parse(draft.Arguments!)!.AsObject();
            var (says, reached) = await calls.NowAsync(me, facts, tool, arguments, JsonSerializer.Deserialize<List<Lookup>>(draft.Lookups ?? "[]")!, ct);
            if (!reached) throw RpcErrors.FailedPrecondition(LumenSays.CantCheck);
            if (says != draft.Says)
            {
                // They'd be saying yes to something else: a thing renamed since, a list that has grown.
                await ReplaceAsync(says, draft.Arguments);
                return;
            }

            // Pressed twice, one of them gets it.
            if (await mine.Where(d => d.State == LumenDraftEntity.Waiting).ExecuteUpdateAsync(d => d.SetProperty(x => x.State, LumenDraftEntity.Running), ct) == 0) return;
            // From here it isn't theirs to stop by going away: it's done, and what came of it is kept.
            var (worked, said, _) = await calls.RunAsync(me, facts, tool, arguments, CancellationToken.None);
            await EndAsync(LumenDraftEntity.Running, worked ? LumenDraftEntity.Done : LumenDraftEntity.Failed, worked ? null : said.Length > 300 ? LumenText.Cut(LumenText.Clean(said), 299) + "…" : LumenText.Clean(said));
        }

        // Their own words in it. It's put into words and checked as it was when it was suggested, and waits for a yes of its own.
        async Task ChangeAsync()
        {
            if (await calls.FindAsync(draft.Tool, ct) is not var (facts, tool)) throw RpcErrors.FailedPrecondition(LumenSays.PartOff);
            var arguments = JsonNode.Parse(draft.Arguments!)!.AsObject();
            foreach (var field in DraftFields.Of(tool.ProtocolTool, facts, arguments))
            {
                if (!request.Changes.TryGetValue(field.Id, out var value)) continue;
                value = LumenText.Clean(value).Trim();
                if (value.Length > DraftFields.Longest || (field.Choices.Count > 0 && value.Length > 0 && !field.Choices.Contains(value))) throw RpcErrors.Invalid("changes", $"{field.Label} can't be that.");
                if (value == field.Value) continue;
                if (value.Length == 0) arguments.Remove(field.Id); else arguments[field.Id] = value;
            }

            var changed = facts.Filled(tool.ProtocolTool, arguments, clock.GetUtcNow(), await zones.OfAsync(context.GetHttpContext().User, ct), ownId: false);
            var (says, reached) = await calls.NowAsync(me, facts, tool, changed, JsonSerializer.Deserialize<List<Lookup>>(draft.Lookups ?? "[]")!, ct);
            if (!reached) throw RpcErrors.FailedPrecondition(LumenSays.CantCheck);
            if (says == draft.Says) return;
            await ReplaceAsync(says, changed.ToJsonString());
        }

        // What it would do now is a draft of its own, so a second press of this one can't be a yes to it.
        async Task ReplaceAsync(string? says, string? arguments)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            Guid? instead = says is null ? null : Guid.CreateVersion7();
            if (await mine.Where(d => d.State == LumenDraftEntity.Waiting).ExecuteUpdateAsync(d => d.SetProperty(x => x.State, LumenDraftEntity.OutOfDate).SetProperty(x => x.Instead, instead)
                .SetProperty(x => x.Arguments, (string?)null).SetProperty(x => x.Lookups, (string?)null), ct) == 0) return;
            if (instead is { } key)
            {
                db.LumenDrafts.Add(new() { Id = key, MessageId = draft.MessageId, Place = draft.Place, Part = draft.Part, Tool = draft.Tool, Arguments = arguments, Lookups = draft.Lookups, Says = says!, RunsOutAt = clock.GetUtcNow() + settings.Get(LumenSettings.DraftLife) });
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        // The draft as it is now, with what took its place.
        async Task<LumenDraft> AnswerAsync()
        {
            var now = await SettledAsync();
            var answer = ToContract(now);
            if (now.Instead is { } next && await db.LumenDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == next, ct) is { } it) answer.Instead = ToContract(it);
            return answer;
        }

        Task EndAsync(short from, short state, string? problem) => mine.Where(d => d.State == from)
            .ExecuteUpdateAsync(d => d.SetProperty(x => x.State, state).SetProperty(x => x.Problem, problem).SetProperty(x => x.Arguments, (string?)null).SetProperty(x => x.Lookups, (string?)null), CancellationToken.None);
    }

    /// <summary>Nobody knows what was kept back when it was written, so a name could go with it that nothing would take out now.</summary>
    private static bool Afresh(LumenMessageEntity question) => question.Kept.Length == 0 || question.Kept.Any(k => !k.Contains(':', StringComparison.Ordinal));

    /// <summary>The part, when its own chat would answer there. Otherwise it's asked from Home, by the home's model.</summary>
    private async Task<string?> BegunInAsync(System.Security.Claims.ClaimsPrincipal user, string part, CancellationToken ct) =>
        part.Length > 0 && choices.ForTalk(part).Model is { } its && (await parts.ForAsync(user, its.SentTo, ct)).Any(p => p.Id == part) ? part : null;

    private int ADay => settings.Get(LumenSettings.Daily);

    private LumenDraft ToContract(LumenDraftEntity d) => new()
    {
        Id = d.Id.ToString(), PartName = record.PartName(d.Part), Title = tools.Find(d.Tool)?.Title ?? d.Tool, Says = d.Says, Problem = d.Problem ?? "", Fields = { Fields(d) },
        State = d.State switch
        {
            LumenDraftEntity.Waiting => d.RunsOutAt > clock.GetUtcNow() ? LumenDraftState.Waiting : LumenDraftState.OutOfDate,
            LumenDraftEntity.Running => LumenDraftState.Unsure,
            _ => (LumenDraftState)d.State,
        },
    };

    private IReadOnlyList<LumenDraftField> Fields(LumenDraftEntity d) =>
        d.State == LumenDraftEntity.Waiting && d.Arguments is { } arguments && tools.Find(d.Tool) is { } facts && offered.FirstOrDefault(t => t.ProtocolTool.Name == d.Tool) is { } tool ? DraftFields.Of(tool.ProtocolTool, facts, JsonNode.Parse(arguments)!.AsObject()) : [];

    /// <summary>Someone else's is as good as not there.</summary>
    private async Task<LumenConversationEntity> TheirsAsync(string id, Guid me, CancellationToken ct) =>
        Guid.TryParse(id, out var key) && await db.LumenConversations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == key && c.PersonId == me, ct) is { } talk ? talk : throw RpcErrors.NotFound("Conversation");

    private async Task<Guid> MeAsync(ServerCallContext context)
    {
        if (!parts.On) throw RpcErrors.NotFound("Lumen");
        var signIn = PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.FailedPrecondition("This sign-in doesn't say who it is.");
        return (await people.EnsureAsync(signIn, context.CancellationToken)).Id;
    }

    private async Task<DateOnly> TodayAsync(ServerCallContext context) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), await zones.OfAsync(context.GetHttpContext().User, context.CancellationToken)).DateTime);

    private static string Title(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= 80 ? line : LumenText.Cut(line, 79).TrimEnd() + "…";
    }
}
