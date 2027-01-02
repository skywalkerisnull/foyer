using System.Reflection;
using System.Text.RegularExpressions;
using Foyer.Host;
using Foyer.Host.Home;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>
/// The two-home test for what changes something: every method, form and tool, and all that's done without being asked. PostgreSQL writes down each change to a row of the other home's while the first is
/// asking (<see cref="TwoHomes.TouchedAsync"/>), so nothing has to be compared row by row.
/// </summary>
public sealed class ChangingByFilterTests(ByFilter homes, ITestOutputHelper output) : ChangingTests(homes, output), IClassFixture<ByFilter>;

public sealed class ChangingByPoliciesTests(ByPolicies homes, ITestOutputHelper output) : ChangingTests(homes, output), IClassFixture<ByPolicies>;

public abstract partial class ChangingTests(TwoHomes homes, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ParallelOptions AtOnce = new() { MaxDegreeOfParallelism = 6 };

    /// <summary>What may take with it what the rest is asked about, so it's asked last.</summary>
    [GeneratedRegex("Delete|Remove|Clear|StartAgain|Merge|Leave|Reset|Restore|Finish|Unlink|Discard|Forget|Revoke|Disconnect|PutAway|DELETE|/(delete|remove|clear|merge|finish|unlink|discard|forget|disconnect|start-again)|tool (delete|remove|clear|merge|finish)", RegexOptions.IgnoreCase)]
    private static partial Regex TakesAway();

    [Fact]
    public async Task Every_change()
    {
        List<string> wrong = [];
        using var api = await homes.ApiAsync(homes.Foyer);
        using var assistant = Tools.Speaks(await homes.AssistantAsync(homes.Foyer));
        using var pages = new Pages(homes.Foyer, homes.Own, homes.Same);
        var browser = pages.Known(await homes.Foyer.SignInAsync("Alex"));
        var (byApi, byTool, byForm) = (new Checks(api, Ct), new Checks(assistant, Ct), new Checks(browser, Ct));

        // What's there, so that what's sent is like it; and every form that a page has.
        var methods = new Methods(homes.Foyer, homes.Own);
        await Parallel.ForEachAsync(methods.All.Where(m => m.OnlyLooks), AtOnce, async (method, _) =>
        {
            foreach (var ask in methods.For(method, 0)) if (await Answers.AskAsync(api, ask.Request(i => i), Ct) is { IsFine: true } said) methods.Learn(method, said.Text);
        });
        await Parallel.ForEachAsync(pages.All.Where(a => a.Verb == "GET").SelectMany(a => pages.Of(a, 0)), AtOnce, async (ask, _) => await ReadAsync(ask));
        for (var depth = 0; depth < 3; depth++)
        {
            var links = pages.Links.ToList();
            pages.Links.Clear();
            await Parallel.ForEachAsync(links, AtOnce, async (ask, _) => await ReadAsync(ask));
        }

        pages.Asked.Clear();
        var tools = await Tools.OfAsync(assistant, homes.Own, Ct);
        wrong.AddRange((await homes.TouchedAsync()).Select(t => "Reading: " + t));

        var changes = methods.All.Where(m => !m.OnlyLooks).Select(m => (m.Name, Checks: byApi, Asks: (Func<int, IEnumerable<Ask>>)(nth => methods.For(m, nth))))
            .Concat(tools.All.Where(t => !t.OnlyLooks).Select(t => (Name: "tool " + t.Name, Checks: byTool, Asks: (Func<int, IEnumerable<Ask>>)(nth => tools.Of(t, nth)))))
            .Concat(pages.Forms.ToList().Select(f => (f.Name, Checks: byForm, Asks: (Func<int, IEnumerable<Ask>>)(nth => nth == 0 ? [f] : []))))
            .OrderBy(c => TakesAway().IsMatch(c.Name)).ToList();
        await AskAsync(changes);
        output.WriteLine("Slow: " + string.Join(", ", byApi.Slow.Concat(byTool.Slow).Concat(byForm.Slow).Distinct()));
        var left = pages.All.Where(a => a.Verb != "GET" && !pages.Asked.ContainsKey(a.Name)).OrderBy(a => TakesAway().IsMatch(a.Name)).ToList();
        await AskAsync([.. left.Select(a => (a.Name, byForm, (Func<int, IEnumerable<Ask>>)(nth => pages.Of(a, nth))))]);

        foreach (var (what, unknown) in new[] { ("methods", methods.Unknown), ("tools", tools.Unknown) }) output.WriteLine($"Unknown in {what}: " + string.Join(", ", unknown));
        foreach (var checks in new[] { byApi, byTool, byForm }) foreach (var (name, _) in checks.Looked.Where(l => !l.Value).OrderBy(l => l.Key)) output.WriteLine($"NEVER {name}: {checks.Told.GetValueOrDefault(name)}");
        foreach (var failed in homes.Failed.DistinctBy(f => f[..Math.Min(f.Length, 250)]).Take(40)) output.WriteLine("FAILED " + failed);
        output.WriteLine($"{changes.Count} changes, {left.Count} forms that no page had: " + string.Join(", ", left.Select(l => l.Name)));
        output.WriteLine("Not asked: " + string.Join(", ", pages.All.Where(a => a.Verb != "GET" && !pages.Asked.ContainsKey(a.Name)).Select(a => a.Name)));
        wrong.AddRange(byApi.Wrong.Concat(byTool.Wrong).Concat(byForm.Wrong).Concat(homes.Said.Distinct()));
        wrong.AddRange(Known.TakenIds.Except(byApi.Taken.Keys.Concat(byTool.Taken.Keys)).Select(n => $"{n} no longer says an id is taken: take it off Known.TakenIds"));
        foreach (var one in wrong) output.WriteLine("WRONG " + one);
        Assert.Empty(wrong);

        async Task ReadAsync(Ask ask)
        {
            var said = await Answers.AskAsync(browser, ask.Request(i => i), Ct);
            if (said.Kind == "text/html") pages.Read(ask.With(i => i).Path, said.Text);
        }

        // First everything about theirs, which changes nothing, and then all about the first home's own. Some again about other things, if what was asked about wasn't what such a change is for.
        async Task AskAsync(List<(string Name, Checks Checks, Func<int, IEnumerable<Ask>> Asks)> changes)
        {
            for (var nth = 0; nth < 3; nth++)
            {
                var now = changes.Where(c => nth == 0 || !c.Checks.Looked.GetValueOrDefault(c.Name, true)).SelectMany(c => c.Asks(nth).Select(a => (c.Checks, Ask: a))).ToList();
                foreach (var some in now.Chunk(24))
                {
                    await Parallel.ForEachAsync(some, AtOnce, async (one, _) => await one.Checks.TheirsAsync(one.Ask));
                    if (await homes.TouchedAsync() is not { Count: > 0 } touched) continue;
                    // Which of them it was.
                    var before = wrong.Count;
                    foreach (var (checks, ask) in some)
                    {
                        await checks.TheirsAsync(ask);
                        wrong.AddRange((await homes.TouchedAsync()).Select(t => $"{ask}, asked with theirs: {t}"));
                    }

                    if (wrong.Count == before) wrong.AddRange(touched.Select(t => $"One of {string.Join(", ", some.Select(o => o.Ask.Name))}, asked with theirs: {t}"));
                }

                foreach (var some in now.Chunk(24))
                {
                    await Parallel.ForEachAsync(some, AtOnce, async (one, _) => await one.Checks.OursAsync(one.Ask));
                    // One of them signs out.
                    if (!(await Answers.AskAsync(browser, new Ask("", "GET", "/").Request(i => i), Ct)).IsFine) output.WriteLine("No longer let in after " + string.Join(", ", some.Select(o => o.Ask.Name)));
                    else if ((await browser.GetAsync(new Uri("/", UriKind.Relative), Ct)).Headers.Location is { IsAbsoluteUri: true }) await homes.Foyer.SignInAsync("Alex", on: browser);
                    wrong.AddRange((await homes.TouchedAsync()).Select(t => $"One of {string.Join(", ", some.Select(o => o.Ask.Name))}, asked with ours: {t}"));
                }
            }
        }
    }

    /// <summary>All that Foyer does without being asked, done for the first home and for none, with everything due.</summary>
    [Fact]
    public async Task What_is_done_unasked()
    {
        List<string> wrong = [];
        List<string> ran = [];
        using var all = homes.Foyer.Front.Services.CreateScope();
        foreach (var (part, name) in all.ServiceProvider.GetServices<IDueWork>().Select(w => (w.Part, w.Name)).ToList())
        {
            await using var scope = homes.Foyer.Front.Services.CreateAsyncScope();
            var one = scope.ServiceProvider.GetServices<IDueWork>().First(w => (w.Part, w.Name) == (part, name));
            await DoAsync($"{part}/{name}", one.OfInstallation, () => one.RunAsync(new Moments(DateTimeOffset.UtcNow), Ct));
        }

        // What a part still does by a loop of its own begins with everything that's due.
        foreach (var type in MadeUpHome.Real().Select(m => m.GetType().Assembly).Append(typeof(FoyerApp).Assembly).SelectMany(a => a.GetReferencedAssemblies().Where(r => r.Name!.StartsWith("Feeding", StringComparison.Ordinal)).Select(Assembly.Load).Prepend(a)).Distinct()
            .SelectMany(a => a.GetTypes()).Where(t => t.IsSubclassOf(typeof(BackgroundService)) && !t.IsAbstract && !Whose.NeverStarted.Contains(t.Name)).OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            await DoAsync(type.Name, false, async () =>
            {
                using var its = (BackgroundService)ActivatorUtilities.CreateInstance(homes.Foyer.Front.Services, type);
                await its.StartAsync(Ct);
                if (its.ExecuteTask is { } going) await Task.WhenAny(going, Task.Delay(TimeSpan.FromSeconds(2), Ct));
                await its.StopAsync(Ct);
            });
        }

        async Task DoAsync(string name, bool ofNone, Func<Task> run)
        {
            using var here = ofNone ? CurrentHome.None() : CurrentHome.Be(homes.First);
            try
            {
                await run();
                ran.Add(name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                wrong.Add($"{name}: {ex.GetType().Name} {ex.Message}");
            }

            wrong.AddRange((await homes.TouchedAsync()).Select(t => $"{name}: {t}"));
        }

        foreach (var (endpoint, notice) in homes.Foyer.Pushes.Sent)
            if (Theirs.FoundIn(endpoint + System.Text.Json.JsonSerializer.Serialize(notice)).Any()) wrong.Add($"A notice to {endpoint}: {notice}");
        output.WriteLine($"{ran.Count} kinds of work, {homes.Foyer.Pushes.Sent.Count} notices: " + string.Join(", ", ran));
        foreach (var failed in homes.Failed.DistinctBy(f => f[..Math.Min(f.Length, 250)]).Take(25)) output.WriteLine("FAILED " + failed);
        wrong.AddRange(homes.Said.Distinct());
        foreach (var one in wrong) output.WriteLine("WRONG " + one);
        Assert.Empty(wrong);
    }
}
