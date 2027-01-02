using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.Tests;

/// <summary>
/// WebKit keeps no secure cookie for http://localhost, nor one named "__Host-" that isn't secure. So a test that has it signed in with Chromium's cookies gives them other names, and the server under test takes those
/// as the real ones. It's only ever in a test's own server.
/// </summary>
internal sealed class PlainCookies : IStartupFilter
{
    private const string Real = "__Host-foyer.", Plain = "plain-foyer.";

    public static string Name(string name) => name.Replace(Real, Plain, StringComparison.Ordinal);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((HttpContext context, RequestDelegate then) =>
        {
            if (context.Request.Headers.Cookie.ToString() is var sent && sent.Contains(Plain, StringComparison.Ordinal)) context.Request.Headers.Cookie = sent.Replace(Plain, Real, StringComparison.Ordinal);
            return then(context);
        });
        next(app);
    };

    public static void Add(IServiceCollection services) => services.AddSingleton<IStartupFilter, PlainCookies>();
}
