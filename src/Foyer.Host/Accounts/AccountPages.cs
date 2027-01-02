using System.Globalization;
using System.Text.Json;
using Foyer.Host.Auth;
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
    public const string Policy = "foyer.account", Account = SignInPages.AccountPage, Add = Account + "/add", Passkeys = Account + "/passkeys", Ask = Account + "/ask",
        Password = Account + "/password", ChangePassword = Password + "/change", NewPassword = Password + "/new", Username = Account + "/username", Still = Account + "/still-you";

    internal const string GoingOn = "go on";

    private const string Token = "__RequestVerificationToken";
    private const string Item = "foyer.account.who";

    /// <summary>Who it is, found by the filter below.</summary>
    internal static (SessionEntity Session, Account Account) Who(this HttpContext http) => ((SessionEntity, Account))http.Items[Item]!;

    public static void MapAccount(this WebApplication app)
    {
        var pages = app.MapStrict(Ask);
        pages.RequireAuthorization(Policy).WithMetadata(new BeforeSayingWhoAttribute());
        pages.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (await http.RequestServices.GetRequiredService<AccountSessions>().OfAsync(http, http.RequestAborted) is not { } who)
            {
                // Only for now: somebody is getting back in with a code from paper. Theirs again afterwards, if they don't finish or say that it's still theirs.
                if (await http.RequestServices.GetRequiredService<AccountSessions>().KeptOutAsync(http, http.RequestAborted) is { } lasts) return SignInPages.Wait(http, new(Waits.BeingRecovered, lasts, 0, false), Account);
                // Ended, from another device perhaps.
                await http.SignOutAsync(AccountSessions.Scheme);
                return Results.LocalRedirect(SignInPages.SignIn + "?to=" + Uri.EscapeDataString(Account));
            }

            try
            {
                if (!await http.RequestServices.GetRequiredService<LetBackIn>().SettleAsync(who.Account, http.RequestAborted))
                {
                    await http.SignOutAsync(AccountSessions.Scheme);
                    return Results.LocalRedirect(SignInPages.SignIn);
                }
            }
            catch (LetBackIn.NotYetException e)
            {
                return SignInPages.Wait(http, new(Waits.ForWhoeverLetThemIn, e.Lasts, 0, false), Account);
            }

            // The question "is it still you?" goes with any of them that asks it.
            if (Before(who.Session, who.Account) is { } first && !http.Request.Path.StartsWithSegments(first) && !(first == Password && http.Request.Path == Ask)) return Results.LocalRedirect(first);
            // Leave to choose a password is for its own pages. Anywhere else of these they've gone on to something else, and it's over.
            if (http.Request.Cookies.ContainsKey(ClosedCookies.Name(NewPasswords.Cookie)) && !http.Request.Path.StartsWithSegments(NewPassword) && !http.Request.Path.StartsWithSegments(AgainPages.Password)) NewPasswords.Forget(http);
            http.Items[Item] = who;
            return await next(context);
        });

        MapSignedIn(pages);
        MapStill(pages);
        pages.MapCodes();
        pages.MapAgain();
        if (app.Services.GetRequiredService<LetBackIn.Offer>().Yes) pages.MapLetIn();
        MapPassword(pages);
        MapUsername(pages);
        pages.MapGet(Account, async (HttpContext http, AccountsDbContext db, Attempts attempts, IZones zones, TimeProvider clock, CancellationToken ct) =>
        {
            var (_, account) = http.Who();
            return StrictPages.Page<YourAccount>(new { account.Username, PaperUsed = account.RecoveryLeft is not null, HasPassword = account.PasswordHash is not null, PasswordIsNew = await NewPasswordAsync(db, zones, clock, account, ct), Held = account.PasswordHash is not null && await attempts.IsHeldAsync(account, ct), Codes = await db.RecoveryCodes.CountAsync(c => c.AccountId == account.Id && c.UsedAt == null, ct), Ways = await WaysAsync(db, zones, clock, account, ct) });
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

        pages.MapGet(Add, async (string? wrong, HttpContext http, CancellationToken ct) => StrictPages.Page<BeforeAdding>(new { By = await StillAsync(http, Act.AddWay, wrong, ct) }));
        pages.MapPost(Add, async ([FromForm(Name = Token)] string? _, HttpContext http, Passkeys passkeys, CancellationToken ct) =>
        {
            if (!await IsThemAsync(http, Act.AddWay, Adding, ct)) return Results.LocalRedirect(Add + "?wrong=1");
            var account = http.Who().Account;
            // Only now does this browser get what a passkey can be made from.
            return StrictPages.Page<AddPasskey>(new { Device = DeviceKind.Of(http.Request), Options = await passkeys.AskToMakeAsync(http, account), MayPassword = account.PasswordHash is null });
        });
        pages.MapPost(Passkeys, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, HttpContext http, CancellationToken ct) => Results.LocalRedirect(await AddPasskeyAsync(http, answer, ct) is null ? Add + "?wrong=1" : Account));

        pages.MapGet(Passkeys + "/{id}/remove", async (string id, string? wrong, HttpContext http, AccountsDbContext db, CancellationToken ct) =>
            await NameAsync(db, http, id, ct) is not { } name ? Results.LocalRedirect(Account) : await IsOnlyAsync(db, http, ct) ? Results.LocalRedirect($"{Passkeys}/{Uri.EscapeDataString(id)}")
                : StrictPages.Page<BeforeRemoving>(new { Action = $"{Passkeys}/{id}/remove", What = Removing(id), Way = name, By = await StillAsync(http, Act.RemoveWay, wrong, ct) }));
        pages.MapPost(Passkeys + "/{id}/remove", async (string id, [FromForm(Name = Token)] string? _, HttpContext http, CancellationToken ct) =>
        {
            if (Read(id) is not { } key || !await IsThemAsync(http, Act.RemoveWay, Removing(id), ct)) return Results.LocalRedirect($"{Passkeys}/{Uri.EscapeDataString(id)}/remove?wrong=1");
            await RemovePasskeyAsync(http, key, ct);
            return Results.LocalRedirect(Account);
        });
    }

    /// <summary>The passkey their browser has just made. The session is looked at once more with the account held: one that ended since the request began adds nothing. Its id, or null.</summary>
    internal static async Task<byte[]?> AddPasskeyAsync(HttpContext http, string? answer, CancellationToken ct)
    {
        var services = http.RequestServices;
        var db = services.GetRequiredService<AccountsDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (answer is not { Length: > 0 and < SignInPages.MostAnswer } || await services.GetRequiredService<AccountSessions>().HoldAsync(http.Who().Session, ct) is null
            // Followed by this request's context, as it's about to be changed.
            || await services.GetRequiredService<AccountManager>().FindByIdAsync(http.Who().Account.Id.ToString()) is not { } account) return null;
        var names = await db.Passkeys.Where(p => p.AccountId == account.Id && p.Name != null).Select(p => p.Name!).ToListAsync(ct);
        var id = await services.GetRequiredService<Passkeys>().AddAsync(http, account, answer, NewName(answer, DeviceKind.Of(http.Request), names), ct);
        if (id is null) return null;
        await services.GetRequiredService<Recovery>().MarkAsync(account.Id, id, ct);
        await transaction.CommitAsync(ct);
        return id;
    }

    /// <summary>One of theirs goes, and whoever has the lost phone is out as well. Here they stay in.</summary>
    internal static async Task RemovePasskeyAsync(HttpContext http, byte[] key, CancellationToken ct)
    {
        var (services, (session, account)) = (http.RequestServices, http.Who());
        var (db, sessions) = (services.GetRequiredService<AccountsDbContext>(), services.GetRequiredService<AccountSessions>());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await sessions.HoldAsync(session, ct) is null || !await services.GetRequiredService<Passkeys>().RemoveAsync(account, key, ct)) return;
        await sessions.OthersOutAsync(http, account, session.Id, ct);
        await transaction.CommitAsync(ct);
        await sessions.SayAsync(account);
    }

    /// <summary>What they chose, with their app's first numbers: the same. False when the numbers weren't right, or the session is over.</summary>
    internal static async Task<bool> SavePasswordAsync(HttpContext http, NewPasswords.Chosen chosen, string? numbers, CancellationToken ct)
    {
        var (services, (session, seen)) = (http.RequestServices, http.Who());
        var (db, sessions) = (services.GetRequiredService<AccountsDbContext>(), services.GetRequiredService<AccountSessions>());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await sessions.HoldAsync(session, ct) is not { } now || await services.GetRequiredService<AccountManager>().FindByIdAsync(seen.Id.ToString()) is not { } account
            || !await services.GetRequiredService<NewPasswords>().SaveAsync(account, chosen, numbers, ct)) return false;
        // Whoever knew the old one is out as well, and here they stay in.
        if (now.PasswordHash is not null) await sessions.OthersOutAsync(http, account, session.Id, ct);
        await transaction.CommitAsync(ct);
        await sessions.SayAsync(account);
        return true;
    }

    /// <summary>Their passkeys, and when each was last used.</summary>
    internal static async Task<IReadOnlyList<WayIn>> WaysAsync(AccountsDbContext db, IZones zones, TimeProvider clock, Account account, CancellationToken ct)
    {
        var zone = await zones.OfAsync(account.Subject, ct);
        var ways = await db.Passkeys.AsNoTracking().Where(p => p.AccountId == account.Id).OrderBy(p => p.MadeAt).Select(p => new { p.Id, p.Name, p.UsedAt, p.MadeAt }).ToListAsync(ct);
        return [.. ways.Select(w => new WayIn(WebEncoders.Base64UrlEncode(w.Id), w.Name ?? Unnamed, Used(w.UsedAt, zone, clock.GetUtcNow()), New(w.MadeAt, account, zone, clock.GetUtcNow())))];
    }

    /// <summary>When a way in was added, for two weeks: whoever's account it is may not have been the one who did. Null for what came with the account, and after that.</summary>
    private static string? New(DateTimeOffset at, Account account, TimeZoneInfo zone, DateTimeOffset now) =>
        at < now.AddDays(-14) || at < account.MadeAt.AddHours(1) ? null : "Added" + Used(at, zone, now)["Used".Length..];

    /// <summary>The same of their password, which has its app's date.</summary>
    private static async Task<string?> NewPasswordAsync(AccountsDbContext db, IZones zones, TimeProvider clock, Account account, CancellationToken ct) => account.PasswordHash is null ? null
        : await db.AuthenticatorKeys.Where(k => k.AccountId == account.Id).Select(k => (DateTimeOffset?)k.MadeAt).FirstOrDefaultAsync(ct) is { } at ? New(at, account, await zones.OfAsync(account.Subject, ct), clock.GetUtcNow()) : null;

    /// <summary>What this one has to do before anything else here, or anywhere in Foyer: the address it's at, and those under it. Null when there's nothing.</summary>
    internal static string? Before(SessionEntity session, Account account) => session.Methods.Contains(AccountSessions.Recovered) ? AgainPages.Again
        : account.NeedsCodes ? CodesPages.Codes
        : account.RecoveredAt is not null ? AgainPages.Lost
        : account.PasswordSays == PasswordSays.Stolen && session.Methods.Contains("pwd") ? Password : null;

    internal const string Adding = "add";
    internal static string Removing(string id) => "remove " + id;

    /// <summary>For this session and this thing alone: an answer given for one is no good for another.</summary>
    private static string What(HttpContext http, string what) => http.Who().Session.Id.ToString("N") + " " + what;

    internal const string Changing = "password", Dropping = "remove password";
    internal static string Renaming(string to) => "username " + to;

    internal static string Whose(SessionEntity session) => "account " + session.Id.ToString("N");

    private static async Task<string> UsernameAsync(HttpContext http, Account account, CancellationToken ct) => account.Username ?? await http.RequestServices.GetRequiredService<PaperCodes>().NameAsync(account.Id, ct);

    private static void MapPassword(RouteGroupBuilder pages)
    {
        // Just signed in with the one that has to go. They've shown both halves already, and the app's numbers work once.
        static bool JustNow(HttpContext http, TimeProvider clock) =>
            http.Who() is { Account.PasswordSays: PasswordSays.Stolen, Session: var session } && session.Methods.Contains("pwd") && clock.GetUtcNow() - session.MadeAt < TimeSpan.FromMinutes(10);

        pages.MapGet(Password, async (HttpContext http, AccountsDbContext db, CancellationToken ct) =>
        {
            var account = http.Who().Account;
            return account.PasswordHash is null ? Results.LocalRedirect(Account)
                : StrictPages.Page<YourPassword>(new { Only = !await db.Passkeys.AnyAsync(p => p.AccountId == account.Id, ct), Stolen = account.PasswordSays == PasswordSays.Stolen });
        });
        pages.MapGet(ChangePassword, async (string? wrong, HttpContext http, TimeProvider clock, CancellationToken ct) =>
        {
            var by = await StillAsync(http, Act.AddWay, wrong, ct);
            return StrictPages.Page<BeforeNewPassword>(new { By = by with { Asks = by.Asks && !JustNow(http, clock) } });
        });
        pages.MapPost(ChangePassword, async ([FromForm(Name = Token)] string? _, HttpContext http, NewPasswords passwords, TimeProvider clock, CancellationToken ct) =>
        {
            if (!JustNow(http, clock) && !await IsThemAsync(http, Act.AddWay, Changing, ct)) return Results.LocalRedirect(ChangePassword + "?wrong=1");
            passwords.Begin(http, Whose(http.Who().Session), await UsernameAsync(http, http.Who().Account, ct), NewPasswords.OnAnAccount);
            return Results.LocalRedirect(NewPassword);
        });
        pages.MapPassword(NewPassword, Add, (http, ct) => Task.FromResult<PasswordPages.Chooser?>(new(Whose(http.Who().Session), http.Who().Account.Username ?? "", MayRename: false, MayBegin: false)), async (http, chosen, numbers, ct) => await SavePasswordAsync(http, chosen, numbers, ct) ? Account : null);

        pages.MapGet(Password + "/remove", async (string? wrong, HttpContext http, CancellationToken ct) =>
        {
            var by = await StillAsync(http, Act.RemoveWay, wrong, ct);
            return !by.Password ? Results.LocalRedirect(Account) : !by.Passkey ? Results.LocalRedirect(Password)
                : StrictPages.Page<BeforeRemoving>(new { Action = Password + "/remove", What = Dropping, Way = "your password and its numbers app", By = by });
        });
        pages.MapPost(Password + "/remove", async ([FromForm(Name = Token)] string? _, HttpContext http, NewPasswords passwords, AccountSessions sessions, AccountsDbContext db, CancellationToken ct) =>
        {
            var (session, account) = http.Who();
            if (!await IsThemAsync(http, Act.RemoveWay, Dropping, ct)) return Results.LocalRedirect(Password + "/remove?wrong=1");
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await sessions.HoldAsync(session, ct) is null || !await passwords.RemoveAsync(account, ct)) return Results.LocalRedirect(Password);
            await sessions.OthersOutAsync(http, account, session.Id, ct);
            await transaction.CommitAsync(ct);
            await sessions.SayAsync(account);
            return Results.LocalRedirect(Account);
        });
    }

    public const string SignedIn = Account + "/signed-in";

    private static void MapSignedIn(RouteGroupBuilder pages)
    {
        pages.MapGet(SignedIn, async (HttpContext http, AccountSessions sessions, IZones zones, TimeProvider clock, CancellationToken ct) =>
        {
            var (here, account) = http.Who();
            var (zone, now) = (await zones.OfAsync(account.Subject, ct), clock.GetUtcNow());
            return StrictPages.Page<WhereSignedIn>(new { Places = (IReadOnlyList<SignedInAt>)[.. (await sessions.AllAsync(account, ct)).OrderByDescending(s => s.Id == here.Id)
                .Select(s => new SignedInAt(s.Id, s.Device ?? "A device", $"Since {Day(s.MadeAt, zone, now)}. {Used(s.UsedAt, zone, now)}", s.Id == here.Id))] });
        });
        pages.MapPost(SignedIn + "/end", async ([FromForm(Name = Token)] string? _, [FromForm] Guid? id, HttpContext http, AccountSessions sessions, CancellationToken ct) =>
        {
            // This one is left by signing out.
            if (id is { } which && which != http.Who().Session.Id) await sessions.EndOneAsync(http.Who().Session, which, ct);
            return Results.LocalRedirect(SignedIn);
        });
        pages.MapPost(SignedIn + "/end-others", async ([FromForm(Name = Token)] string? _, HttpContext http, AccountSessions sessions, AccountsDbContext db, CancellationToken ct) =>
        {
            var session = http.Who().Session;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await sessions.HoldAsync(session, ct) is { } account)
            {
                await sessions.OthersOutAsync(http, account, session.Id, ct);
                await transaction.CommitAsync(ct);
                await sessions.SayAsync(account);
            }

            return Results.LocalRedirect(SignedIn);
        });
    }

    private static void MapUsername(RouteGroupBuilder pages)
    {
        pages.MapGet(Username, async (string? wrong, HttpContext http, CancellationToken ct) =>
            StrictPages.Page<YourUsername>(new { Username = await UsernameAsync(http, http.Who().Account, ct), Taken = wrong == "taken", Wrong = wrong is not null }));
        // Only one who's signed in is told that a name is taken.
        pages.MapPost(Username, async ([FromForm(Name = Token)] string? _, [FromForm] string? username, HttpContext http, AccountsDbContext db, CancellationToken ct) =>
        {
            var (to, whose) = (username?.Trim() ?? "", http.Who().Account.Id);
            if (!AccountRules.IsUsername(to)) return Results.LocalRedirect(Username + "?wrong=1");
            var key = Attempts.Key(to);
            return Usernames.IsFoyers(to) || await db.Accounts.AnyAsync(a => a.UsernameKey == key && a.Id != whose, ct) ? Results.LocalRedirect(Username + "?wrong=taken")
                : StrictPages.Page<BeforeNewUsername>(new { Username = to, By = await StillAsync(http, Act.ChangeUsername, null, ct) });
        });
        pages.MapPost(Username + "/save", async ([FromForm(Name = Token)] string? _, [FromForm] string? username, HttpContext http, AccountManager accounts, AccountSessions sessions, AccountsDbContext db, CancellationToken ct) =>
        {
            var to = username?.Trim() ?? "";
            if (!AccountRules.IsUsername(to) || Usernames.IsFoyers(to)) return Results.LocalRedirect(Username + "?wrong=1");
            if (!await IsThemAsync(http, Act.ChangeUsername, Renaming(to), ct)) return StrictPages.Page<BeforeNewUsername>(new { Username = to, By = await StillAsync(http, Act.ChangeUsername, "1", ct) });
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await sessions.HoldAsync(http.Who().Session, ct) is null || await accounts.FindByIdAsync(http.Who().Account.Id.ToString()) is not { } account || !(await accounts.SetUserNameAsync(account, to)).Succeeded)
                return Results.LocalRedirect(Username + "?wrong=taken");
            await transaction.CommitAsync(ct);
            return Results.LocalRedirect(Account);
        });
    }

    /// <summary>Asked by the provider for something of Foyer's that needs them fresh. Their session stays as it is, and only says when they last showed it.</summary>
    private static void MapStill(RouteGroupBuilder pages)
    {
        static string? About(string to) => QueryHelpers.ParseQuery(to[(to.IndexOf('?', StringComparison.Ordinal) + 1)..]).GetValueOrDefault(AskingAgain.About);
        static async Task<IResult> AskAsync(HttpContext http, string? to, string? wrong, CancellationToken ct)
        {
            // Only ever for a sign-in that's being finished.
            if (SignInPages.Back(to) is var back && (!back.StartsWith(ProviderSetup.Authorize + "?", StringComparison.Ordinal) || About(back) is var about && AskingAgain.Words(about) is null)) return Results.LocalRedirect(Account);
            return StrictPages.Page<BeforeGoingOn>(new { To = back, About = AskingAgain.Words(about), Long = new FreshRequirement(Enum.Parse<FreshFor>(about!)).IsToOpen, By = await StillAsync(http, Act.GoOn, wrong, ct) });
        }

        pages.MapGet(Still, (string? to, HttpContext http, CancellationToken ct) => AskAsync(http, to, null, ct));
        pages.MapPost(Still, async ([FromForm(Name = Token)] string? _, [FromForm] string? to, HttpContext http, AccountSessions sessions, CancellationToken ct) =>
            await IsThemAsync(http, Act.GoOn, GoingOn, ct) && await sessions.ShownAgainAsync(http.Who().Session, ct) ? Results.LocalRedirect(SignInPages.Back(to)) : await AskAsync(http, to, "1", ct));
    }

    internal static bool Asks(HttpContext http, Act act) => AskAgain.Asks(act, http.Who().Session, http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());

    /// <summary>How they can show it.</summary>
    internal static async Task<Still> StillAsync(HttpContext http, Act act, string? wrong, CancellationToken ct)
    {
        var account = http.Who().Account;
        return new(account.Name, wrong is not null, Asks(http, act), await http.RequestServices.GetRequiredService<AccountsDbContext>().Passkeys.AnyAsync(p => p.AccountId == account.Id, ct), account.PasswordHash is not null);
    }

    /// <summary>Whether what was sent shows it: their passkey's answer, or their password and their app's numbers.</summary>
    internal static async Task<bool> IsThemAsync(HttpContext http, Act act, string what, CancellationToken ct)
    {
        if (!Asks(http, act)) return true;
        var (sent, account) = (await http.Request.ReadFormAsync(ct), http.Who().Account);
        if (sent["password"].ToString() is { Length: > 0 } password) return await http.RequestServices.GetRequiredService<ByName>().IsStillAsync(http, account, password, sent["numbers"], ct);
        return sent["answer"].ToString() is { Length: > 0 and < SignInPages.MostAnswer } answer && await http.RequestServices.GetRequiredService<Passkeys>().IsStillAsync(http, account, What(http, what), answer, ct);
    }

    private const string Unnamed = "A passkey";

    internal static byte[]? Read(string id)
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
    internal static async Task<string?> NameAsync(AccountsDbContext db, HttpContext http, string id, CancellationToken ct)
    {
        var (key, whose) = (Read(id), http.Who().Account.Id);
        return await db.Passkeys.Where(p => p.Id == key && p.AccountId == whose).Select(p => p.Name ?? Unnamed).FirstOrDefaultAsync(ct);
    }

    private static async Task<bool> IsOnlyAsync(AccountsDbContext db, HttpContext http, CancellationToken ct)
    {
        var whose = http.Who().Account.Id;
        return http.Who().Account.PasswordHash is null && await db.Passkeys.CountAsync(p => p.AccountId == whose, ct) < 2;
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
        return "Used " + Day(used, zone, now);
    }

    private static string Day(DateTimeOffset at, TimeZoneInfo zone, DateTimeOffset now)
    {
        var (day, today) = (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));
        return day == today ? "today" : day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);
    }
}

/// <summary>One of somebody's ways in, as their page shows it.</summary>
public sealed record WayIn(string Id, string Name, string Used, string? New = null);

/// <summary>One of the places somebody is signed in, as the page shows it.</summary>
public sealed record SignedInAt(Guid Id, string Name, string Said, bool Here);

/// <summary>"Is it still you?": who's asked, and how they can show it.</summary>
/// <param name="Name">What they're called.</param>
/// <param name="Wrong">The last try wasn't right.</param>
/// <param name="Asks">Whether they have to show it at all.</param>
/// <param name="Passkey">They have one.</param>
/// <param name="Password">They have one, with its app.</param>
public sealed record Still(string Name, bool Wrong, bool Asks, bool Passkey, bool Password);
