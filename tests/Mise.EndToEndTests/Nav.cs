using Microsoft.Playwright;

namespace Mise.EndToEndTests;

internal static class Nav
{
    /// <summary>One of Mise's tabs in the shell.</summary>
    public static ILocator MainNav(IPage page, string link) =>
        page.GetByRole(AriaRole.Navigation, new() { Name = "Mise" })
            .GetByRole(AriaRole.Link, new() { Name = link });
}
