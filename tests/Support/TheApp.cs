using Npgsql;

namespace Foyer.Tests;

/// <summary>Whom Foyer asks its database as: a user that owns nothing, so PostgreSQL's policies hold it (ADR-0028, section 3). What forgot its home finds nothing then, and its test fails. A test's own SQL is the owner's.</summary>
public static class TheApp
{
    public const string Name = "foyer_app";

    /// <summary>Once in each PostgreSQL. What it may do there, Foyer gives it as it starts.</summary>
    public static async Task MakeAsync(string owner)
    {
        await using var data = NpgsqlDataSource.Create(owner);
        await using var make = data.CreateCommand($"CREATE ROLE {Name} LOGIN PASSWORD 'made-up'");
        await make.ExecuteNonQueryAsync();
    }

    public static string On(string database) => new NpgsqlConnectionStringBuilder(database) { Username = Name, Password = "made-up" }.ConnectionString;

    /// <summary>Both users' connections, as the server's files would have them.</summary>
    public static (string Key, string Value)[] Settings(string database) => [("ConnectionStrings:foyer", On(database)), ("ConnectionStrings:foyer-owner", database)];
}
