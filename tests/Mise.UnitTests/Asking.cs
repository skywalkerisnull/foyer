using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Mise.UnitTests;

/// <summary>Somebody asking for a page, with settings of a test's own and what their screen remembers.</summary>
internal static class Asking
{
    public static HttpContext With(ISettings settings, string? cookie = null, string? value = null) => With(settings, DayOfWeek.Saturday, cookie, value);

    public static HttpContext With(ISettings settings, DayOfWeek weekStarts, string? cookie = null, string? value = null)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(settings).AddSingleton(Weeks(weekStarts)).BuildServiceProvider() };
        if (cookie is not null && value is not null) http.Request.Headers.Cookie = $"{cookie}={value}";
        return http;
    }

    /// <summary>The day weeks start on, as it's read from the database: in whichever home asks, or else in one begun here.</summary>
    public static Mise.Server.Plans.WeekRule Weeks(DayOfWeek starts = DayOfWeek.Saturday)
    {
        if (Foyer.CurrentHome.IdOrNone is null) Foyer.CurrentHome.Be(Guid.NewGuid());
        return new(Memory(), () => new(starts, 0));
    }

    public static Foyer.HomeMemory Memory() => new(TimeProvider.System, () => 1 << 20, () => TimeSpan.FromMinutes(15));

    public static void AddSettings(this IServiceCollection services, ISettings settings) => services.AddSingleton(settings);
}
