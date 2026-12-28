using Microsoft.Playwright;

namespace Foyer.Tests;

internal static class Waiting
{
    /// <summary>
    /// Waits until <paramref name="check"/> gives true, for one that has to await something: what a phone has saved, or its service worker.
    /// Never Playwright's WaitForFunctionAsync for those: it takes the promise itself for a yes, and doesn't wait.
    /// </summary>
    public static async Task UntilAsync(this IPage page, string check, object? arg = null)
    {
        for (var tries = 0; !await HoldsAsync(); tries++)
        {
            Assert.True(tries < 225, "Still not true after 45 seconds: " + check); // a full run is busy: saving the offline copy can take a while
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        async Task<bool> HoldsAsync()
        {
            try { return await page.EvaluateAsync<bool>(check, arg); }
            catch (PlaywrightException e) when (e.Message.Contains("Execution context was destroyed", StringComparison.Ordinal)) { return false; } // the page is reloading: ask the next one
        }
    }
}
