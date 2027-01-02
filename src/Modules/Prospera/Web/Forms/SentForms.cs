using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Prospera.Server.Data;

namespace Prospera.Server.Web;

/// <summary>Where the browser went when a form was done. In memory only.</summary>
/// <param name="Then">Where the browser went; null for back to the form's page.</param>
/// <param name="Go">The <c>HX-Redirect</c> it had.</param>
internal sealed record SentAnswer(string? Then = null, string? Go = null);

/// <summary>The latest answers, by the form. Only where the browser went is ever forgotten here: that a form was done is in the database.</summary>
internal sealed class SentAnswers(ISettings settings, TimeProvider clock)
{
    public const string What = "prospera.sent_answers";

    private readonly MemoryCache kept = new(new MemoryCacheOptions());

    public void Keep((Guid Person, Guid Id) form, SentAnswer answer)
    {
        // Those used longest ago make room.
        var (count, most) = (kept.Count, settings.Get(ProsperaSettings.SentAnswers));
        if (count >= most) kept.Compact((count - most + 1.5) / count);
        kept.Set(form, (answer, clock.GetUtcNow()));
    }

    public SentAnswer? Find((Guid Person, Guid Id) form) =>
        kept.TryGetValue(form, out (SentAnswer Answer, DateTimeOffset At) found) && clock.GetUtcNow() - found.At < TimeSpan.FromHours(settings.Get(ProsperaSettings.SentAnswersFor)) ? found.Answer : null;

    /// <summary>A few thousand bytes each, roughly: where it went and what was said.</summary>
    public long Bytes => kept.Count * 2_000L;
}

/// <summary>
/// Does a form once, however often it is sent. PostForm and PostButton give each form an id of its own (<see cref="Field"/>). The same id from the same
/// person with the same content is the same form again: its answer was lost, or its button was pressed twice. With other content it is someone who
/// went back to add another, so it is done. Only the last content of an id is remembered.
/// The id is claimed before the work and marked after it, not in the work's own transaction. So when the server stops between the two, nobody
/// knows whether it was done: it isn't done again, and the person is asked to look (<see cref="SentClaim.IsUnsure"/>).
/// </summary>
internal sealed class SentForms(IServiceScopeFactory scopes, TimeProvider clock, IOptions<AntiforgeryOptions> antiforgery, ISettings settings, ILogger<SentForms> logger, HomeMemory memory)
{
    public const string Field = "sent_once";

    private readonly ConcurrentDictionary<(Guid Home, Guid Person, Guid Id), Task> running = new();

    /// <summary>This home's.</summary>
    private SentAnswers Answers => memory.Of(SentAnswers.What, () => new SentAnswers(settings, clock));

    /// <summary>
    /// Null for a form without an id, from nobody, or with a file in it: an uploaded file is only a draft, and importing it finds what is there already.
    /// One that is being done just now is waited for.
    /// </summary>
    public async Task<SentClaim?> ClaimAsync(HttpContext context)
    {
        var ct = context.RequestAborted;
        var form = await context.Request.ReadFormAsync(ct);
        if (form.Files.Count > 0 || !Guid.TryParse(form[Field], out var id)
            || !Guid.TryParse(context.RequestServices.GetRequiredService<PageState>().Me?.Person?.Id, out var person)) return null;

        var (key, content, mine) = ((CurrentHome.Id, person, id), ContentOf(context.Request, form), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        while (running.GetOrAdd(key, mine.Task) is var other && other != mine.Task) await other.WaitAsync(ct);
        var claim = new SentClaim(this, key, content, mine);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            var (now, before) = (clock.GetUtcNow(), await db.SentForms.AsNoTracking().SingleOrDefaultAsync(s => s.PersonId == person && s.Id == id, ct));
            claim.Before = before;
            if (before is not null && before.Content.AsSpan().SequenceEqual(content))
            {
                claim.IsUnsure = !before.IsDone;
                claim.Answer = before.IsDone ? Answers.Find((person, id)) ?? new() : null;
                return claim;
            }

            // Nothing changes when another server got there first. Not given up once begun: it would look like work that was cut short.
            var claimed = before is null
                ? await db.InsertMissingAsync(new SentFormEntity { PersonId = person, Id = id, Content = content, At = now }, CancellationToken.None)
                : await db.SentForms.Where(s => s.PersonId == person && s.Id == id && s.Content == before.Content && s.IsDone == before.IsDone)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, content).SetProperty(x => x.IsDone, false).SetProperty(x => x.At, now), CancellationToken.None);
            claim.IsUnsure = claimed == 0;
            return claim;
        }
        catch
        {
            claim.Dispose();
            throw;
        }
    }

    /// <summary>All that was sent but the id and the antiforgery token, each piece after its length so that no two forms read the same.</summary>
    private byte[] ContentOf(HttpRequest request, IFormCollection form)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(request.Path + request.QueryString);
        foreach (var (name, values) in form.Where(f => f.Key != Field && f.Key != antiforgery.Value.FormFieldName).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            Add(name);
            hash.AppendData(BitConverter.GetBytes(values.Count));
            foreach (var value in values) Add(value ?? "");
        }

        return hash.GetHashAndReset();

        void Add(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
    }

    /// <summary>It was done, and answered like this.</summary>
    internal async Task DoneAsync(SentClaim claim, SentAnswer answer)
    {
        var answers = Answers;
        answers.Keep((claim.Key.Person, claim.Key.Id), answer);
        memory.Weighs(SentAnswers.What, answers, answers.Bytes);
        await KeepAsync(db => Row(db, claim).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDone, true)));
    }

    /// <summary>It was refused or failed, so it may be sent again. What the id was used for before that is as it was.</summary>
    internal Task ForgetAsync(SentClaim claim) => KeepAsync(db => claim.Before is { } before
        ? Row(db, claim).ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, before.Content).SetProperty(x => x.IsDone, before.IsDone).SetProperty(x => x.At, before.At))
        : Row(db, claim).ExecuteDeleteAsync());

    internal void Release(SentClaim claim, TaskCompletionSource mine)
    {
        running.TryRemove(claim.Key, out _);
        mine.TrySetResult();
    }

    private static IQueryable<SentFormEntity> Row(ProsperaDbContext db, SentClaim claim) =>
        db.SentForms.Where(s => s.PersonId == claim.Key.Person && s.Id == claim.Key.Id && s.Content == claim.Content && !s.IsDone);

    // The form's own answer stands whether or not this can be written. Unwritten, the next one like it is asked to look.
    private async Task KeepAsync(Func<ProsperaDbContext, Task<int>> write)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await write(scope.ServiceProvider.GetRequiredService<ProsperaDbContext>());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Couldn't remember what became of a form.");
        }
    }
}

/// <summary>One sending of a form. While it isn't disposed, another like it waits. Neither done nor forgotten by then, nobody knows.</summary>
internal sealed class SentClaim(SentForms forms, (Guid Home, Guid Person, Guid Id) key, byte[] content, TaskCompletionSource mine) : IDisposable
{
    public (Guid Home, Guid Person, Guid Id) Key => key;
    public byte[] Content => content;

    /// <summary>What the id was last used for.</summary>
    public SentFormEntity? Before { get; set; }

    /// <summary>It was done before, and answered like this.</summary>
    public SentAnswer? Answer { get; set; }

    /// <summary>It was begun before, and may or may not have been done.</summary>
    public bool IsUnsure { get; set; }

    public Task DoneAsync(SentAnswer answer) => forms.DoneAsync(this, answer);

    public Task ForgetAsync() => forms.ForgetAsync(this);

    public void Dispose() => forms.Release(this, mine);
}
