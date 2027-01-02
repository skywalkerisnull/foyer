using Foyer.Host.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Host.Accounts;

/// <summary>Foyer's own accounts (ADR-0029), there only with <c>Auth:Own</c>. Without it nothing here is in the program: no table is made, nothing is asked of the database and no address answers.</summary>
internal static class AccountsSetup
{
    /// <summary>Apart from the connection every part shares: a Foyer with many homes gives the accounts a database user of their own.</summary>
    private const string Connection = "accounts";

    /// <summary>Whether this container looks after the accounts. Only the front does.</summary>
    public static bool AreHere(IConfiguration configuration, bool front) => front && configuration.GetValue<bool>(OwnKey);
    /// <summary>Not for a real home until step 8 of docs/design/accounts.md is in: before then nobody is told when an account is recovered.</summary>
    public const string OwnKey = "Auth:Own";

    /// <summary>The tables alone, for <c>foyer</c> as a command too.</summary>
    public static IServiceCollection AddAccountsDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddKeyedSingleton(AccountsDbContext.Schema, (_, _) => new NpgsqlDataSourceBuilder(OneConnection(configuration)).Build());
        services.AddDbContext<AccountsDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredKeyedService<NpgsqlDataSource>(AccountsDbContext.Schema), n => n.MigrationsHistoryTable("__migrations", AccountsDbContext.Schema))
            .AddInterceptors(RowLockInterceptor.Instance));
        return services.AddScoped<OneTimeCodes>().AddScoped<Spent>();
    }

    /// <summary>One for each container, whatever the settings give the rest of Foyer (ADR-0028, section 5). So nothing may ask for a second while it has the first.</summary>
    internal static string OneConnection(IConfiguration configuration)
    {
        var c = ModuleDatabase.Limited(configuration.GetConnectionString(Connection) is { Length: > 0 } own ? own : configuration.GetConnectionString("foyer") ?? throw new InvalidOperationException("ConnectionStrings:foyer is not configured."), 1);
        (c.MinPoolSize, c.MaxPoolSize) = (0, 1);
        // Theirs, if the connection is their own and says one.
        if (c.ApplicationName is not { Length: > 0 } || configuration.GetConnectionString(Connection) is not { Length: > 0 }) c.ApplicationName = "foyer-accounts";
        return c.ConnectionString;
    }

    public static IServiceCollection AddAccounts(this IServiceCollection services, IConfiguration configuration)
    {
        var at = PublicAddress(configuration);
        services.AddAccountsDatabase(configuration);
        // Before Identity adds its own, which wants everyone to have a username.
        services.AddScoped<IUserValidator<Account>, AccountRules>();
        services.AddIdentityCore<Account>(o =>
            {
                (o.Password.RequiredLength, o.Password.RequiredUniqueChars) = (AccountRules.PasswordMin, 1);
                (o.Password.RequireDigit, o.Password.RequireLowercase, o.Password.RequireUppercase, o.Password.RequireNonAlphanumeric) = (false, false, false, false);
            })
            .AddUserManager<AccountManager>().AddUserStore<AccountStore>().AddPasswordValidator<AccountRules>().AddTokenProvider<OnceAuthenticator>(TokenOptions.DefaultAuthenticatorProvider);
        services.AddScoped<OnceAuthenticator>();
        services.AddScoped<IPasskeyHandler<Account>, PasskeyHandler<Account>>();
        services.AddScoped<Passkeys>();
        services.AddScoped<ClosedCookies>().AddScoped<PaperCodes>().AddScoped<Recovery>().AddScoped<KnownDevices>().AddScoped<Attempts>().AddScoped<StolenPasswords>().AddScoped<NewPasswords>().AddScoped<ByName>().AddSingleton<SlowHashes>();
        services.AddHttpClient(StolenPasswords.Client, c => (c.Timeout, c.MaxResponseContentBufferSize) = (TimeSpan.FromSeconds(3), 1 << 20)).RemoveAllLoggers();
        services.Configure<IdentityPasskeyOptions>(o =>
        {
            // By name and never from the request. By itself Identity takes the addresses under it too: only this very one may use them.
            o.ServerDomain = at.Host;
            o.ValidateOrigin = c => ValueTask.FromResult(c.Origin == at.GetLeftPart(UriPartial.Authority) && !c.CrossOrigin);
            (o.UserVerificationRequirement, o.ResidentKeyRequirement, o.AttestationConveyancePreference) = ("required", "required", "none");
        });
        return services;
    }

    /// <summary>The one address people open Foyer at. A passkey belongs to its name for good, so a wrong one stops the start rather than make passkeys that are lost later.</summary>
    internal static Uri PublicAddress(IConfiguration configuration)
    {
        var said = configuration[PublicUrlKey];
        if (!Uri.TryCreate(said, UriKind.Absolute, out var at) || at.Scheme is not ("https" or "http") || at.PathAndQuery != "/" || at.Fragment.Length > 0 || at.UserInfo.Length > 0)
            throw new InvalidOperationException($"{OwnKey} needs {PublicUrlKey}: the address people open Foyer at, such as https://foyer.home.example, with nothing after the name.");
        if (at.HostNameType != UriHostNameType.Dns) throw new InvalidOperationException($"{PublicUrlKey} is a number. A passkey needs a name, such as https://foyer.home.example.");
        if (at.Scheme != "https" && at.Host != "localhost") throw new InvalidOperationException($"{PublicUrlKey} has to begin with https: without it a browser has no passkeys.");
        // As a browser writes it: küche.example is xn--kche-0ra.example to it, and to a passkey.
        return at.Host == at.IdnHost ? at : new UriBuilder(at) { Host = at.IdnHost }.Uri;
    }

    public const string PublicUrlKey = "Auth:PublicUrl";

    /// <summary>Makes the tables, and nothing more.</summary>
    public static Task MigrateAccountsAsync(this WebApplication app, CancellationToken ct) => ModuleDatabase.MigrateAsync<AccountsDbContext>(app.Services, ct);
}
