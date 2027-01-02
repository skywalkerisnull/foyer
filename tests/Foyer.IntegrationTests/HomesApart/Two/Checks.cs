using System.Collections.Concurrent;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Asks one thing each way, and keeps what was wrong and what was found.</summary>
public sealed class Checks(HttpClient client, CancellationToken ct)
{
    public ConcurrentQueue<string> Wrong { get; } = new();

    /// <summary>Those that asked with an id, and whether any answer ever differed between what the first home has and what nobody has. Without that it isn't known that they look.</summary>
    public ConcurrentDictionary<string, bool> Looked { get; } = new();

    private Task<Answer> SayAsync(Ask ask, Func<string, string> id) => Answers.AskAsync(client, ask.Request(id), ct);

    private void Say(Ask ask, string what) => Wrong.Enqueue($"{ask.Name}: {what}\n      {ask}");

    /// <summary>With the other home's ids, and with what nobody has: the same has to be said. All of them, and one at a time beside the first home's own.</summary>
    public async Task TheirsAsync(Ask ask)
    {
        var ids = ask.Ids;
        if (ids.Count == 0) return;
        Looked.TryAdd(ask.Name, false);
        await OneAsync(ask, _ => true, "their ids");
        if (ids.Count > 1) foreach (var one in ids.Take(8)) await OneAsync(ask, i => i == one, "one of theirs beside ours");
    }

    private async Task OneAsync(Ask ask, Func<string, bool> changed, string what)
    {
        for (var go = 0; ; go++)
        {
            var theirs = await SayAsync(ask, i => changed(i) ? Theirs.IdOf(i) : i);
            var nobodys = await SayAsync(ask, i => changed(i) ? Theirs.NobodysOf(i) : i);
            var (path, body) = ask.With(i => changed(i) ? Theirs.IdOf(i) : i);
            foreach (var leak in Theirs.FoundIn(theirs.Text, path + body)) Say(ask, $"{what}, shows theirs: {leak}");
            if ((int)theirs.Code >= 500) Say(ask, $"{what}: {(int)theirs.Code} {theirs.Text[..Math.Min(200, theirs.Text.Length)]}");
            if (Answers.IsAlike(theirs, nobodys)) return;
            // Something else may have changed meanwhile.
            if (go < 2) continue;
            Say(ask, $"{what}, isn't as if nobody had it: {Answers.Parting(theirs, nobodys)}");
            return;
        }
    }

    /// <summary>With the first home's own: nothing of the other's in it. And it has to differ from what nobody has, or nothing was looked for.</summary>
    public async Task<Answer> OursAsync(Ask ask)
    {
        var ours = await SayAsync(ask, i => i);
        foreach (var leak in Theirs.FoundIn(ours.Text)) Say(ask, $"ours, shows theirs: {leak}");
        if (ask.Ids.Count > 0 && !Looked.GetValueOrDefault(ask.Name))
        {
            var nobodys = await SayAsync(ask, Theirs.NobodysOf);
            if (ours.Code != nobodys.Code || Answers.Steady(ours.Text) != Answers.Steady(ask.Ids.Aggregate(nobodys.Text, (text, id) => text.Replace(Theirs.NobodysOf(id), id, StringComparison.OrdinalIgnoreCase)))) Looked[ask.Name] = true;
        }

        return ours;
    }

    /// <summary>The same home's same question, where the other home has nothing: a sum, a count or an order that the other's rows are in would differ.</summary>
    public async Task AsAloneAsync(Ask ask, Answer ours, HttpClient alone)
    {
        for (var go = 0; ; go++)
        {
            var there = await Answers.AskAsync(alone, ask.Request(i => i), ct);
            if (Answers.IsAlike(ours, there)) return;
            if (go == 2)
            {
                Say(ask, $"ours, isn't as it is without them: {Answers.Parting(ours, there)}");
                return;
            }

            ours = await SayAsync(ask, i => i);
        }
    }
}
