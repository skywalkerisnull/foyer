using System.Data.Common;
using System.Text.Json.Nodes;
using Foyer.Host.Lumen;
using Foyer.Host.Parts;
namespace Foyer.Host.Models;

/// <summary>A part's question, as it's put to the front, wherever that is.</summary>
/// <param name="Kind">What the names are; with <paramref name="Names"/>, null when they couldn't be had.</param>
/// <param name="Schema">For JSON.</param>
/// <param name="Alone">Nobody is there.</param>
internal sealed record Question(string Use, string Instructions, string Text, string Kind, string[]? Names, int Longest, string? Schema, bool Alone);

/// <summary>
/// Answers a part's question for one of its uses, in the front. Everything that could stop it comes before anything is sent: whether it's on, which model was chosen, whether an adult agreed to who
/// receives that, the names to hide, and how many there have been today. Lumen goes by the same choices, hiding and gateway (<see cref="LumenWriter"/>), with its tools besides.
/// </summary>
internal sealed partial class ModelDesk(Gateway gateway, ModelChoices choices, ModuleSet modules, IParts parts, IModelCount count, IZones zones, TimeProvider clock, IConfiguration configuration, ILogger<ModelDesk> log)
{
    /// <summary>For a whole answer.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(3);
    private const int MostLetters = 100_000, MostTokens = 16_000;

    public static bool IsTooLong(Question question) => question.Instructions.Length + question.Text.Length > MostLetters;

    public async Task<ModelState> StateAsync(string use, bool alone, CancellationToken ct)
    {
        var (its, model, why) = await ReadyAsync(use, alone, ct);
        return new(model?.SentTo, why ?? await CountedAsync(async () => await count.UsedAsync(use, Today, ct) < ADay(its)));
    }

    /// <summary>Why the count stops it. What can't be counted isn't sent.</summary>
    private static async Task<NoAnswer?> CountedAsync(Func<Task<bool>> isLeft)
    {
        try
        {
            return await isLeft() ? null : NoAnswer.EnoughToday;
        }
        catch (DbException)
        {
            return NoAnswer.NotAnswering;
        }
    }

    /// <summary>With the database away it's used up. That's no reason to lose the page that asked.</summary>
    private async Task GiveBackAsync(string use, DateOnly day)
    {
        try
        {
            await count.GiveBackAsync(use, day);
        }
        catch (DbException)
        {
        }
    }

    public async Task<ModelAnswer<string>> AskAsync(Question question, CancellationToken ct)
    {
        var (its, to, why) = await ReadyAsync(question.Use, question.Alone, ct);
        why ??= question.Names is null ? NoAnswer.NothingHidden : IsTooLong(question) ? NoAnswer.TooLong : null;
        var day = Today;
        why ??= await CountedAsync(() => count.TakeAsync(question.Use, day, ADay(its), ct));
        if (why is not null) return new(null, to?.SentTo, why);

        var (begun, sent, written) = (clock.GetTimestamp(), 0L, 0L);
        Outgoing? going = null;
        try
        {
            using var limit = new CancellationTokenSource(Longest, clock);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
            // The gateway may have been a while saying what it has, and a yes can have been taken back since.
            var (_, now, whyNow) = await AllowedAsync(question.Use, question.Alone, ct);
            if (whyNow is null && now != to) whyNow = NoAnswer.NoModel;
            if (whyNow is not null) throw new NoAnswerException("", whyNow.Value);
            going = Outgoing.Of(to!, modules.Known.First(p => p.Id == ModuleSet.PartOf(its)), new(question.Kind, question.Names!));
            // For a model that can't be given one: LiteLLM leaves it out, and says nothing.
            going.Say("system", question.Instructions, question.Schema is null ? "" : $"\n\nAnswer with JSON alone, to this schema: {question.Schema}");
            going.Say("user", question.Text);
            var (said, end) = (new System.Text.StringBuilder(), (Ending?)null);
            await foreach (var piece in gateway.AskAsync(going, [], false, Math.Clamp(question.Longest, 1, MostTokens), question.Schema is null ? null : JsonNode.Parse(question.Schema), either.Token))
            {
                said.Append(piece.Text);
                end = piece.End ?? end;
            }

            (sent, written) = (end!.Sent, end.Written);
            // Half an answer can say the opposite of the whole.
            why = end.CutShort ? NoAnswer.TooLong : string.IsNullOrWhiteSpace(said.ToString()) ? NoAnswer.NotAnswering : null;
            string? value = null;
            if (why is null)
            {
                string Said(string text) => LumenText.Clean(going.Back(LumenText.Clean(text)));
                value = question.Schema is null ? Said(said.ToString()).Trim() : StrictJson.Each(said.ToString(), Said);
                if (value is null) why = NoAnswer.Unreadable;
            }

            return new(value, to!.SentTo, why);
        }
        catch (NoAnswerException e)
        {
            why = e.Why;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            why = NoAnswer.NotAnswering;
        }
        finally
        {
            // One that was sent may have been read and paid for, whatever came back or whoever stopped it.
            if (going is not { Went: true }) await GiveBackAsync(question.Use, day);
            Done(log, question.Use, to!.Alias, (long)clock.GetElapsedTime(begun).TotalMilliseconds, why?.ToString() ?? (ct.IsCancellationRequested ? "stopped" : "answered"), sent, written);
        }

        return new(null, to.SentTo, why);
    }

    private async Task<(ModelUse Use, Model? To, NoAnswer? Why)> ReadyAsync(string id, bool alone, CancellationToken ct)
    {
        var (use, model, why) = await AllowedAsync(id, alone, ct);
        return (use, model, why ?? (await gateway.IsGoneAsync(model!.Alias, ct) ? NoAnswer.NoModel : null));
    }

    /// <summary>What the household has decided, as it is now.</summary>
    private async Task<(ModelUse Use, Model? To, NoAnswer? Why)> AllowedAsync(string id, bool alone, CancellationToken ct)
    {
        var use = modules.ModelUses.First(u => u.Id == id && !ModuleSet.IsChat(u));
        if (!configuration.GetValue<bool>(LumenSettings.OnKey) || !LumenOptions.IsSet(configuration) || !await parts.IsOnAsync(ModuleSet.PartOf(use), ct)) return (use, null, NoAnswer.Off);
        if (alone && !use.Background) return (use, null, NoAnswer.NobodyAsking);
        if (choices.AgreedFor(ModuleSet.PartOf(use)).Count == 0) return (use, null, NoAnswer.Off);
        if (choices.For(use).Model is not { } model) return (use, null, NoAnswer.NoModel);
        return (use, model, choices.Agreed(use, model.SentTo) ? null : NoAnswer.NotAgreed);
    }

    private int ADay(ModelUse use) => configuration.GetValue(LumenSettings.ADayKey(use.Id), use.ADay);

    /// <summary>The household's: a use is everyone's together.</summary>
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zones.Home).DateTime);

    [LoggerMessage(Level = LogLevel.Information, Message = "Asked a model for {Use}: {Model}, {Milliseconds} ms, {How}, {Sent} tokens sent and {Written} written")]
    private static partial void Done(ILogger log, string use, string model, long milliseconds, string how, long sent, long written);
}
