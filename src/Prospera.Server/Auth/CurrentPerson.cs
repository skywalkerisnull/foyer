using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Auth;

/// <summary>Who a token says is calling: its issuer, the subject there, and the name it carries ("" when none).</summary>
public sealed record SignIn(string Issuer, string Subject, string DisplayName)
{
    /// <summary>
    /// The sign-in behind a principal; null when it names no issuer or subject. The subject is <c>oid</c> when present, which
    /// Entra ID keeps the same for a person across apps, otherwise <c>sub</c>.
    /// </summary>
    public static SignIn? From(ClaimsPrincipal user) =>
        Value(user, "iss") is { } issuer && (Value(user, "oid") ?? Value(user, "sub")) is { } subject
            ? new SignIn(issuer, subject, Value(user, "name") ?? "")
            : null;

    private static string? Value(ClaimsPrincipal user, string type) =>
        user.FindFirst(type)?.Value is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}

/// <summary>The household person behind the request being served by the API.</summary>
public sealed class CurrentPerson(IHttpContextAccessor accessor, ProsperaDbContext db)
{
    /// <summary>The caller's sign-in. Refused when the token doesn't say who it is for.</summary>
    public SignIn SignIn =>
        accessor.HttpContext is { } context && SignIn.From(context.User) is { } signIn
            ? signIn
            : throw RpcErrors.PermissionDenied("The access token does not say who it is for.");

    /// <summary>The person linked to the caller's sign-in, tracked by the request's context; null when there is none.</summary>
    public Task<PersonEntity?> GetAsync(CancellationToken ct)
    {
        var (issuer, subject, _) = SignIn;
        return db.People.SingleOrDefaultAsync(p => p.Issuer == issuer && p.Subject == subject, ct);
    }

    /// <summary>The person linked to the caller's sign-in. FAILED_PRECONDITION when there is none.</summary>
    public async Task<PersonEntity> RequireAsync(CancellationToken ct) =>
        await GetAsync(ct) ?? throw RpcErrors.Precondition("Choose which person you are first.");
}
