using Foyer.Tests;

namespace Foyer.IntegrationTests.HomesApart;

public sealed class ByFilter(Services services) : TwoHomes(services, Guard.Filter);

public sealed class ByPolicies(Services services) : TwoHomes(services, Guard.Policies);

/// <summary>
/// The two-home test (step 9 of docs/design/homes-apart.md), for what only looks: each method, page and file there is, found in Foyer itself, asked for the first home about its own things, the other's
/// and nobody's. This is with EF Core's filter alone, and the class below it with PostgreSQL's policies alone.
/// </summary>
public sealed class ReadingByFilterTests(ByFilter homes, ITestOutputHelper output) : ReadingTests(homes, output), IClassFixture<ByFilter>;

public sealed class ReadingByPoliciesTests(ByPolicies homes, ITestOutputHelper output) : ReadingTests(homes, output), IClassFixture<ByPolicies>;

public abstract class ReadingTests(TwoHomes homes, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ParallelOptions AtOnce = new() { MaxDegreeOfParallelism = 6 };

    [Fact]
    public async Task Every_question_of_the_api()
    {
        var (checks, methods) = await AskTheApiAsync(homes, _ => true, Ct);
        output.WriteLine($"{methods.All.Count} methods, {methods.All.Count(m => m.OnlyLooks)} that only look.");
        output.WriteLine("Unknown: " + string.Join(", ", methods.Unknown));
        Report(checks);
    }

    internal static async Task<(Checks Checks, Methods Methods)> AskTheApiAsync(TwoHomes homes, Func<Methods.Method, bool> which, CancellationToken ct)
    {
        var methods = new Methods(homes.Foyer, homes.Own);
        using var api = await homes.ApiAsync(homes.Foyer);
        using var alone = await homes.ApiAsync(homes.Alone);
        var checks = new Checks(api, ct);
        // Twice: what the first answers say is what the second time's questions are made of.
        foreach (var last in (bool[])[false, true])
        {
            await Parallel.ForEachAsync(methods.All.Where(m => m.OnlyLooks && which(m)), AtOnce, async (method, _) =>
            {
                for (var nth = 0; nth < (last ? 12 : 1); nth++)
                {
                    if (nth > 0 && checks.Looked.GetValueOrDefault(method.Name, true)) break;
                    foreach (var ask in methods.For(method, nth))
                    {
                        var ours = await checks.OursAsync(ask);
                        if (ours.IsFine) methods.Learn(method, ours.Text);
                        if (!last) continue;
                        await checks.TheirsAsync(ask, (int)ours.Code == 302);
                        await checks.AsAloneAsync(ask, ours, alone);
                    }
                }
            });
        }

        return (checks, methods);
    }

    [Fact]
    public async Task Every_page_and_file()
    {
        using var pages = new Pages(homes.Foyer, homes.Own, homes.Same);
        using var browser = pages.Known(await homes.Foyer.SignInAsync("Alex"));
        using var alone = await homes.Alone.SignInAsync("Alex");
        var checks = new Checks(browser, Ct);
        var looks = pages.All.Where(a => a.Verb == "GET").ToList();
        await Parallel.ForEachAsync(looks, AtOnce, async (address, _) => { foreach (var ask in pages.Of(address, 0)) await EachAsync(ask); });
        await FollowAsync();
        // Some are only there for a loan, or for what's shared: others are tried until one is.
        for (var nth = 1; nth < 12; nth++)
        {
            var left = looks.Where(a => !checks.Looked.GetValueOrDefault(a.Name, true)).ToList();
            await Parallel.ForEachAsync(left, AtOnce, async (address, _) => { foreach (var ask in pages.Of(address, nth).Where(a => a.Ids.Count > 0)) await EachAsync(ask); });
        }

        await FollowAsync();

        output.WriteLine($"{pages.All.Count} addresses, {looks.Count} that only look; {pages.Forms.Count} forms.");
        output.WriteLine("Not asked: " + string.Join(", ", looks.Where(l => !pages.Asked.ContainsKey(l.Name)).Select(l => l.Name)));
        Report(checks);

        async Task FollowAsync()
        {
            while (!pages.Links.IsEmpty)
            {
                var now = new List<Ask>();
                while (pages.Links.TryDequeue(out var link)) now.Add(link);
                await Parallel.ForEachAsync(now, AtOnce, async (ask, _) => await EachAsync(ask));
            }
        }

        async Task EachAsync(Ask ask)
        {
            var ours = await checks.OursAsync(ask);
            if (ours.Kind == "text/html") pages.Read(ask.With(i => i).Path, ours.Text);
            await checks.TheirsAsync(ask, (int)ours.Code == 302);
            await checks.AsAloneAsync(ask, ours, alone);
        }
    }

    [Fact]
    public async Task Every_tool_that_only_looks()
    {
        using var assistant = Tools.Speaks(await homes.AssistantAsync(homes.Foyer));
        using var alone = Tools.Speaks(await homes.AssistantAsync(homes.Alone));
        var tools = await Tools.OfAsync(assistant, homes.Own, Ct);
        var checks = new Checks(assistant, Ct);
        var looks = tools.All.Where(t => t.OnlyLooks).ToList();
        await Parallel.ForEachAsync(looks, AtOnce, async (tool, _) =>
        {
            for (var nth = 0; nth < 12 && (nth == 0 || !checks.Looked.GetValueOrDefault("tool " + tool.Name, true)); nth++)
            {
                foreach (var ask in tools.Of(tool, nth))
                {
                    var ours = await checks.OursAsync(ask);
                    await checks.TheirsAsync(ask, (int)ours.Code == 302);
                    await checks.AsAloneAsync(ask, ours, alone);
                }
            }
        });
        output.WriteLine($"{tools.All.Count} tools, {looks.Count} that only look.");
        output.WriteLine("Unknown: " + string.Join(", ", tools.Unknown));
        Report(checks);
    }

    private void Report(Checks checks)
    {
        foreach (var (name, _) in checks.Looked.Where(l => !l.Value).OrderBy(l => l.Key)) output.WriteLine($"NEVER {name}: {checks.Told.GetValueOrDefault(name)}");
        output.WriteLine("Slow: " + string.Join(", ", checks.Slow.Distinct()));
        foreach (var said in homes.Said.Distinct().Take(40)) output.WriteLine("SAID " + said);
        foreach (var failed in homes.Failed.DistinctBy(f => f[..Math.Min(f.Length, 250)]).Take(25)) output.WriteLine("FAILED " + failed);
        foreach (var wrong in checks.Wrong) output.WriteLine("WRONG " + wrong);
        Assert.Empty(checks.Wrong);
        Assert.Empty(homes.Said);
    }
}
