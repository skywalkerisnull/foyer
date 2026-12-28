using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Mise.UnitTests;

/// <summary>Somebody asking for a page, with settings of a test's own and what their screen remembers.</summary>
internal static class Asking
{
    public static HttpContext With(ISettings settings, string? cookie = null, string? value = null) => With(settings, DayOfWeek.Saturday, cookie, value);

    public static HttpContext With(ISettings settings, DayOfWeek weekStarts, string? cookie = null, string? value = null)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(settings).AddSingleton(new Mise.Server.Plans.WeekRule(weekStarts)).BuildServiceProvider() };
        if (cookie is not null && value is not null) http.Request.Headers.Cookie = $"{cookie}={value}";
        return http;
    }

    public static void AddSettings(this IServiceCollection services, ISettings settings) => services.AddSingleton(settings);
}
