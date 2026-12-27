using System.Globalization;

namespace Prospera.DemoData;

/// <summary>Something that stops the tool, in one plain sentence for the person running it.</summary>
internal sealed class RefusedException(string message) : Exception(message);

internal sealed record Options
{
    public required string Command { get; init; }
    public Uri Server { get; init; } = new("http://localhost:8093");
    public Uri Authority { get; init; } = new("http://localhost:8092/foyer");
    /// <summary>The name typed at the mock sign-in.</summary>
    public string As { get; init; } = "";
    public ulong Seed { get; init; } = 20261225;
    public required DateOnly Today { get; init; }
    public string Out { get; init; } = "demo-import";
    /// <summary>Agrees to write to a server that isn't on this machine.</summary>
    public bool Yes { get; init; }

    public const string Usage = """
        Fills an empty Prospera with an invented household.

          plan      prints what it would create, and calls nothing
          load      creates it
          extend    adds what one that was loaded earlier doesn't have yet
          catch-up  adds what the household would have done since, up to today

          --as NAME        the name you sign in with (needed by all but plan)
          --server URL     Prospera; http://localhost:8093 when left out
          --authority URL  its mock sign-in; http://localhost:8092/foyer when left out
          --yes            agrees to write to a server that isn't on this machine
          --seed NUMBER    another number gives another household; 20261225 when left out
          --today DATE     the last day of the history, yyyy-MM-dd; today in Brisbane, as in Foyer, when left out
          --out FOLDER     where to put the bank file to import yourself; demo-import when left out

        extend and catch-up go by the server's date, so they take no --seed, --today or --out.
        """;

    public static Options Parse(IReadOnlyList<string> args, TimeProvider clock)
    {
        if (args.Count == 0 || args[0] is not ("load" or "extend" or "catch-up" or "plan")) throw new RefusedException("Start with a command: load, extend, catch-up or plan.");
        var options = new Options { Command = args[0], Today = TodayInFoyer(clock) };
        for (var i = 1; i < args.Count; i++)
        {
            var name = args[i];
            if (name == "--yes")
            {
                options = options with { Yes = true };
                continue;
            }

            if (options.Command is "extend" or "catch-up" && name is ("--seed" or "--today" or "--out")) throw new RefusedException($"{options.Command} takes no {name}: it goes by the server's date.");

            string Value() => ++i < args.Count && !args[i].StartsWith("--", StringComparison.Ordinal) ? args[i] : throw new RefusedException($"{name} needs a value.");
            options = name switch
            {
                "--server" => options with { Server = Address(name, Value()) },
                "--authority" => options with { Authority = Address(name, Value()) },
                "--as" => options with { As = Value() },
                "--seed" => options with { Seed = ulong.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out var seed) ? seed : throw new RefusedException("--seed is a whole number.") },
                "--today" => options with
                {
                    Today = DateOnly.TryParseExact(Value(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var today) && today.Year is >= 2000 and <= 2100
                        ? today
                        : throw new RefusedException("--today is a date such as 2026-12-25."),
                },
                "--out" => options with { Out = Value() },
                _ => throw new RefusedException($"There is no option {name}."),
            };
        }

        if (options.Command != "plan" && string.IsNullOrWhiteSpace(options.As)) throw new RefusedException("Say who you sign in as with --as.");
        return options;
    }

    /// <summary>Whether an address is on this machine, so that plain http is safe and nobody else's data is there.</summary>
    public static bool IsLocal(Uri address) => address.IsLoopback;

    private static DateOnly TodayInFoyer(TimeProvider clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).DateTime);

    private static Uri Address(string option, string value)
    {
        if (!Uri.TryCreate(value.TrimEnd('/'), UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")
            || address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0)
        {
            throw new RefusedException($"{option} is a web address such as https://prospera.example.");
        }

        return address;
    }
}
