using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Foyer.Host.About;

/// <summary>Something of other people's that's in Foyer. <paramref name="Packages"/> are the names its packages start with; none for what isn't a package.</summary>
public sealed record Library(string Name, string UsedFor, string Licence, string Holder, string Address, params string[] Packages);

/// <summary>What Foyer is built from. A test fails when a package in the program isn't here.</summary>
public static partial class Libraries
{
    private const string Microsoft = "© Microsoft Corporation. All rights reserved.";

    // The first that fits a package has it, so the last, for all else of Microsoft's, stays last.
    public static readonly IReadOnlyList<Library> Server =
    [
        new("ASP.NET Core and .NET", "Everything runs on it", "MIT", "© .NET Foundation and Contributors", "https://dotnet.microsoft.com", "Microsoft.AspNetCore."),
        new("Entity Framework Core", "Reads and writes the database", "MIT", Microsoft, "https://learn.microsoft.com/ef/core/", "Microsoft.EntityFrameworkCore"),
        new("Npgsql", "Talks to PostgreSQL", "PostgreSQL", "© The Npgsql Development Team", "https://www.npgsql.org", "Npgsql"),
        new("gRPC for .NET", "Foyer's own API", "Apache-2.0", "© The gRPC Authors", "https://github.com/grpc/grpc-dotnet", "Grpc."),
        new("Protocol Buffers", "Foyer's own API", "BSD-3-Clause", "© Google Inc.", "https://protobuf.dev", "Google."),
        new("YARP", "Reaches a part in its own container", "MIT", Microsoft, "https://github.com/dotnet/yarp", "Yarp."),
        new("Microsoft Identity Model", "Checks who has signed in", "MIT", Microsoft, "https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet", "Microsoft.IdentityModel.", "System.IdentityModel."),
        new("Model Context Protocol SDK", "Lets assistants connect", "Apache-2.0", "© Model Context Protocol, a Series of LF Projects, LLC", "https://csharp.sdk.modelcontextprotocol.io", "ModelContextProtocol"),
        new("OpenTelemetry", "Logs and timings, if you collect them", "Apache-2.0", "© The OpenTelemetry Authors", "https://opentelemetry.io", "OpenTelemetry"),
        new("Lib.Net.Http.WebPush", "Sends notifications", "MIT", "© Tomasz Pęczek", "https://github.com/tpeczek/Lib.Net.Http.WebPush", "Lib.Net.Http."),
        new("Ical.Net", "Reads calendars", "MIT", "© ical-org", "https://github.com/ical-org/ical.net", "Ical.Net"),
        new("Noda Time", "Time zones in calendars", "Apache-2.0", "© The Noda Time Authors", "https://nodatime.org", "NodaTime"),
        new("AngleSharp", "Reads recipes from web pages", "MIT", "© AngleSharp", "https://anglesharp.github.io", "AngleSharp"),
        new("Markdig", "Lays out what Lumen writes", "BSD-2-Clause", "© Alexandre Mutel", "https://xoofx.github.io/markdig", "Markdig"),
        new("SkiaSharp, with Skia", "Makes photos smaller", "MIT", Microsoft + " Skia is © Google LLC, BSD-3-Clause.", "https://github.com/mono/SkiaSharp", "SkiaSharp"),
        new("ExcelDataReader", "Reads a broker's report", "MIT", "© ExcelDataReader", "https://github.com/ExcelDataReader/ExcelDataReader", "ExcelDataReader"),
        new("Open XML SDK", "Reads and writes spreadsheets", "MIT", Microsoft, "https://github.com/dotnet/Open-XML-SDK", "DocumentFormat.OpenXml"),
        new("Other .NET libraries", "Small pieces the ones above need", "MIT", Microsoft, "https://dotnet.microsoft.com", "Microsoft.Bcl.", "Microsoft.Extensions.", "System.IO."),
    ];

    public static readonly IReadOnlyList<Library> Pages =
    [
        new("htmx", "Changes part of a page at a time", "0BSD", "Big Sky Software", "https://htmx.org"),
        new("SignalR's browser client", "Keeps phones in step while you cook or feed", "MIT", "© .NET Foundation and Contributors", "https://dotnet.microsoft.com/apps/aspnet/signalr"),
        new("Atkinson Hyperlegible Next", "The letters", "OFL-1.1", "© The Atkinson Hyperlegible Next Project Authors", "https://github.com/googlefonts/atkinson-hyperlegible-next"),
        new("GeoNames", "The list of towns, cut down and rounded", "CC BY 4.0", "GeoNames", "https://www.geonames.org"),
        new("Open-Meteo", "The forecast, when you ask for one", "CC BY 4.0", "Open-Meteo.com", "https://open-meteo.com"),
    ];

    /// <summary>The licences whose words are kept here.</summary>
    public static readonly IReadOnlyList<string> Texts = ["MIT", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "PostgreSQL", "OFL-1.1", "Skia"];

    public static Library? Of(string package) => Server.FirstOrDefault(l => l.Packages.Any(p => package.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

    public static string Text(string licence)
    {
        using var file = new StreamReader(typeof(Libraries).Assembly.GetManifestResourceStream("licence/" + licence) ?? throw new ArgumentException($"There's no text for {licence}.", nameof(licence)));
        return file.ReadToEnd().Trim();
    }

    /// <summary>The version of each that's running, as its first package has it; nothing where it isn't known, or for the last, which are many.</summary>
    public static string Version(Library library) => library == Server[^1] ? "" : library.Packages.SelectMany(p => InUse.Value.Where(u => u.Key.StartsWith(p, StringComparison.OrdinalIgnoreCase))).OrderBy(u => u.Key.Length).Select(u => u.Value).FirstOrDefault() ?? "";

    /// <summary>Every package a program came with and its version, from the list beside it.</summary>
    public static IReadOnlyDictionary<string, string> Read(string file)
    {
        using var list = JsonDocument.Parse(File.ReadAllBytes(file));
        return list.RootElement.GetProperty("libraries").EnumerateObject().Where(l => l.Value.GetProperty("type").GetString() == "package").Select(l => l.Name.Split('/'))
            .ToDictionary(n => n[0], n => n[1], StringComparer.OrdinalIgnoreCase);
    }

    private static readonly Lazy<IReadOnlyDictionary<string, string>> InUse = new(() =>
        Path.Combine(AppContext.BaseDirectory, "Foyer.Host.deps.json") is var file && File.Exists(file) ? Read(file) : new Dictionary<string, string>());

    /// <summary>What's running: "1.2.0" for a release, and what it was built from. A build that isn't a release has no number.</summary>
    public static (string Release, string From) Running(string? said)
    {
        var found = Said().Match(said ?? "");
        return !found.Success ? ("", "") : (found.Groups["v"].Value is var v && v.StartsWith("0.0.0", StringComparison.Ordinal) ? "" : v, found.Groups["c"].Value is { Length: > 8 } c ? c[..8] : found.Groups["c"].Value);
    }

    public static (string Release, string From) Running() => Running(typeof(Libraries).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    [GeneratedRegex(@"^(?<v>\d+\.\d+\.\d+(-(?![0-9a-f]{8}\b)[0-9a-z.]+)?)([-+](?<c>[0-9a-f]{7,64}))?")]
    private static partial Regex Said();
}
