using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Npgsql;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// A part's records can be replaced whole, as Mise's were when it moved in (deploy/mise/bring-to-foyer.sh). A change a phone kept from
/// before then was made to other records, some with the same ids, so it isn't done: the phone says so instead. When that was is kept as
/// the comment on the part's schema, which goes with the records into a backup and back.
/// </summary>
internal sealed class BeforeReplaced(RequestDelegate next, Parts.ModuleSet modules, NpgsqlDataSource data)
{
    /// <summary>When the phone kept the change, by its own clock: milliseconds since 1970. A page from before phones said so sends none.</summary>
    public const string Header = "X-Foyer-Made";
    /// <summary>On whatever js/offline.js sends by itself, and nothing a person has just pressed.</summary>
    private const string Live = "X-Foyer-Live";
    private const string Says = "Replaced ";

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (HttpMethods.IsPost(request.Method) && (request.Headers.ContainsKey(Live) || request.Headers.ContainsKey(SentChanges.Header))
            && Parts.PartGate.PartOf(request.Path, modules) is { } part && !modules.Remote.ContainsKey(part)
            && await ReplacedAsync(part, context.RequestAborted) is { } replaced
            && !(long.TryParse(request.Headers[Header], NumberStyles.None, CultureInfo.InvariantCulture, out var made) && made >= replaced.ToUnixTimeMilliseconds()))
        {
            var name = modules.Known.First(m => m.Id == part).Name;
            context.Response.Redirect(QueryHelpers.AddQueryString("/", "error", $"It was done before {name}'s records were replaced. If it's still wanted, do it again."));
            return;
        }

        await next(context);
    }

    private async Task<DateTimeOffset?> ReplacedAsync(string part, CancellationToken ct)
    {
        await using var command = data.CreateCommand("SELECT obj_description(to_regnamespace($1), 'pg_namespace')");
        command.Parameters.Add(new() { Value = part });
        return await command.ExecuteScalarAsync(ct) is string said && said.StartsWith(Says, StringComparison.Ordinal)
            ? DateTimeOffset.Parse(said[Says.Length..], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) : null;
    }
}
