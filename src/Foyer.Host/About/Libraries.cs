using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Foyer.Host.About;

/// <summary>A package in the program, as it says of itself: About/Packages.targets lists them at each build.</summary>
public sealed record Package(string Name, string Version, string Licence, string Holder, string Address);

/// <summary>What some packages are here for, said by hand. <paramref name="Packages"/> are what their names start with.</summary>
public sealed record Library(string Name, string UsedFor, params string[] Packages);

/// <summary>Something of other people's that isn't a package, so all of it is said by hand.</summary>
public sealed record Kept(string Name, string UsedFor, string Licence, string Holder, string Address);

/// <summary>What Foyer is built from. A test fails when a package has no reason beside it here.</summary>
public static partial class Libraries
{
    // The first that fits a package has it.
    public static readonly IReadOnlyList<Library> Reasons =
    [
        new("ASP.NET Core", "Answers every page and app", "Microsoft.AspNetCore."),
        new("Entity Framework Core", "Reads and writes the database", "Microsoft.EntityFrameworkCore"),
        new("Npgsql", "Talks to PostgreSQL", "Npgsql"),
        new("gRPC for .NET", "Foyer's own API", "Grpc."),
        new("Protocol Buffers", "Foyer's own API", "Google."),
        new("YARP", "Reaches a part in its own container", "Yarp."),
        new("Microsoft Identity Model", "Checks who has signed in", "Microsoft.IdentityModel.", "System.IdentityModel."),
        new("OpenIddict", "Signs people in to Foyer's own accounts", "OpenIddict"),
        new("Model Context Protocol SDK", "Lets assistants connect", "ModelContextProtocol"),
        new("OpenTelemetry", "Logs and timings, if you collect them", "OpenTelemetry"),
        new("Lib.Net.Http.WebPush", "Sends notifications", "Lib.Net.Http."),
        new("Ical.Net", "Reads calendars", "Ical.Net"),
        new("Noda Time", "Time zones in calendars", "NodaTime"),
        new("AngleSharp", "Reads recipes from web pages", "AngleSharp"),
        new("Markdig", "Lays out what Lumen writes", "Markdig"),
        new("AWS SDK for .NET", "Keeps photos in S3-compatible storage", "AWSSDK."),
        new("Azure SDK for .NET", "Keeps photos in Azure Blob Storage", "Azure.", "Microsoft.Identity.Client", "System.ClientModel", "System.Memory.Data", "System.Security.Cryptography.ProtectedData"),
        new("QR Code Generator for .NET", "Draws the square your numbers app reads", "Net.Codecrete.QrCodeGenerator"),
        new("SkiaSharp", "Makes photos smaller", "SkiaSharp"),
        new("ExcelDataReader", "Reads a broker's report", "ExcelDataReader"),
        new("Open XML SDK", "Reads and writes spreadsheets", "DocumentFormat.OpenXml"),
        new("Other .NET libraries", "Small pieces the ones above need", "Microsoft.Bcl.", "Microsoft.Extensions.", "System.IO."),
    ];

    public static readonly IReadOnlyList<Kept> Others =
    [
        new(".NET", "Everything runs on it", "MIT", "© .NET Foundation and Contributors", "https://dotnet.microsoft.com"),
        new("Skia", "Inside SkiaSharp", "BSD-3-Clause", "© Google LLC", "https://skia.org"),
        new("htmx", "Changes part of a page at a time", "0BSD", "Big Sky Software", "https://htmx.org"),
        new("SignalR's browser client", "Keeps phones in step while you cook or feed", "MIT", "© .NET Foundation and Contributors", "https://dotnet.microsoft.com/apps/aspnet/signalr"),
        new("Atkinson Hyperlegible Next", "The letters", "OFL-1.1", "© The Atkinson Hyperlegible Next Project Authors", "https://github.com/googlefonts/atkinson-hyperlegible-next"),
        new("GeoNames", "The list of towns, cut down and rounded", "CC BY 4.0", "GeoNames", "https://www.geonames.org"),
        new("Open-Meteo", "The forecast, when you ask for one", "CC BY 4.0", "Open-Meteo.com", "https://open-meteo.com"),
    ];

    /// <summary>The licences whose words are kept here.</summary>
    public static readonly IReadOnlyList<string> Texts = ["MIT", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "PostgreSQL", "OFL-1.1", "Skia"];

    public static readonly IReadOnlyList<Package> Packages = [.. Words("packages.tsv").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Select(c => new Package(c[0], c[1], c[2], c[3], c[4]))];

    public static Library? Of(string package) => Reasons.FirstOrDefault(l => l.Packages.Any(p => package.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

    /// <summary>All of them, each under what it's for; one nobody has said that of comes last.</summary>
    public static readonly IReadOnlyList<(Library For, IReadOnlyList<Package> Packages)> Grouped =
        [.. Packages.GroupBy(p => Of(p.Name) ?? Unsaid).OrderBy(g => g.Key == Unsaid ? int.MaxValue : Reasons.ToList().IndexOf(g.Key)).Select(g => (g.Key, (IReadOnlyList<Package>)[.. g]))];

    private static Library Unsaid => field ??= new("Others", "Nobody has said what these are for yet");

    public static string Text(string licence) => Words("licence/" + licence);

    private static string Words(string name)
    {
        using var file = new StreamReader(typeof(Libraries).Assembly.GetManifestResourceStream(name) ?? throw new ArgumentException($"There's no {name} in Foyer.", nameof(name)));
        return file.ReadToEnd().Trim();
    }

    /// <summary>What's running, as scripts/version.sh says it: "0.1.170+72585ad9.20270101T0715Z". One built without it, such as on a developer's machine, has no number.</summary>
    public static Build Running(string? said)
    {
        var found = Said().Match(said ?? "");
        var from = found.Groups["c"].Value;
        return new(found.Groups["n"].Value, from.Length > 8 ? from[..8] : from,
            DateTimeOffset.TryParseExact(found.Groups["at"].Value, "yyyyMMdd'T'HHmm'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null);
    }

    public static Build Running() => Running(typeof(Libraries).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    [GeneratedRegex(@"^((?<n>\d+\.\d+\.\d+)|[^+]*)([+](?<c>[0-9a-f]{7,64}))?([.](?<at>\d{8}T\d{4}Z))?$")]
    private static partial Regex Said();
}

/// <param name="Number">"0.1.170": the last is how many commits main had since 0.1 began, so a later build's is always higher. Empty when nobody said.</param>
/// <param name="From">The commit it was built from.</param>
/// <param name="At">When it was built.</param>
public sealed record Build(string Number, string From, DateTimeOffset? At);
