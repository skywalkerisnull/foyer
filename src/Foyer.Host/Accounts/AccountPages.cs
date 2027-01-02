using System.Globalization;
using System.Text.Json;
using Foyer.Host.Components.SigningIn;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// Somebody's own account (docs/design/accounts.md, "Your account"): their ways in. It goes by the account's session in this browser, and not by what anyone is in a home. Each address asks for that
/// session, and whether it still stands.
/// </summary>
internal static class AccountPages
{
    public const string Policy = "foyer.account", Account = SignInPages.AccountPage, Add = Account + "/add", Passkeys = Account + "/passkeys", Ask = Account + "/ask";

    private const string Token = "__RequestVerificationToken";
    private const string Item = "foyer.account.who";

    /// <summary>Who it is, found by the filter below.</summary>
    private static (SessionEntity Session, Account Account) Who(this HttpContext http) => ((SessionEntity, Account))http.Items[Item]!;

    public static void MapAccount(this WebApplication app)
    {
        var pages = app.MapStrict(Ask);
        pages.RequireAuthorization(Policy).WithMetadata(new BeforeSayingWhoAttribute());
        pages.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (await http.RequestServices.GetRequiredService<AccountSessions>().OfAsync(http, http.RequestAborted) is not { } who)
            {
                // Ended, from another device perhaps.
                await http.SignOutAsync(AccountSessions.Scheme);
                return Results.LocalRedirect(SignInPages.SignIn + "?to=" + Uri.EscapeDataString(Account));
            }

            http.Items[Item] = who;
            return await next(context);
        });

        pages.MapGet(Account, async (HttpContext http, AccountsDbContext db, IZones zones, TimeProvider clock, CancellationToken ct) =>
        {
            var (_, account) = http.Who();
            var zone = await zones.OfAsync(account.Subject, ct);
            var ways = await db.Passkeys.AsNoTracking().Where(p => p.AccountId == account.Id).OrderBy(p => p.MadeAt).Select(p => new { p.Id, p.Name, p.UsedAt }).ToListAsync(ct);
            return StrictPages.Page<YourAccount>(new { account.Username, Ways = (IReadOnlyList<WayIn>)[.. ways.Select(w => new WayIn(WebEncoders.Base64UrlEncode(w.Id), w.Name ?? Unnamed, Used(w.UsedAt, zone, clock.GetUtcNow())))] });
        });

        pages.MapGet(Passkeys + "/{id}", async (string id, string? wrong, HttpContext http, AccountsDbContext db, CancellationToken ct) =>
            await NameAsync(db, http, id, ct) is { } name ? StrictPages.Page<OneWay>(new { Id = id, Name = name, Only = await IsOnlyAsync(db, http, ct), Wrong = wrong is not null }) : Results.LocalRedirect(Account));
        pages.MapPost(Passkeys + "/{id}", async (string id, [FromForm(Name = Token)] string? _, [FromForm] string? name, HttpContext http, AccountsDbContext db, CancellationToken ct) =>
        {
            if (name?.Trim() is not { Length: > 0 and <= AccountRules.NameMax } said) return Results.LocalRedirect($"{Passkeys}/{Uri.EscapeDataString(id)}?wrong=1");
            var (key, whose) = (Read(id), http.Who().Account.Id);
            await db.Passkeys.Where(p => p.Id == key && p.AccountId == whose).ExecuteUpdateAsync(p => p.SetProperty(x => x.Name, said), ct);
            return Results.LocalRedirect(Account);
        });

        // What the browser is to ask their passkey, for the one thing they're about to do.
        pages.MapPost(Ask, async ([FromForm(Name = Token)] string? _, [FromForm] string? what, HttpContext http, Passkeys passkeys) =>
            what is { Length: > 0 and < 2000 } ? Results.Content(await passkeys.AskAgainAsync(http, http.Who().Account, What(http, what)), "application/json") : Results.BadRequest());

        pages.MapGet(Add, (string? wrong, HttpContext http) => StrictPages.Page<BeforeAdding>(new { http.Who().Account.Name, Wrong = wrong is not null, Asks = Asks(http, Act.AddWay) }));
        pages.MapPost(Add, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, HttpContext http, Passkeys passkeys, CancellationToken ct) =>
        {
            if (!await IsThemAsync(http, passkeys, Act.AddWay, Adding, answer, ct)) return Results.LocalRedirect(Add + "?wrong=1");
            // Only now does this browser get what a passkey can be made from.
            return StrictPages.Page<AddPasskey>(new { Device = DeviceKind.Of(http.Request), Options = await passkeys.AskToMakeAsync(http, http.Who().Account) });
        });
        pages.MapPost(Passkeys, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, HttpContext http, Passkeys passkeys, AccountManager accounts, AccountsDbContext db, CancellationToken ct) =>
        {
            // Followed by this request's context, as it's about to be changed.
            if (answer is not { Length: > 0 and < SignInPages.MostAnswer } || await accounts.FindByIdAsync(http.Who().Account.Id.ToString()) is not { } account) return Results.LocalRedirect(Add + "?wrong=1");
            var names = await db.Passkeys.Where(p => p.AccountId == account.Id && p.Name != null).Select(p => p.Name!).ToListAsync(ct);
            return Results.LocalRedirect(await passkeys.AddAsync(http, account, answer, NewName(answer, DeviceKind.Of(http.Request), names), ct) ? Account : Add + "?wrong=1");
        });

        pages.MapGet(Passkeys + "/{id}/remove", async (string id, string? wrong, HttpContext http, AccountsDbContext db, CancellationToken ct) =>
            await NameAsync(db, http, id, ct) is not { } name ? Results.LocalRedirect(Account) : await IsOnlyAsync(db, http, ct) ? Results.LocalRedirect($"{Passkeys}/{Uri.EscapeDataString(id)}")
                : StrictPages.Page<BeforeRemoving>(new { Id = id, Way = name, http.Who().Account.Name, Wrong = wrong is not null, Asks = Asks(http, Act.RemoveWay) }));
        pages.MapPost(Passkeys + "/{id}/remove", async (string id, [FromForm(Name = Token)] string? _, [FromForm] string? answer, HttpContext http, Passkeys passkeys, AccountSessions sessions, KnownDevices devices, AccountsDbContext db, CancellationToken ct) =>
        {
            var (session, account) = http.Who();
            if (Read(id) is not { } key || !await IsThemAsync(http, passkeys, Act.RemoveWay, Removing(id), answer, ct)) return Results.LocalRedirect($"{Passkeys}/{Uri.EscapeDataString(id)}/remove?wrong=1");
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await passkeys.RemoveAsync(account, key, ct)) return Results.LocalRedirect(Account);
            // Whoever has the lost phone is out as well, and here they stay in.
            await sessions.EndOthersAsync(account, session.Id, ct);
            await devices.ForgetOthersAsync(http, account, ct);
            await transaction.CommitAsync(ct);
            return Results.LocalRedirect(Account);
        });
    }

    internal const string Adding = "add";
    internal static string Removing(string id) => "remove " + id;

    /// <summary>For this session and this thing alone: an answer given for one is no good for another.</summary>
    private static string What(HttpContext http, string what) => http.Who().Session.Id.ToString("N") + " " + what;

    private static bool Asks(HttpContext http, Act act) => AskAgain.Asks(act, http.Who().Session, http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());

    private static async Task<bool> IsThemAsync(HttpContext http, Passkeys passkeys, Act act, string what, string? answer, CancellationToken ct) =>
        !Asks(http, act) || (answer is { Length: > 0 and < SignInPages.MostAnswer } && await passkeys.IsStillAsync(http, http.Who().Account, What(http, what), answer, ct));

    private const string Unnamed = "A passkey";

    private static byte[]? Read(string id)
    {
        try
        {
            return id.Length is > 0 and < 1500 ? WebEncoders.Base64UrlDecode(id) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>What they call one of their own. Null for anybody else's.</summary>
    private static async Task<string?> NameAsync(AccountsDbContext db, HttpContext http, string id, CancellationToken ct)
    {
        var (key, whose) = (Read(id), http.Who().Account.Id);
        return await db.Passkeys.Where(p => p.Id == key && p.AccountId == whose).Select(p => p.Name ?? Unnamed).FirstOrDefaultAsync(ct);
    }

    private static async Task<bool> IsOnlyAsync(AccountsDbContext db, HttpContext http, CancellationToken ct)
    {
        var whose = http.Who().Account.Id;
        return await db.Passkeys.CountAsync(p => p.AccountId == whose, ct) < 2;
    }

    /// <summary>After this device, or not when it was made on another by a square code. Numbered when they have one called that.</summary>
    internal static string NewName(string answer, DeviceKind here, IReadOnlyCollection<string> taken)
    {
        var elsewhere = false;
        try
        {
            using var said = JsonDocument.Parse(answer);
            elsewhere = said.RootElement.ValueKind == JsonValueKind.Object && said.RootElement.TryGetProperty("authenticatorAttachment", out var at) && at.ValueKind == JsonValueKind.String && at.GetString() == "cross-platform";
        }
        catch (JsonException)
        {
            // It's refused where it's checked.
        }

        var name = elsewhere ? "Another device" : here.Name;
        for (var n = 1; ; n++)
        {
            var one = n == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{name} {n}");
            if (!taken.Contains(one, StringComparer.OrdinalIgnoreCase)) return one;
        }
    }

    internal static string Used(DateTimeOffset? at, TimeZoneInfo zone, DateTimeOffset now)
    {
        if (at is not { } used) return "Not used yet";
        var (day, today) = (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(used, zone).DateTime), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));
        return day == today ? "Used today" : "Used " + day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);
    }
}

/// <summary>One of somebody's ways in, as their page shows it.</summary>
public sealed record WayIn(string Id, string Name, string Used);
