using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Chat;
using Feeding.Module.Auth;
using Feeding.Services;
using Feeding.Services.Lumen;
using Feeding.Services.Lumen.Proposals;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ConversationSummary = Feeding.Contracts.V1.ConversationSummary;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NoFeature("It has settings of its own.")]
internal sealed class LumenGrpcService(
    IDbContextFactory<FeedingContext> contexts, ChatService chat, LumenProposalService proposals, Answers answers, LumenSettings settings, ZonedSession session, IRealTimeService changes, TimeProvider clock, IFeatures features, FoodBook foods)
    : LumenService.LumenServiceBase
{
    private const int Page = 50;
    private const string What = "Conversation";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public override Task<GetLumenResponse> GetLumen(GetLumenRequest request, ServerCallContext context)
    {
        var answer = new GetLumenResponse { On = settings.On, Why = settings.Off ?? "" };
        if (settings.On)
        {
            answer.Starters.Add(["Summarise the last 24 hours", "Any patterns worth noting?", "How has sleep been?"]);
            if (settings.Food) answer.Starters.Add("What new foods could we try?");
            if (settings.Events) answer.Starters.Add("Log a milestone or a first: ");
        }

        return Task.FromResult(answer);
    }

    public override async Task<GetLumenPreviewResponse> GetLumenPreview(GetLumenPreviewRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        Zone(request.TimeZone, problems);
        var about = About(request.Subject, problems);
        var chart = request.Subject?.Chart ?? "";
        problems.Unless(chart.Length == 0 || Switches.Charts.ContainsKey(chart), "subject.chart", "Choose from the charts there are.");
        problems.ThrowIfAny();
        var (ct, used) = (context.CancellationToken, features.Here());
        // What's turned off is left out, and it's said that it is: nothing of a kind isn't the same as not being told.
        bool Has(string feature) => used[feature] && (chart.Length == 0 || Switches.OfChart(chart) == feature);
        var kinds = new LumenKinds(Has(Switches.Feeds), Has(Switches.Nappies), Has(Switches.Sleep), Has(Switches.Medicines), used[Switches.VitaminD] && Has(Switches.Feeds), Has(Switches.Measurements), Has(Switches.Solids), Has(Switches.Events));
        var seen = await chat.BuildContextAsync(about.SourceKind, about.RangeKey, ct, kinds);
        string[] off = [.. used.Off(chart.Length > 0 ? [Switches.OfChart(chart)] : [Switches.Feeds, Switches.Nappies, Switches.Sleep, Switches.Medicines, Switches.VitaminD, Switches.Measurements, Switches.Solids, Switches.Events]).Select(Switches.TitleOf)];
        return new()
        {
            Notes =
            {
                off.Length == 0 ? [] : [$"Turned off, and so not here: {string.Join(", ", off)}."],
                kinds.Solids ? await ReactedAsync(ct) : [],
                chart == "nursery" ? ["The room's temperatures aren't in these records. Lumen can look them up."] : [],
            },
            Range = seen.Label, Lines = { seen.PreviewLines }, More = seen.More,
            Totals = { seen.Stats.Where(s => s.Value != 0).Select(s => new GetLumenPreviewResponse.Types.Total { Name = s.Key, Amount = s.Value }) },
        };
    }

    /// <summary>The foods nothing may suggest, however long ago the reaction was. Said with the records, so no answer from them can miss it. Some names to a line: one that was cut short would hide the rest.</summary>
    private async Task<IEnumerable<string>> ReactedAsync(CancellationToken ct)
    {
        var book = await foods.OpenAsync(DateOnly.FromDateTime(session.ConvertUtcToUserLocal(Now)), ct);
        var names = book.All.Where(f => book.Reacted.Contains(f.Id) && !f.IsDeleted).Select(f => f.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Chunk(8).Select(some => $"Never suggest, after a reaction on record: {string.Join(", ", some)}.");
    }

    public override async Task<ListConversationsResponse> ListConversations(ListConversationsRequest request, ServerCallContext context)
    {
        var found = await chat.ListConversationsAsync(request.Query, Page + 1);
        return new()
        {
            More = found.Count > Page,
            Conversations = { found.Take(Page).Select(c => new ConversationSummary { Id = c.Id, Title = c.Title, Label = c.SourceLabel ?? "", Time = c.When.ToTimestamp(), Messages = c.MessageCount, Pinned = c.IsPinned }) },
        };
    }

    public override async Task<GetConversationResponse> GetConversation(GetConversationRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        Zone(request.TimeZone, problems);
        problems.ThrowIfAny();
        return new() { Conversation = await ReadAsync(request.Id, context.CancellationToken) };
    }

    [Authorize(Policy = FeedingPolicies.Lumen)]
    public override async Task<AskResponse> Ask(AskRequest request, ServerCallContext context)
    {
        if (settings.Off is { } why) throw Problems.NotNow(why);
        var (problems, text, ct) = (new Problems(), request.Text.Trim(), context.CancellationToken);
        Zone(request.TimeZone, problems);
        var about = About(request.Subject, problems);
        var clientId = problems.ClientId(request.ClientId);
        if (request.Again) problems.Unless(request.ConversationId != 0, "conversation_id", "Say which conversation.");
        else problems.Unless(text.Length > 0, "text", "Ask something.");
        problems.Unless(text.Length <= 4000, "text", "Use 4000 characters or fewer.");
        problems.ThrowIfAny();

        var conversation = request.ConversationId;
        if (await AskedAsync() is { } before) return new() { Conversation = await ReadAsync(before, ct) };
        if (conversation == 0)
        {
            var person = context.GetHttpContext().User;
            (about.CreatedByUserId, about.CreatedByName) = (person.FindFirstValue("sub") ?? person.FindFirstValue(ClaimTypes.NameIdentifier), Name(context));
            try
            {
                var question = await chat.AskAsync(about, text, clientId, ct);
                conversation = question.ConversationId;
                answers.Take(conversation);
                answers.Start(conversation, question.Id, session.Zone);
            }
            catch (DbUpdateException e) when (IsTaken(e))
            {
                conversation = await AskedAsync() ?? throw new InvalidOperationException("A client id was taken and then wasn't.", e);
            }

            return new() { Conversation = await ReadAsync(conversation, ct) };
        }

        if (!answers.Take(conversation))
        {
            // Two of the same at once: the other is being answered.
            if (await AskedAsync() is { } same) return new() { Conversation = await ReadAsync(same, ct) };
            throw Problems.NotNow("Lumen is still answering the last question.");
        }

        var started = false;
        try
        {
            var question = request.Again ? await UnansweredAsync(conversation, ct) ?? throw Problems.NotNow("There's nothing to ask again.")
                : (await chat.AskAsync(conversation, text, Name(context), clientId, ct))?.Id ?? throw Problems.NotFound(What);
            answers.Start(conversation, question, session.Zone);
            started = true;
        }
        catch (DbUpdateException e) when (IsTaken(e))
        {
            // Answered below, with what came of it the first time.
        }
        finally
        {
            if (!started) answers.Release(conversation);
        }

        return new() { Conversation = await ReadAsync(conversation, ct) };

        async Task<int?> AskedAsync()
        {
            if (clientId is null) return null;
            var whose = WhoseRecords.Baby;
            using var all = WhoseRecords.Everyone();
            await using var db = await contexts.CreateDbContextAsync(ct);
            var asked = await db.ChatMessages.IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => m.ClientId == clientId).Select(m => new { m.ConversationId, m.Conversation!.BabyId }).FirstOrDefaultAsync(ct);
            problems.Unless(asked is null || asked.BabyId == whose, "client_id", "That id was used for something else.");
            problems.ThrowIfAny();
            return asked?.ConversationId;
        }
    }

    [Authorize(Policy = FeedingPolicies.Lumen)]
    public override async Task<PinConversationResponse> PinConversation(PinConversationRequest request, ServerCallContext context)
    {
        await IsThereAsync(request.Id, context.CancellationToken);
        await chat.SetPinnedAsync(request.Id, request.Pinned);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Lumen)]
    public override async Task<DeleteConversationResponse> DeleteConversation(DeleteConversationRequest request, ServerCallContext context)
    {
        await IsThereAsync(request.Id, context.CancellationToken);
        await chat.SoftDeleteConversationAsync(request.Id);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Lumen)]
    public override async Task<RestoreConversationResponse> RestoreConversation(RestoreConversationRequest request, ServerCallContext context)
    {
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var there = await db.ChatConversations.IgnoreQueryFilters([FeedingContext.Deleted]).Where(c => c.Id == request.Id && c.BabyId == WhoseRecords.Baby)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, false).SetProperty(c => c.DeletedAt, (DateTime?)null), context.CancellationToken);
        if (there == 0) throw Problems.NotFound(What);
        await changes.NotifyDataChanged();
        return new();
    }

    /// <summary>Also what's made of one that was being saved when the server stopped.</summary>
    private const string NotFinished = "Saving this didn't finish. Look at what's there, and add what's missing yourself.";

    [Authorize(Policy = FeedingPolicies.Lumen)]
    public override async Task<ConfirmDraftResponse> ConfirmDraft(ConfirmDraftRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        Zone(request.TimeZone, problems);
        problems.ThrowIfAny();
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var message = await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.Id && !m.Conversation!.IsDeleted, context.CancellationToken);
        if (message is null || Draft.Read(message, session.Zone) is not { } draft) throw Problems.NotFound("Draft");
        if (!context.GetHttpContext().User.May(draft.Permission)) throw new RpcException(new(StatusCode.PermissionDenied, "This isn't yours to change."));
        if (message.DraftConfirmedAt is not null) return new() { Draft = ToContract(message, draft) };
        if (Draft.IsStale(message, Now)) throw Problems.NotNow("That draft is more than a day old. Ask again.");
        var chosen = request.Rows.ToHashSet();
        problems.Unless(chosen.Count > 0, "rows", "Choose at least one.");
        problems.Unless(chosen.All(r => r >= 0 && r < draft.Rows.Count), "rows", "Choose from the rows there are.");
        problems.ThrowIfAny();

        // Whoever writes this has it to record, once. From here nobody's leaving stops it.
        var (at, by) = (Now, Name(context));
        var ours = await db.ChatMessages.Where(m => m.Id == message.Id && m.Conversation!.BabyId == WhoseRecords.Baby && m.DraftConfirmedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.DraftConfirmedAt, at).SetProperty(m => m.DraftConfirmedBy, by), CancellationToken.None);
        if (ours == 1)
        {
            var outcome = NotFinished;
            try
            {
                outcome = (await draft.Commit(proposals, chosen.Contains)).Message;
            }
            finally
            {
                await db.ChatMessages.Where(m => m.Id == message.Id && m.Conversation!.BabyId == WhoseRecords.Baby).ExecuteUpdateAsync(s => s.SetProperty(m => m.DraftOutcome, outcome), CancellationToken.None);
                await changes.NotifyDataChanged();
            }
        }

        message = await db.ChatMessages.AsNoTracking().FirstAsync(m => m.Id == request.Id, CancellationToken.None);
        return new() { Draft = ToContract(message, draft) };
    }

    private async Task<Conversation> ReadAsync(int id, CancellationToken ct)
    {
        // Before the database: an answer is written there first and only then forgotten here.
        var answering = answers.Of(id);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ChatConversations.AsNoTracking().Include(c => c.Messages).FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw Problems.NotFound(What);
        var all = new Conversation();
        LumenDraft? draft = null;
        var open = false;
        foreach (var m in row.Messages.OrderBy(m => m.Id))
        {
            if (m.Role == ChatRole.User)
            {
                (draft, open) = (null, true);
                all.Messages.Add(new LumenMessage { Id = m.Id, Question = true, From = m.AuthorName is { Length: > 0 } name ? name : "Someone", Text = m.Content, Time = m.CreatedAt.ToTimestamp() });
            }
            else if (Draft.Read(m, session.Zone) is { } drafted) draft = ToContract(m, drafted);
            else if (m.Role == ChatRole.Assistant && m.Content.Length > 0)
            {
                all.Messages.Add(new LumenMessage { Id = m.Id, Text = m.Content, Html = LumenMarkdown.ToHtml(m.Content), Steps = { Steps(m) }, Time = m.CreatedAt.ToTimestamp(), Draft = draft });
                (draft, open) = (null, false);
            }
        }

        all.Summary = new() { Id = row.Id, Title = row.Title, Label = row.SourceLabel ?? "", Time = (row.UpdatedAt ?? row.CreatedAt).ToTimestamp(), Messages = all.Messages.Count, Pinned = row.IsPinned };
        if (!open) return all;
        if (answering is null) all.Unfinished = true;
        else
        {
            var (text, steps) = answering.SoFar;
            all.Answering = new() { Text = text, Html = LumenMarkdown.ToHtml(text), Steps = { steps } };
        }

        return all;
    }

    private LumenDraft ToContract(ChatMessage m, Draft draft) => new()
    {
        Id = m.Id, Title = draft.Title, Rows = { draft.Rows }, Notes = { draft.Notes }, Permission = draft.Permission, Stale = m.DraftConfirmedAt is null && Draft.IsStale(m, Now),
        ConfirmTime = m.DraftConfirmedAt?.ToTimestamp(), ConfirmedBy = m.DraftConfirmedBy ?? "", Outcome = m.DraftOutcome ?? (m.DraftConfirmedAt is not { } confirmed ? "" : Now - confirmed < TimeSpan.FromMinutes(1) ? "Being saved." : NotFinished),
    };

    private static IReadOnlyList<string> Steps(ChatMessage m)
    {
        try
        {
            return m.WorkingJson is null ? [] : JsonSerializer.Deserialize<List<string>>(m.WorkingJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The last question, if nothing came of it.</summary>
    private async Task<int?> UnansweredAsync(int conversation, CancellationToken ct)
    {
        await IsThereAsync(conversation, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var last = await db.ChatMessages.Where(m => m.ConversationId == conversation && (m.Role == ChatRole.User || (m.Role == ChatRole.Assistant && m.Content != "")))
            .OrderByDescending(m => m.Id).Select(m => new { m.Id, m.Role }).FirstOrDefaultAsync(ct);
        return last?.Role == ChatRole.User ? last.Id : null;
    }

    private async Task IsThereAsync(int id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.ChatConversations.AnyAsync(c => c.Id == id, ct)) throw Problems.NotFound(What);
    }

    private void Zone(string sent, Problems problems)
    {
        var zone = TimeZoneInfo.Utc;
        problems.Unless(sent.Length == 0 || LocalTimes.TryZone(sent, out zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        session.Zone = zone;
    }

    private static ChatConversation About(LumenSubject? subject, Problems problems)
    {
        subject ??= new();
        var label = string.Join(' ', subject.Label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        problems.Unless(label.Length <= 120, "subject.label", "Use 120 characters or fewer.");
        problems.Unless(Enum.IsDefined(subject.Range), "subject.range", "Choose from the ranges there are.");
        problems.Unless(subject.Day.Length == 0 || DateOnly.TryParseExact(subject.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _), "subject.day", "Send a date, such as 2026-12-27.");
        problems.Unless(subject.Until.Length == 0 || subject.Day.Length > 0 && DateOnly.TryParseExact(subject.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until)
            && DateOnly.TryParseExact(subject.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) && until >= from, "subject.until", "Send a date that isn't before the first.");
        var days = subject.Until.Length > 0 && subject.Until != subject.Day ? $"{subject.Day}..{subject.Until}" : subject.Day;
        return new()
        {
            SourceLabel = label.Length == 0 ? null : label,
            SourceKind = subject.Day.Length > 0 ? LumenSourceKind.TimelineDay : subject.Range == LumenRange.Today ? LumenSourceKind.Today : label.Length > 0 ? LumenSourceKind.Chart : LumenSourceKind.General,
            RangeKey = days.Length > 0 ? days : subject.Range switch { LumenRange.Week => "Last7Days", LumenRange.Month => "Last30Days", LumenRange.ThreeMonths => "Last90Days", LumenRange.All => "AllTime", LumenRange.Today => "Today", _ => "Last24h" },
        };
    }

    /// <summary>As Foyer names someone who's new.</summary>
    internal static string Name(ServerCallContext context)
    {
        var person = context.GetHttpContext().User;
        var name = (person.FindFirstValue("given_name") ?? person.FindFirstValue(ClaimTypes.GivenName) ?? person.FindFirstValue("name") ?? person.FindFirstValue("preferred_username") ?? "Someone").Trim().Split(' ')[0];
        return name.Length > 200 ? name[..200] : name;
    }

    private static bool IsTaken(DbUpdateException e) => e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
