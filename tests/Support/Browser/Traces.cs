using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Playwright;
using Xunit.v3;

[assembly: Foyer.Tests.Traces]

namespace Foyer.Tests;

/// <summary>
/// What the browsers did in a test that failed, when BROWSER_TRACES names a folder: open one with "npx playwright show-trace". Each test
/// beside it that had a page open at that moment leaves one too, as a page doesn't say whose it is.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TracesAttribute : BeforeAfterTestAttribute
{
    private static readonly string? Folder = Environment.GetEnvironmentVariable("BROWSER_TRACES") is { Length: > 0 } folder ? folder : null;
    private static readonly ConcurrentDictionary<IBrowserContext, Task> Open = new();

    /// <summary>Everything from here on that this browser does is kept until its page is closed.</summary>
    public static IBrowser Keep(IBrowser browser)
    {
        if (Folder is not null)
        {
            browser.Context += (_, context) =>
            {
                Open[context] = context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true });
                context.Close += (_, _) => Open.TryRemove(context, out Task? _);
            };
        }

        return browser;
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (Folder is null || TestContext.Current.TestState?.Result != TestResult.Failed) return;
        var name = string.Concat($"{methodUnderTest.DeclaringType!.Name}.{methodUnderTest.Name}".Take(120));
        Task.Run(() => Task.WhenAll(Open.ToArray().Select((one, n) => SaveAsync(one.Key, one.Value, $"{name}-{test.UniqueID[..6]}-{n + 1}.zip")))).Wait(TimeSpan.FromSeconds(30));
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
