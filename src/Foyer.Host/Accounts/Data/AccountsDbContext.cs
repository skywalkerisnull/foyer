using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using OpenIddict.EntityFrameworkCore.Models;

namespace Foyer.Host.Accounts;

/// <summary>The schema <c>accounts</c>: who can sign in, and how. The installation's and no home's (ADR-0029), so only the front opens it, with one connection of its own (<see cref="AccountsSetup"/>).</summary>
public sealed partial class AccountsDbContext(DbContextOptions<AccountsDbContext> options) : PartDbContext(options)
{
    public const string Schema = "accounts";

    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<PasskeyEntity> Passkeys => Set<PasskeyEntity>();
    public DbSet<AuthenticatorKeyEntity> AuthenticatorKeys => Set<AuthenticatorKeyEntity>();
    public DbSet<PasswordAsideEntity> PasswordsAside => Set<PasswordAsideEntity>();
    public DbSet<RecoveryCodeEntity> RecoveryCodes => Set<RecoveryCodeEntity>();
    public DbSet<OneTimeCodeEntity> OneTimeCodes => Set<OneTimeCodeEntity>();
    public DbSet<SpentEntity> Spent => Set<SpentEntity>();
    public DbSet<SessionEntity> Sessions => Set<SessionEntity>();
    public DbSet<DeviceEntity> Devices => Set<DeviceEntity>();
    public DbSet<AttemptEntity> Attempts => Set<AttemptEntity>();
    public DbSet<SigningKeyEntity> SigningKeys => Set<SigningKeyEntity>();

    /// <summary>All of them: an account may be in several homes. Which homes is <c>home.sign_ins</c>' to say, and that's each home's (ADR-0029).</summary>
    public override IReadOnlyDictionary<Type, string> Installations { get; } = new Dictionary<Type, string>
    {
        [typeof(Account)] = "who can sign in. One account may be in several homes",
        [typeof(PasskeyEntity)] = "an account's passkeys",
        [typeof(AuthenticatorKeyEntity)] = "an account's second step",
        [typeof(PasswordAsideEntity)] = "an account's password, while a new one is on trial",
        [typeof(RecoveryCodeEntity)] = "an account's codes on paper",
        [typeof(OneTimeCodeEntity)] = "asked for before anyone is signed in, so before a home is known",
        [typeof(SpentEntity)] = "what was good once, so that it's never good twice",
        [typeof(SessionEntity)] = "an account's sign-ins, ended in all its homes at once",
        [typeof(DeviceEntity)] = "the devices an account was used on",
        [typeof(AttemptEntity)] = "wrong tries, counted before anyone is known",
        [typeof(SigningKeyEntity)] = "what Foyer signs its tokens with",
        [typeof(OpenIddictEntityFrameworkCoreApplication<Guid>)] = "the apps that may ask for somebody's sign-in",
        [typeof(OpenIddictEntityFrameworkCoreAuthorization<Guid>)] = "what an account allowed an app",
        [typeof(OpenIddictEntityFrameworkCoreToken<Guid>)] = "an account's tokens, looked up by what's in them",
        [typeof(OpenIddictEntityFrameworkCoreScope<Guid>)] = "what an app may ask for",
    };

    protected override void OnPartModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        model.Entity<Account>(e =>
        {
            e.ToTable("accounts");
            e.Property(a => a.Id).ValueGeneratedNever();
            e.Property(a => a.Subject).HasMaxLength(200);
            e.Property(a => a.Name).HasMaxLength(AccountRules.NameMax);
            e.Property(a => a.Username).HasMaxLength(AccountRules.UsernameMax);
            e.Property(a => a.UsernameKey).HasMaxLength(AccountRules.UsernameMax);
            e.Property(a => a.Version).IsConcurrencyToken();
            e.HasIndex(a => a.Subject).IsUnique();
            e.HasIndex(a => a.UsernameKey).IsUnique();
        });
        model.Entity<PasskeyEntity>(e =>
        {
            e.ToTable("passkeys");
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Name).HasMaxLength(AccountRules.NameMax);
            e.HasIndex(p => p.AccountId);
            e.HasOne<Account>().WithMany().HasForeignKey(p => p.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AuthenticatorKeyEntity>(e =>
        {
            e.ToTable("authenticator_keys");
            e.HasKey(k => k.AccountId);
            e.HasOne<Account>().WithOne().HasForeignKey<AuthenticatorKeyEntity>(k => k.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<PasswordAsideEntity>(e =>
        {
            e.ToTable("passwords_aside");
            e.HasKey(k => k.AccountId);
            e.HasOne<Account>().WithOne().HasForeignKey<PasswordAsideEntity>(k => k.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<RecoveryCodeEntity>(e =>
        {
            e.ToTable("recovery_codes");
            e.Property(c => c.Id).ValueGeneratedNever();
            e.HasIndex(c => c.AccountId);
            e.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<OneTimeCodeEntity>(e =>
        {
            e.ToTable("one_time_codes");
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Property(c => c.Purpose).HasMaxLength(40);
            e.Property(c => c.Replaces).HasMaxLength(200);
            e.HasIndex(c => c.Hash).IsUnique();
        });
        model.Entity<SpentEntity>(e =>
        {
            e.ToTable("spent");
            e.HasKey(s => s.Hash);
            e.HasIndex(s => s.EndsAt);
        });
        model.Entity<AttemptEntity>(e =>
        {
            e.ToTable("attempts");
            e.HasKey(a => a.Hash);
            e.HasIndex(a => a.EndsAt);
        });
        model.Entity<SessionEntity>(e =>
        {
            e.ToTable("sessions");
            e.Property(s => s.Id).ValueGeneratedNever();
            e.HasIndex(s => s.AccountId);
            e.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<DeviceEntity>(e =>
        {
            e.ToTable("devices");
            e.HasKey(d => d.Hash);
            e.HasIndex(d => d.AccountId);
            e.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SigningKeyEntity>(e =>
        {
            e.ToTable("signing_keys");
            e.Property(k => k.Id).ValueGeneratedNever();
        });
        // OpenIddict's own four, by the names ADR-0029 has for them.
        model.UseOpenIddict<Guid>();
        model.Entity<OpenIddictEntityFrameworkCoreApplication<Guid>>().ToTable("clients");
        model.Entity<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().ToTable("authorizations");
        model.Entity<OpenIddictEntityFrameworkCoreToken<Guid>>().ToTable("tokens");
        model.Entity<OpenIddictEntityFrameworkCoreScope<Guid>>().ToTable("scopes");
        foreach (var column in model.Model.GetEntityTypes().SelectMany(t => t.GetProperties())) column.SetColumnName(Capital().Replace(column.Name, "_$0").ToLowerInvariant());
    }

    [GeneratedRegex("(?<!^)[A-Z]")]
    private static partial Regex Capital();
}

/// <summary>For <c>dotnet ef</c> only: it writes migrations and never connects.</summary>
internal sealed class AccountsDesignTime : IDesignTimeDbContextFactory<AccountsDbContext>
{
    public AccountsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AccountsDbContext>().UseNpgsql("Host=unused", n => n.MigrationsHistoryTable("__migrations", AccountsDbContext.Schema)).Options);
}
