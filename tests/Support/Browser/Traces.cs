using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Playwright;
using Xunit.v3;

[assembly: Foyer.Tests.Traces]

namespace Foyer.Tests;

/// <summary>
/// What the browsers did in a test that failed, when BROWSER_TRACES names a folder: open one with "npx playwright show-trace". A page
/// doesn't say whose it is, so each opened since that test began and still open is there, and one beside it may have opened some of them.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TracesAttribute : BeforeAfterTestAttribute
{
    private static readonly string? Folder = Environment.GetEnvironmentVariable("BROWSER_TRACES") is { Length: > 0 } folder ? folder : null;
    private static readonly ConcurrentDictionary<IBrowserContext, (long At, Task Started)> Open = new();
    private static readonly ConcurrentDictionary<string, (long At, ConcurrentQueue<string> Closed)> Running = new();
    private static int number;

    /// <summary>Everything from here on that this browser does is kept until its page is closed.</summary>
    public static IBrowser Keep(IBrowser browser)
    {
        if (Folder is not null)
        {
            browser.Context += (_, context) =>
            {
                Open[context] = (Stopwatch.GetTimestamp(), context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true }));
                context.Close += (_, _) => Open.TryRemove(context, out (long At, Task Started) _);
            };
        }

        return browser;
    }

    /// <summary>For pages that are closed however their test ends: says what they did while they still can.</summary>
    public static async Task BeforeClosingAsync(IBrowserContext context)
    {
        if (TestContext.Current.Test is not { } test || !Running.TryGetValue(test.UniqueID, out var running) || !Open.TryGetValue(context, out var open)) return;
        running.Closed.Enqueue(await SaveAsync(context, open.Started, test.UniqueID));
    }

    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (Folder is not null) Running[test.UniqueID] = (Stopwatch.GetTimestamp(), new());
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (!Running.TryRemove(test.UniqueID, out var running)) return;
        if (TestContext.Current.TestState?.Result != TestResult.Failed)
        {
            foreach (var file in running.Closed) File.Delete(file);
            return;
        }

        var files = Task.Run(() => Task.WhenAll(Open.ToArray().Where(o => o.Value.At >= running.At).Select(o => SaveAsync(o.Key, o.Value.Started, test.UniqueID))));
        if (files.Wait(TimeSpan.FromSeconds(30))) foreach (var file in files.Result) running.Closed.Enqueue(file);
        var name = string.Concat($"{methodUnderTest.DeclaringType!.Name}.{methodUnderTest.Name}".Take(120));
        foreach (var file in running.Closed.Where(File.Exists)) File.Move(file, Path.Combine(Folder!, name + "-" + Path.GetFileName(file)));
    }

    private static async Task<string> SaveAsync(IBrowserContext context, Task started, string test)
    {
        var file = Path.Combine(Folder!, $"{test[..6]}-{Interlocked.Increment(ref number)}.zip");
        try
        {
            await started;
            // Stopped and begun again: a test beside this one may fail yet.
            await context.Tracing.StopAsync(new() { Path = file });
            await context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true });
        }
        catch (PlaywrightException)
        {
            // Its test ended just now.
        }

        return file;
    }
}
