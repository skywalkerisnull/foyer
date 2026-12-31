using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Feeding.Data;
using Feeding.Helpers;
using Feeding.Models.Chat;
using Feeding.Services.FeatureFlags;
using Feeding.Services.Lumen.Proposals;
using Feeding.Services.Lumen.Tools;
using Feeding.Services.Ui;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Feeding.Services.Lumen;

/// <summary>Lightweight history-card projection for the Lumen log.</summary>
public sealed record ConversationSummary(
    int Id, string Title, string? SourceLabel, LumenSourceKind SourceKind,
    string? RangeKey, DateTime When, int MessageCount, bool IsPinned);

/// <summary>Kind of streamed turn fragment.</summary>
public enum LumenChunkKind
{
    /// <summary>Append to the live answer area (the caregiver-facing reply).</summary>
    Delta,
    /// <summary>A discrete working entry — narration, a tool that was used, or the
    /// model's folded analysis — shown in the collapsible "Worked through…" area.</summary>
    Activity,
    /// <summary>A staged write proposal (ADR-0008) — the envelope JSON for an approval card.</summary>
    Proposal,
}

/// <summary>One streamed fragment of an assistant turn (see <see cref="LumenChunkKind"/>).</summary>
public sealed record LumenChunk(LumenChunkKind Kind, string Text);

/// <summary>
/// Orchestrates Lumen conversations (ADR-0001/0002/0003/0007): conversation CRUD,
/// the server-built system prompt + context seed, the read-only tool-calling loop,
/// streaming over the Blazor circuit, and persistence with token/tool records.
/// </summary>
public sealed class ChatService
{
    private static readonly JsonSerializerOptions Json = new();

    /// <summary>A direct (no-tool) reply longer than this is routed through the
    /// bottom-line compression too, so a rambly answer doesn't fill the bubble.</summary>
    private const int DirectAnswerMaxChars = 600;

    /// <summary>Minimum search-term length before trigram fuzzy matching kicks in
    /// (shorter terms rely on substring/full-text to avoid noise).</summary>
    private const int MinFuzzyQueryLength = 4;

    /// <summary>pg_trgm word-similarity threshold for fuzzy log search (0-1; lower =
    /// more lenient/typo-tolerant). Default GUC is 0.6; 0.4 catches more typos.</summary>
    private const double FuzzyThreshold = 0.4;

    /// <summary>Phase-2 instruction: turn the folded analysis into the visible reply,
    /// adapting length/format to the question and preserving safety guidance.</summary>
    private const string BottomLineInstruction =
        "Now write the caregiver's reply, using the analysis above. Match the length and format to what they actually asked:\n"
        + "- A prediction, a yes/no, or a \"how much / when / how often / is this normal\" question → answer in 1-3 short sentences (or a couple of tight bullets): lead with the conclusion, the key number(s), and your confidence.\n"
        + "- A request to summarise, list, break down, or compare → give the full summary, list, or a compact Markdown table — as detailed as the question needs.\n"
        + "Answer every part of a multi-part question. Lead with the direct answer. Keep any \"see a GP / child health nurse / 13 HEALTH\" guidance that applies. Use Markdown (bullets/tables) when it makes the answer clearer. Do NOT narrate your process or restate the step-by-step working — give the result.";

    private readonly IDbContextFactory<FeedingContext> _factory;
    private readonly ILiteLlmClient _client;
    private readonly LiteLlmOptions _options;
    private readonly ILumenToolRegistry _registry;
    private readonly LumenContextService _context;
    private readonly ITimezoneSessionService _tz;
    private readonly BabyProfileService _baby;
    private readonly IChatbotCapabilities _caps;
    private readonly IRealTimeService _realtime;
    private readonly ILogger<ChatService> _logger;

    public ChatService(
        IDbContextFactory<FeedingContext> factory,
        ILiteLlmClient client,
        IOptions<LiteLlmOptions> options,
        ILumenToolRegistry registry,
        LumenContextService context,
        ITimezoneSessionService tz,
        BabyProfileService baby,
        IChatbotCapabilities caps,
        IRealTimeService realtime,
        ILogger<ChatService> logger)
    {
        _factory = factory;
        _client = client;
        _options = options.Value;
        _registry = registry;
        _context = context;
        _tz = tz;
        _baby = baby;
        _caps = caps;
        _realtime = realtime;
        _logger = logger;
    }

    // ── Conversation CRUD ──────────────────────────────────────────────────

    public async Task<ChatConversation> CreateConversationAsync(
        LumenSourceKind kind, string? sourceLabel, string? rangeKey, string? userId, string? userName)
    {
        using var db = _factory.CreateDbContext();
        var convo = new ChatConversation
        {
            Title = "New chat",
            SourceKind = kind,
            SourceLabel = sourceLabel,
            RangeKey = rangeKey,
            CreatedByUserId = userId,
            CreatedByName = userName,
            ModelAlias = _options.DefaultModel,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.ChatConversations.Add(convo);
        await db.SaveChangesAsync();
        return convo;
    }

    public async Task<List<ConversationSummary>> ListConversationsAsync(string? search = null, int most = int.MaxValue)
    {
        using var db = _factory.CreateDbContext();
        var q = db.ChatConversations.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            if (db.Database.IsNpgsql())
            {
                // Three-pronged so partial/numeric/case/typo terms all match:
                //  • full-text (GIN tsvector) — stems words ("sleeping"→"sleep");
                //  • case-insensitive substring (ILIKE) — "68" inside "68.0cm", partials;
                //  • trigram word-similarity (pg_trgm) — typo tolerance ("slepe"→"sleep"),
                //    only for terms >=4 chars so short queries don't pull in noise.
                // WebSearchToTsQuery must stay INLINE so EF translates it to SQL.
                var like = "%" + s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                var fuzzy = s.Length >= MinFuzzyQueryLength;
                var matchedConvoIds = db.ChatMessages
                    .Where(m => m.SearchVector.Matches(EF.Functions.WebSearchToTsQuery("english", s))
                        || EF.Functions.ILike(m.Content, like, "\\")
                        || (fuzzy && EF.Functions.TrigramsWordSimilarity(s, m.Content) >= FuzzyThreshold))
                    .Select(m => m.ConversationId);
                q = q.Where(c => EF.Functions.ILike(c.Title, like, "\\")
                    || (c.SourceLabel != null && EF.Functions.ILike(c.SourceLabel, like, "\\"))
                    || matchedConvoIds.Contains(c.Id));
            }
            else
            {
                // In-memory provider (tests/local): title/source label only.
                q = q.Where(c => c.Title.Contains(s) || (c.SourceLabel != null && c.SourceLabel.Contains(s)));
            }
        }
        return await q
            .OrderByDescending(c => c.IsPinned)
            .ThenByDescending(c => c.UpdatedAt ?? c.CreatedAt)
            .Take(most)
            .Select(c => new ConversationSummary(
                c.Id, c.Title, c.SourceLabel, c.SourceKind, c.RangeKey,
                c.UpdatedAt ?? c.CreatedAt,
                c.Messages.Count(m => m.Role == ChatRole.User
                    || (m.Role == ChatRole.Assistant && m.Content != "")),
                c.IsPinned))
            .ToListAsync();
    }

    /// <summary>Load a conversation with its visible transcript (user + non-empty assistant).</summary>
    public async Task<ChatConversation?> GetConversationAsync(int id)
    {
        using var db = _factory.CreateDbContext();
        var convo = await db.ChatConversations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id);
        if (convo is null) return null;

        convo.Messages = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ConversationId == id
                && (m.Role == ChatRole.User || (m.Role == ChatRole.Assistant && m.Content != "")))
            .OrderBy(m => m.CreatedAt)
            .ToListAsync();
        return convo;
    }

    public async Task SoftDeleteConversationAsync(int id)
    {
        using var db = _factory.CreateDbContext();
        var convo = await db.ChatConversations.FirstOrDefaultAsync(c => c.Id == id);
        if (convo is null) return;
        convo.IsDeleted = true;
        convo.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await _realtime.NotifyDataChanged();
    }

    public async Task SetPinnedAsync(int id, bool pinned)
    {
        using var db = _factory.CreateDbContext();
        var convo = await db.ChatConversations.FirstOrDefaultAsync(c => c.Id == id);
        if (convo is null) return;
        convo.IsPinned = pinned;
        await db.SaveChangesAsync();
        await _realtime.NotifyDataChanged();
    }

    /// <summary>The "Lumen will see" preview/stats for a conversation's source + range.</summary>
    public Task<LumenContext> BuildContextAsync(LumenSourceKind kind, string? rangeKey, CancellationToken ct = default, LumenKinds? of = null)
        => _context.BuildAsync(kind, rangeKey, ct, of);

    // ── Send a turn (streamed) ─────────────────────────────────────────────

    public async IAsyncEnumerable<LumenChunk> SendAsync(
        int conversationId, string userText, string? authorName,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (!await _caps.CanChatAsync())
        {
            yield return new LumenChunk(LumenChunkKind.Delta, "Lumen is currently turned off.");
            yield break;
        }

        if (await AskAsync(conversationId, userText, authorName, null, ct) is not { } question) yield break;
        await foreach (var chunk in AnswerAsync(question.Id, ct)) yield return chunk;
    }

    /// <summary>Keeps a question, to be answered by <see cref="AnswerAsync"/>. Null when its conversation is gone.</summary>
    public async Task<ChatMessage?> AskAsync(int conversationId, string userText, string? authorName, Guid? clientId, CancellationToken ct = default)
    {
        using var db = _factory.CreateDbContext();
        var convo = await db.ChatConversations.FirstOrDefaultAsync(c => c.Id == conversationId, ct);
        if (convo is null) return null;
        var first = !await db.ChatMessages.AnyAsync(m => m.ConversationId == conversationId && m.Role == ChatRole.User, ct);
        return await AddQuestionAsync(db, convo, first, userText, authorName, clientId, ct);
    }

    /// <summary>The same in a new conversation, which is only there if the question is.</summary>
    public async Task<ChatMessage> AskAsync(ChatConversation about, string userText, Guid? clientId, CancellationToken ct = default)
    {
        using var db = _factory.CreateDbContext();
        about.ModelAlias = _options.DefaultModel;
        db.ChatConversations.Add(about);
        return await AddQuestionAsync(db, about, true, userText, about.CreatedByName, clientId, ct);
    }

    private static async Task<ChatMessage> AddQuestionAsync(FeedingContext db, ChatConversation convo, bool first, string text, string? author, Guid? clientId, CancellationToken ct)
    {
        var question = new ChatMessage { Conversation = convo, Role = ChatRole.User, Content = text, AuthorName = author, ClientId = clientId };
        db.ChatMessages.Add(question);
        if (first) convo.Title = Truncate(text, 60);
        convo.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return question;
    }

    /// <summary>Answers a question that's been kept, knowing what was said before it.</summary>
    public async IAsyncEnumerable<LumenChunk> AnswerAsync(int questionId, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var db = _factory.CreateDbContext();
        var question = await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == questionId && m.Role == ChatRole.User, ct);
        var convo = question is null ? null : await db.ChatConversations.Include(c => c.Messages)
            .FirstOrDefaultAsync(c => c.Id == question.ConversationId, ct);
        if (convo is null) yield break;

        var model = string.IsNullOrWhiteSpace(convo.ModelAlias) ? _options.DefaultModel : convo.ModelAlias!;
        var toolCapable = _options.IsToolCapable(model);
        var unsaid = await NamesAsync(db, ct);

        // Prior visible history (text turns only), captured before adding the new message.
        var messages = new List<LlmMessage>();
        var seed = await _context.BuildAsync(convo.SourceKind, convo.RangeKey, ct);
        messages.Add(new LlmMessage { Role = "system", Content = await BuildSystemPromptAsync(convo, seed, toolCapable) });
        messages.AddRange(convo.Messages
            .Where(m => m.Id < questionId && (m.Role == ChatRole.User || m.Role == ChatRole.Assistant) && !string.IsNullOrEmpty(m.Content))
            .OrderBy(m => m.CreatedAt)
            .Select(m => new LlmMessage { Role = m.Role == ChatRole.User ? "user" : "assistant", Content = m.Content }));
        messages.Add(new LlmMessage { Role = "user", Content = question!.Content });

        var tools = toolCapable ? _registry.GetToolDefinitions().ToList() : null;
        if (tools is not null)
        {
            // Advertise the write staging tools (ADR-0008) only when their flag is on.
            var allowEvents = await _caps.CanCreateEventsAsync();
            var allowCatalog = await _caps.CanCreateCatalogAsync();
            var allowPlan = await _caps.CanCreatePlanAsync();
            tools = tools.Where(t => t.Function.Name switch
            {
                "propose_event" => allowEvents,
                "propose_catalog_change" => allowCatalog,
                "propose_meal_plan" => allowPlan,
                _ => true,
            }).ToList();
        }
        var answer = new StringBuilder();    // the caregiver-facing reply (bubble)
        var working = new List<string>();    // ordered working steps, folded + persisted
        var reasoning = new StringBuilder(); // the model's final free-form synthesis (folded)
        var anyTools = false;                // did the model gather data with tools?
        var compress = false;                // run phase 2 to produce the visible reply?
        var proposalEmitted = false;         // a write proposal was staged → stop + show the card
        LlmUsage? finalUsage = null;

        // ── Phase 1: gather data + reason ────────────────────────────────────
        // We treat the model's free-form text as "working" (folded), because it
        // reasons at length and won't reliably keep a short answer separate. After
        // gathering, a dedicated short "bottom line" call (phase 2) produces the
        // visible reply, so it's always crisp no matter how much the model reasons.
        for (var iter = 0; iter <= _options.MaxToolIterations; iter++)
        {
            var turnText = new StringBuilder();   // text of this turn (across continuations)
            IReadOnlyList<LlmToolCall>? toolCalls = null;
            string? finishReason = null;
            var continuations = 0;                // truncation-recovery requests this turn
            var contScaffold = 0;                 // continuation messages appended to `messages`
            var reasoningChars = 0;               // discarded chain-of-thought size (see below)
            var starvedByReasoning = false;       // budget went entirely to reasoning

            // Stream the turn; if it hits the token cap (finish_reason "length"),
            // append the partial output and re-request so the working isn't cut off.
            while (true)
            {
                var req = new LlmChatRequest
                {
                    Model = model, Messages = messages, Tools = tools,
                    MaxTokens = _options.MaxTokens, Temperature = 0.4,
                };

                toolCalls = null;
                finishReason = null;

                await foreach (var ev in _client.StreamAsync(Unnamed(req, unsaid), ct))
                {
                    if (!string.IsNullOrEmpty(ev.ContentDelta))
                    {
                        turnText.Append(ev.ContentDelta);
                        // A non-tool model's text IS the answer → stream it to the bubble.
                        if (!toolCapable)
                            yield return new LumenChunk(LumenChunkKind.Delta, ev.ContentDelta);
                    }
                    if (ev.IsFinal)
                    {
                        toolCalls = ev.ToolCalls;
                        finishReason = ev.FinishReason;
                        reasoningChars = ev.ReasoningChars;
                        if (ev.Usage is not null) finalUsage = ev.Usage;
                    }
                }

                var pendingTools = toolCalls is { Count: > 0 } && tools is not null && iter < _options.MaxToolIterations;
                var truncated = string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase);

                // A reasoning model can spend the WHOLE token budget on chain-of-thought
                // and emit no visible text at all. There is then nothing to "continue
                // from" — asking it to resume off an empty partial just confuses it and
                // burns the budget again (measured: up to MaxContinuations+1 full-price
                // requests for an empty bubble). Bail out and report honestly instead.
                if (!pendingTools && truncated && turnText.Length == 0 && reasoningChars > 0)
                {
                    starvedByReasoning = true;
                    _logger.LogWarning(
                        "Lumen turn exhausted its {MaxTokens}-token budget on reasoning "
                        + "({ReasoningChars} chars of chain-of-thought) with no visible output; "
                        + "skipping continuation recovery.",
                        _options.MaxTokens, reasoningChars);
                }

                // Truncated with nothing else to do → continue from the partial output.
                if (!pendingTools
                    && !starvedByReasoning
                    && truncated
                    && continuations < _options.MaxContinuations)
                {
                    continuations++;
                    if (contScaffold > 0)
                        messages.RemoveRange(messages.Count - contScaffold, contScaffold);
                    messages.Add(new LlmMessage { Role = "assistant", Content = turnText.ToString() });
                    messages.Add(new LlmMessage
                    {
                        Role = "user",
                        Content = "Continue from exactly where you stopped, without repeating any text you have already written.",
                    });
                    contScaffold = 2;
                    continue;   // re-request
                }

                // Done — drop any continuation scaffolding so history stays clean.
                if (contScaffold > 0)
                {
                    messages.RemoveRange(messages.Count - contScaffold, contScaffold);
                    contScaffold = 0;
                }
                break;
            }

            var runTools = toolCalls is { Count: > 0 } && tools is not null && iter < _options.MaxToolIterations;
            if (!runTools)
            {
                var text = turnText.ToString().Trim();
                // Compress when the model gathered data, OR answered directly but at
                // length (a rambly no-tool reply shouldn't fill the bubble either).
                compress = toolCapable && (anyTools || text.Length > DirectAnswerMaxChars);
                if (!toolCapable)
                {
                    // Mock/non-tool model already streamed its text to the bubble.
                    answer.Append(text);
                }
                else if (compress)
                {
                    // Fold this text; phase 2 produces the short reply.
                    if (text.Length > 0)
                    {
                        reasoning.Append(text);
                        working.Add(text);
                        yield return new LumenChunk(LumenChunkKind.Activity, text);
                    }
                }
                else if (starvedByReasoning && text.Length == 0)
                {
                    // Reasoned until the budget ran out without answering, and gathered
                    // nothing phase 2 could work from. Say so plainly rather than
                    // leaving the caregiver with an unexplained empty bubble.
                    const string Starved =
                        "Sorry — I spent my whole thinking budget on that one and ran out "
                        + "before I could answer. Try narrowing it down (a shorter date range, "
                        + "or one thing at a time) and I'll get there.";
                    answer.Append(Starved);
                    yield return new LumenChunk(LumenChunkKind.Delta, Starved);
                }
                else
                {
                    // Short direct answer with no data gathering → show it as-is.
                    answer.Append(text);
                    if (text.Length > 0)
                        yield return new LumenChunk(LumenChunkKind.Delta, text);
                }
                break;
            }

            // Tool round: fold the narration, then run the tools.
            anyTools = true;
            var narration = turnText.ToString().Trim();
            if (narration.Length > 0)
            {
                working.Add(narration);
                yield return new LumenChunk(LumenChunkKind.Activity, narration);
            }

            messages.Add(new LlmMessage
            {
                Role = "assistant",
                Content = turnText.Length > 0 ? turnText.ToString() : null,
                ToolCalls = toolCalls!.ToList(),
            });
            db.ChatMessages.Add(new ChatMessage
            {
                ConversationId = convo.Id, Role = ChatRole.Assistant, Content = string.Empty,
                ToolCallsJson = JsonSerializer.Serialize(toolCalls, Json),
            });

            foreach (var tc in toolCalls!)
            {
                var label = ToolLabel(tc.Function.Name);
                working.Add(label);
                yield return new LumenChunk(LumenChunkKind.Activity, label);
                // It may name one it wasn't offered, such as a draft the family has turned off.
                var result = tools!.Any(t => string.Equals(t.Function.Name, tc.Function.Name, StringComparison.OrdinalIgnoreCase))
                    ? await _registry.ExecuteAsync(tc.Function.Name, unsaid?.Back(tc.Function.Arguments) ?? tc.Function.Arguments, ct)
                    : JsonSerializer.Serialize(new { error = "That tool isn't available." }, Json);
                messages.Add(new LlmMessage { Role = "tool", ToolCallId = tc.Id, Name = tc.Function.Name, Content = result });
                db.ChatMessages.Add(new ChatMessage
                {
                    ConversationId = convo.Id, Role = ChatRole.Tool, Content = string.Empty,
                    ToolName = tc.Function.Name, ToolCallId = tc.Id, ToolResultJson = result,
                });

                // A staging tool returned a proposal (ADR-0008): surface the approval
                // card and stop — the model doesn't get to reason on or repeat it, and
                // nothing is written until the caregiver confirms.
                if (IsProposal(result))
                {
                    yield return new LumenChunk(LumenChunkKind.Proposal, result);
                    answer.Clear();
                    answer.Append("I've drafted that below — review the details and tap **Confirm** to save it. Nothing's saved yet.");
                    proposalEmitted = true;
                    break;
                }
            }
            await db.SaveChangesAsync(ct);
            if (proposalEmitted) break;
        }

        // ── Phase 2: caregiver-facing reply ──────────────────────────────────
        // Turn the model's (folded) analysis into the visible reply. Length adapts
        // to the question: short for a prediction/yes-no, full for a summary/list/
        // compare. This is what shows in the bubble.
        if (toolCapable && compress)
        {
            var blMessages = new List<LlmMessage>(messages);
            if (reasoning.Length > 0)
                blMessages.Add(new LlmMessage { Role = "assistant", Content = reasoning.ToString() });
            blMessages.Add(new LlmMessage { Role = "user", Content = BottomLineInstruction });

            var blScaffold = 0;
            var blContinuations = 0;
            var blSoFar = new StringBuilder();
            while (true)
            {
                var blReq = new LlmChatRequest
                {
                    Model = model, Messages = blMessages, Tools = null,
                    MaxTokens = _options.MaxTokens, Temperature = 0.3,
                };
                string? blFinish = null;
                var blReasoningChars = 0;
                await foreach (var ev in _client.StreamAsync(Unnamed(blReq, unsaid), ct))
                {
                    if (!string.IsNullOrEmpty(ev.ContentDelta))
                    {
                        blSoFar.Append(ev.ContentDelta);
                        answer.Append(ev.ContentDelta);
                        yield return new LumenChunk(LumenChunkKind.Delta, ev.ContentDelta);
                    }
                    if (ev.IsFinal)
                    {
                        blFinish = ev.FinishReason;
                        blReasoningChars = ev.ReasoningChars;
                        if (ev.Usage is not null) finalUsage = ev.Usage;
                    }
                }

                // Same reasoning-starvation guard as phase 1: nothing visible came back,
                // so there is no partial to continue from. The working IS already
                // gathered though, so retrying from scratch would likely just starve
                // again — stop and tell the caregiver, keeping the folded working.
                if (blSoFar.Length == 0
                    && string.Equals(blFinish, "length", StringComparison.OrdinalIgnoreCase)
                    && blReasoningChars > 0)
                {
                    _logger.LogWarning(
                        "Lumen bottom-line call exhausted its {MaxTokens}-token budget on "
                        + "reasoning ({ReasoningChars} chars) with no visible output.",
                        _options.MaxTokens, blReasoningChars);
                    const string Starved =
                        "I worked through the data below, but ran out of thinking budget "
                        + "before I could write it up. The steps are there if you want a look — "
                        + "or ask me again for a narrower slice and I'll summarise it properly.";
                    answer.Append(Starved);
                    yield return new LumenChunk(LumenChunkKind.Delta, Starved);
                    break;
                }

                // A long summary/list can still hit the cap → continue from the partial.
                if (string.Equals(blFinish, "length", StringComparison.OrdinalIgnoreCase)
                    && blContinuations < _options.MaxContinuations)
                {
                    blContinuations++;
                    if (blScaffold > 0)
                        blMessages.RemoveRange(blMessages.Count - blScaffold, blScaffold);
                    blMessages.Add(new LlmMessage { Role = "assistant", Content = blSoFar.ToString() });
                    blMessages.Add(new LlmMessage
                    {
                        Role = "user",
                        Content = "Continue from exactly where you stopped, without repeating any text you have already written.",
                    });
                    blScaffold = 2;
                    continue;
                }
                break;
            }
        }

        // Persist the final assistant message (the visible reply) + its working,
        // so the "Worked through N steps" fold survives reload and resume.
        db.ChatMessages.Add(new ChatMessage
        {
            ConversationId = convo.Id, Role = ChatRole.Assistant, Content = answer.ToString(),
            WorkingJson = working.Count > 0 ? JsonSerializer.Serialize(working, Json) : null,
            PromptTokens = finalUsage?.PromptTokens, CompletionTokens = finalUsage?.CompletionTokens,
        });
        if (string.IsNullOrEmpty(convo.ModelAlias)) convo.ModelAlias = model;
        convo.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await _realtime.NotifyDataChanged();
    }

    /// <summary>True when a tool result is a staged write proposal (ADR-0008) rather than read data.</summary>
    private static bool IsProposal(string result)
    {
        if (string.IsNullOrEmpty(result) || result[0] != '{'
            || !result.Contains(LumenProposalMarker.Property, StringComparison.Ordinal))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(result);
            return doc.RootElement.TryGetProperty(LumenProposalMarker.Property, out _);
        }
        catch { return false; }
    }

    /// <summary>What's sent, with the baby's name taken out of all of it: earlier answers and the family's own notes hold it too. What's kept here isn't changed.</summary>
    private static LlmChatRequest Unnamed(LlmChatRequest request, BabyNames? names) => names is null ? request : new()
    {
        Model = request.Model, Tools = request.Tools, MaxTokens = request.MaxTokens, Temperature = request.Temperature,
        Messages = [.. request.Messages.Select(m => new LlmMessage
        {
            Role = m.Role, Content = names.Without(m.Content), ToolCallId = m.ToolCallId, Name = m.Name,
            ToolCalls = m.ToolCalls?.Select(c => new LlmToolCall { Id = c.Id, Type = c.Type, Function = new() { Name = c.Function.Name, Arguments = names.Without(c.Function.Arguments)! } }).ToList(),
        })],
    };

    private async Task<BabyNames?> NamesAsync(FeedingContext db, CancellationToken ct)
    {
        if (_caps.NamesTheBaby) return null;
        // Every child's: notes about one name the others. Deleted foods too: a reaction still names them.
        var (names, baby) = (await Children.NamesAsync(db, ct), WhoseRecords.Baby);
        return BabyNames.Of(string.Join(' ', names.Where(n => n.Baby == baby).Select(n => n.Name)), [
            .. await db.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).Select(f => f.Name).ToListAsync(ct),
            .. await db.Meals.IgnoreQueryFilters([FeedingContext.Deleted]).Select(m => m.Name).ToListAsync(ct),
            .. await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Select(m => m.Name).ToListAsync(ct)], names.Where(n => n.Baby != baby).Select(n => n.Name));
    }

    // ── System prompt ──────────────────────────────────────────────────────

    private async Task<string> BuildSystemPromptAsync(ChatConversation convo, LumenContext seed, bool toolCapable)
    {
        var localNow = _tz.ConvertUtcToUserLocal(DateTime.UtcNow);
        string babyName = "the baby";
        string? age = null;
        using var db = _factory.CreateDbContext();
        var several = await db.Babies.IgnoreQueryFilters([FeedingContext.Deleted]).CountAsync() > 1;
        try
        {
            var profile = await _baby.GetAsync();
            if (_caps.NamesTheBaby && !string.IsNullOrWhiteSpace(profile.Name)) babyName = profile.Name;
            if (profile.DateOfBirth is { } dob)
            {
                age = AgeFormatter.FmtAge(dob, DateOnly.FromDateTime(localNow));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Baby profile unavailable for system prompt");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"You are Lumen, a calm, factual assistant inside an Australian baby-tracking app. You help caregivers understand {babyName}'s logged records.");
        sb.AppendLine($"Now: {localNow:dddd dd/MM/yyyy HH:mm} local time.{(age is null ? "" : $" {babyName} is {age}.")}");
        sb.AppendLine();
        sb.AppendLine("RULES:");
        sb.AppendLine("- You are an observer of the family's own records. Do NOT diagnose, prescribe, or give dosing or treatment instructions.");
        sb.AppendLine("- Describe patterns and trends only. For any health concern, advise contacting a GP, child health nurse, or 13 HEALTH (13 43 25 84).");
        sb.AppendLine("- Use METRIC units only (mL, g, kg, cm, °C), 24-hour time, and DD/MM/YYYY dates.");
        sb.AppendLine("- Be warm and clear. Reason enough to get it right, then answer plainly — don't pad. If the records genuinely don't cover something, say so rather than guessing.");
        if (!_caps.NamesTheBaby && several)
        {
            sb.AppendLine("- \"Another child\" in a note is somebody else in the family. Nothing said of them is about the baby.");
        }
        if (!string.IsNullOrEmpty(convo.SourceLabel))
        {
            sb.AppendLine($"- This conversation was opened from: {convo.SourceLabel}.");
        }
        if (toolCapable)
        {
            sb.AppendLine();
            sb.AppendLine("HOW TO ANSWER — you have read-only tools; use them to think, don't answer blind:");
            sb.AppendLine("- The context below is only a recent snapshot. Tools pull more for ANY time range: get_daily_summary, get_feeds, get_sleep (per-session durations + count/average/longest/shortest), get_measurements, get_solids, get_reactions, get_medications, get_events.");
            sb.AppendLine("- Prefer the COMPUTE tools over doing maths in your head: get_day_rollup (per-day totals — use for trends / day-by-day / 'per day'), get_growth_percentiles (latest weight/height/head WHO centiles — use for any growth/centile question), get_health_summary (one-shot GP/check-up summary — pass a wide range).");
            sb.AppendLine("- For PREDICTIONS — \"when will the baby need a feed / go down / wake\", \"how long will they sleep\" — call `forecast(type)` (next_feed / sleep_duration / next_sleep / bedtime); use `get_rhythm` for \"what's their usual…\". These return a prediction + range + sample size computed from THIS BABY'S data; relay them and the confidence. If a forecast says insufficientData, say there isn't enough history yet and pass on the age norm as general context — do NOT invent a number.");
            sb.AppendLine("- The baby's baseline + current state (age, weight, feeding mode, meds, reactions; asleep?, time since last feed, naps so far today, last woke) are NOT in the context below — call `get_status` when a question needs them, and before predicting. (forecast() already includes the relevant current state.)");
            sb.AppendLine("- For room conditions: `get_environment` (current temperature/humidity per room + the nursery's daily temperature). Consider nursery temperature as one factor when discussing sleep.");
            sb.AppendLine("- For FOOD/MEAL questions: `get_catalog` (defined meals + foods the baby has eaten + when), `get_food_introductions` (allergen-group coverage, foods not yet tried, reactions to avoid), `get_plan` (the current 14-day plan), and `get_plan_adherence` (how well it was followed).");
            sb.AppendLine("- For anything analytical or predictive (\"when will the baby wake?\", \"is this normal?\", \"how much / how often?\"), do NOT answer from the snapshot alone. First gather the relevant history (typically the last 7-30 days), derive the numbers that matter — averages, the typical range/spread (you can compute std-dev from the per-session data), counts, time-of-day patterns — then reason step by step before answering.");
            sb.AppendLine("- Weigh several influences together, not a single signal. Example — predicting a wake time: combine how long the baby has ALREADY been asleep right now, sleep + naps so far today, their usual nap length and time-of-day pattern, recent feeds and nappy changes, and how today compares to their norm.");
            sb.AppendLine("- Prefer fetching more data over guessing — several tool calls are expected for a good answer.");
            sb.AppendLine("- This conversation may span several days; re-fetch the latest rather than relying on earlier messages.");
            sb.AppendLine("- Reason as thoroughly as you need while gathering — this working is shown to the caregiver in a collapsible \"working\" section, so don't hold back. You will then be asked separately for the short reply, so you don't need to keep a brief summary in mind as you go.");
        }
        if (await _caps.CanProactiveFlagsAsync())
        {
            sb.AppendLine("- You may proactively note descriptive patterns you observe (e.g. a long feed gap, a shift in sleep) as plain observations — never as medical conclusions, and always alongside the defer-to-a-professional framing.");
        }
        var canEvents = toolCapable && await _caps.CanCreateEventsAsync();
        var canCatalog = toolCapable && await _caps.CanCreateCatalogAsync();
        if (canEvents || canCatalog)
        {
            sb.AppendLine();
            sb.AppendLine("CREATING DATA — you can draft changes for the caregiver to confirm (nothing saves until they tap Confirm; never say you've saved/added something — say you've drafted it):");
            if (canEvents)
                sb.AppendLine("- Log an event: call `propose_event` (category Milestone/Health/Medical/Other, title, optional notes, time) when they want to record a first, injury, vaccination, or note.");
            if (canCatalog)
                sb.AppendLine("- Add to the food catalog: call `propose_catalog_change` (a mealName + its ingredients, each with any allergen groups like Egg/Gluten/Dairy) when they want to add a meal, food, or ingredient.");
            if (toolCapable && await _caps.CanCreatePlanAsync())
            {
                sb.AppendLine("- Plan meals: call `propose_meal_plan` (entries of date+meal+item; item is an existing meal, food, OR single ingredient — check get_catalog) to fill/edit up to 14 days; replaceExisting to overwrite.");
                sb.AppendLine("  Don't only schedule whole meals — mix in individual foods and especially single ALLERGEN INGREDIENTS (peanut, egg, sesame…). Use get_food_introductions to keep up regular exposure to allergens already introduced (their due dates) and to introduce not-yet-tried groups — ONE new allergen at a time, spaced apart (not two new allergens the same day), as general guidance (watch for a reaction, defer to the child-health nurse).");
                sb.AppendLine("  Check what each planned meal/food already CONTAINS — get_catalog lists every item's `allergens` (resolved through the ingredient hierarchy) — so you don't double up the same allergen on one day, and note that a single food or meal can already cover several allergen groups (e.g. a multi-nut flour) and may not need a separate ingredient.");
                sb.AppendLine("  Make it COMPREHENSIVE: cover every requested day and meal slot, vary the foods/meals day to day (avoid repeating the same thing), spread distinct allergens across the window, and never plan anything in doNotSuggest or reactionsToAvoid. Check get_plan_adherence first to see what's already planned (build on it / fill gaps) and how past plans were followed.");
                sb.AppendLine("  You MAY suggest NEW items not yet in the catalog (e.g. to introduce an allergen the baby hasn't had) — they're clearly marked NEW and added on confirm; for a new item give its `tier` (Food/Ingredient) and allergen `classifications`. Be explicit in your reply about which suggestions are new vs already in the catalog.");
                sb.AppendLine("  EDITING an existing plan: call get_plan first, then change ONLY the slots they ask about — replaceExisting to swap a slot, clearSlots to remove one, leaving everything else untouched. The caregiver can also un-tick individual rows on the confirm card to accept just part of a proposal.");
            }
        }
        if (toolCapable && await _caps.CanSuggestAsync())
        {
            sb.AppendLine();
            sb.AppendLine("RECOMMENDATIONS — for \"meal ideas\" / \"what should the baby eat\" / \"what new foods to try\": first call get_catalog + get_food_introductions, then suggest grounded in THIS BABY'S data — existing meals they haven't had lately, foods they've tolerated recombined, and allergen groups / foods NOT yet introduced. NEVER suggest anything in doNotSuggest or reactionsToAvoid, or marked `reaction` in the catalog: only the baby's doctor decides whether those are given again. Frame as general guidance only: age-appropriate textures, choking awareness, introduce ONE new allergen at a time and watch for a reaction, and defer to the child-health nurse / GP — never a prescriptive nutrition plan. You can offer to add a chosen meal via propose_catalog_change.");
        }
        sb.AppendLine();
        sb.AppendLine(seed.SeedText);
        return sb.ToString();
    }

    private static string Truncate(string s, int max)
    {
        s = s.Trim().ReplaceLineEndings(" ");
        return s.Length <= max ? s : s[..max].TrimEnd() + "…";
    }

    private static string ToolLabel(string tool) => tool switch
    {
        "get_feeds" => "Checked feeds",
        "get_sleep" => "Checked sleep",
        "get_medications" => "Checked medications",
        "get_measurements" => "Checked measurements",
        "get_solids" => "Checked solids",
        "get_reactions" => "Checked reactions",
        "get_events" => "Checked events",
        "get_status" => "Checked how things are now",
        "get_environment" => "Checked room conditions",
        "get_daily_summary" => "Checked the daily summary",
        "get_day_rollup" => "Computed daily totals",
        "get_growth_percentiles" => "Checked growth centiles",
        "get_health_summary" => "Built a health summary",
        "forecast" => "Worked it out from the usual pattern",
        "get_rhythm" => "Checked the usual rhythm",
        "get_catalog" => "Checked the food catalog",
        "get_food_introductions" => "Checked what's been tried",
        "get_plan" => "Checked the current plan",
        "get_plan_adherence" => "Checked plan adherence",
        "propose_meal_plan" => "Drafted a meal plan",
        "propose_event" => "Drafted an event",
        "propose_catalog_change" => "Drafted a catalog change",
        _ => $"Used {tool}",
    };
}
