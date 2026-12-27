using Npgsql;

namespace Prospera.Server.Data;

/// <summary>
/// The settings with Foyer's database, and error detail always off: it quotes the row that failed, which never goes into an exception
/// whatever the connection string says.
/// </summary>
internal sealed class QuietDatabase(IConfiguration settings) : ConfigurationProvider, IConfigurationSource
{
    private const string Key = "ConnectionStrings:foyer";

    public static IConfiguration Of(IConfiguration settings) => new ConfigurationBuilder().AddConfiguration(settings).Add(new QuietDatabase(settings)).Build();

    public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

    public override bool TryGet(string key, out string? value)
    {
        value = null;
        if (!string.Equals(key, Key, StringComparison.OrdinalIgnoreCase) || settings[Key] is not { } given) return false;
        value = new NpgsqlConnectionStringBuilder(given) { IncludeErrorDetail = false }.ConnectionString;
        return true;
    }
}
