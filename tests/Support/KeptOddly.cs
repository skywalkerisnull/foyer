using Npgsql;

namespace Foyer.Tests;

/// <summary>What only an older version, or somebody at the database, would have left in <c>home.setting_values</c>. Every container sees it within a few seconds.</summary>
internal static class KeptOddly
{
    private const string Moved = "UPDATE home.settings_version SET version = version + 1";

    /// <param name="level">4 for the home, 5 for a subject.</param>
    public static Task SetAsync(string database, string setting, string value, int level = 4, string subject = "") => RunAsync(database, $"""
        {Moved};
        INSERT INTO home.setting_values (setting, level, subject, value, locked, version) SELECT '{setting}', {level}, '{subject}', '{value}', false, version FROM home.settings_version
        ON CONFLICT (setting, level, person_id, subject) DO UPDATE SET value = excluded.value, version = excluded.version
        """);

    /// <summary>As if the setting's part had only ever started with an older version. The version starts over, so that everything is read again and the row is missed.</summary>
    public static Task ForgetPartsWordAsync(string database, string setting) => RunAsync(database, $"DELETE FROM home.setting_values WHERE setting = '{setting}' AND level = 2; UPDATE home.settings_version SET version = 0");

    private static async Task RunAsync(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
