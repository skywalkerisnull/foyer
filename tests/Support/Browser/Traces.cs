using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Playwright;
using Xunit.v3;

[assembly: Foyer.Tests.Traces]

namespace Foyer.Tests;

/// <summary>
/// What the browsers did in a test that failed, when BROWSER_TRACES names a folder: open one with "npx playwright show-trace". A page
/// doesn't say whose it is, so each opened since that test began is there, and one beside it may have opened some of them.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TracesAttribute : BeforeAfterTestAttribute
{
    private static readonly string? Folder = Environment.GetEnvironmentVariable("BROWSER_TRACES") is { Length: > 0 } folder ? folder : null;
    private static readonly ConcurrentDictionary<IBrowserContext, (long At, Task Started)> Open = new();
    private static readonly ConcurrentDictionary<string, long> Began = new();

    /// <summary>Everything from here on that this browser does is kept until its page is closed.</summary>
    public static IBrowser Keep(IBrowser browser)
    {
        if (Folder is not null)
        {
            browser.Context += (_, context) =>
            {
                Open[context] = (Stopwatch.GetTimestamp(), context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true }));
                context.Close += (_, _) => Open.TryRemove(context, out _);
            };
        }

        return browser;
    }

    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (Folder is not null) Began[test.UniqueID] = Stopwatch.GetTimestamp();
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (!Began.TryRemove(test.UniqueID, out var began) || TestContext.Current.TestState?.Result != TestResult.Failed) return;
        var name = string.Concat($"{methodUnderTest.DeclaringType!.Name}.{methodUnderTest.Name}".Take(120));
        Task.Run(() => Task.WhenAll(Open.ToArray().Where(o => o.Value.At >= began).Select((one, n) => SaveAsync(one.Key, one.Value.Started, $"{name}-{test.UniqueID[..6]}-{n + 1}.zip")))).Wait(TimeSpan.FromSeconds(30));
    }

    private static async Task SaveAsync(IBrowserContext context, Task started, string name)
    {
        try
        {
            await started;
            // Stopped and begun again: a test beside this one may fail yet.
            await context.Tracing.StopAsync(new() { Path = Path.Combine(Folder!, name) });
            await context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true });
        }
        catch (PlaywrightException)
        {
            // Its test ended just now.
        }
    }
}
