using System.Globalization;
using Microsoft.AspNetCore.Authentication;

namespace Prospera.Server.Auth;

/// <summary>A browser session lasts as long as the tokens it was made from, and never more than 12 hours (IDN-013).</summary>
internal static class SessionLifetime
{
    public static readonly TimeSpan Longest = TimeSpan.FromHours(12);

    /// <summary>
    /// Sets when the session ends, and drops everything the provider sent that the session doesn't use: a refresh token
    /// above all. The access token calls the API and the id token signs out at the provider.
    /// </summary>
    public static void Apply(AuthenticationProperties properties, DateTimeOffset now)
    {
        var accessTokenEnds = DateTimeOffset.TryParse(properties.GetTokenValue("expires_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? at : (DateTimeOffset?)null;
        properties.ExpiresUtc = EndsAt(now, properties.ExpiresUtc, accessTokenEnds);
        properties.AllowRefresh = false;
        properties.StoreTokens([.. properties.GetTokens().Where(t => t.Name is "access_token" or "id_token")]);
    }

    /// <summary>The earliest of the token expiries known and 12 hours from now.</summary>
    public static DateTimeOffset EndsAt(DateTimeOffset now, params ReadOnlySpan<DateTimeOffset?> tokenExpiries)
    {
        var ends = now + Longest;
        foreach (var expiry in tokenExpiries)
        {
            if (expiry < ends) ends = expiry.Value;
        }

        return ends;
    }
}
