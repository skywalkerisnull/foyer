using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The forms of the page that clears Prospera and puts it back. They work for somebody who hasn't chosen who they are.</summary>
internal static class StartAgainForms
{
    public const string Page = "/prospera/profile/start-again";
    public const string Clear = "/prospera/profile/start-again/clear";

    public static string PutBack(string id) => $"{Page}/{id}/put-back";

    public static void MapStartAgainForms(this IEndpointRouteBuilder app)
    {
        app.MapForm(Clear, Page, ([FromForm] string? phrase, [FromForm(Name = "request_id")] string? request, [FromForm(Name = "latest_id")] string? latest, [FromForm(Name = "kept_days")] int? kept,
            ProsperaApiClient api, CancellationToken ct) => (Task)api.StartAgainAsync(new() { Phrase = phrase ?? "", RequestId = request ?? "", LatestId = latest ?? "", KeptDays = kept ?? 0 }, ct))
            .WithMetadata(new WorksForAnyoneAttribute());
        app.MapForm(PutBack("{id}"), Page, (string id, [FromForm(Name = "request_id")] string? request, [FromForm(Name = "latest_id")] string? latest, [FromForm(Name = "kept_days")] int? kept,
            ProsperaApiClient api, CancellationToken ct) => (Task)api.PutBackAsync(new() { Id = id, RequestId = request ?? "", LatestId = latest ?? "", KeptDays = kept ?? 0 }, ct))
            .WithMetadata(new WorksForAnyoneAttribute());
    }
}

/// <summary>How the pages say what was done to all of Prospera.</summary>
internal static class StartAgainText
{
    /// <summary>"Alex cleared everything in Prospera", or what they put back.</summary>
    public static string Did(StartAgainEvent did) =>
        $"{(did.ByName.Length > 0 ? did.ByName : "Someone")} {(did.Kind == StartAgainKind.PutBack ? "put back what was cleared" : "cleared everything in Prospera")}";

    public static string Time(HouseholdClock clock, Timestamp at) => DayText.Time(clock.Local(at.ToDateTimeOffset()));

    /// <summary>"3 accounts and 1,204 transactions".</summary>
    public static string Held(StartAgainEvent did) => FormattableString.Invariant(
        $"{did.Accounts:N0} {(did.Accounts == 1 ? "account" : "accounts")} and {did.Transactions:N0} {(did.Transactions == 1 ? "transaction" : "transactions")}");
}
