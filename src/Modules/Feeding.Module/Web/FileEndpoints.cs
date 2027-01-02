using System.Security.Claims;
using Feeding.Contracts.V1;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;

namespace Feeding.Module.Web;

/// <summary>Files to keep, named and sent as such.</summary>
internal static class FileEndpoints
{
    public static void MapFiles(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/files/export", async (string? kind, string? all, string? first, string? last, FeedingClient api, Household home, HttpContext http, CancellationToken ct) =>
        {
            // A button for all of them is pressed with a kind still chosen.
            var what = Enum.TryParse<FileKind>(string.IsNullOrEmpty(all) ? kind : all, out var chosen) && Enum.IsDefined(chosen) ? chosen : FileKind.Unspecified;
            try
            {
                var (data, type) = await api.ExportAsync(what, first ?? "", last ?? "", home.Zone.Id, ct);
                return File(http, data, type, what == FileKind.Workbook ? "records" : what.ToString().ToLowerInvariant(), what switch { FileKind.Everything => "json", FileKind.Workbook => "xlsx", _ => "csv" }, home, what == FileKind.Everything ? "" : await api.NameAsync());
            }
            catch (ApiValidationException e)
            {
                // There's no page to say it on but the one it was asked from.
                return Results.LocalRedirect(await api.ToAsync($"/feeding/files?kind={Uri.EscapeDataString(kind ?? "")}&first={Uri.EscapeDataString(first ?? "")}&last={Uri.EscapeDataString(last ?? "")}&wrong={(e.Fields.ContainsKey("kind") ? "kind" : "days")}"));
            }
        }).WithMetadata(new NoFeatureAttribute("A person's files have everything."));
        routes.MapPost("/files/bring", async ([FromForm] IFormCollection form, FeedingClient api, Household home, IMemoryCache held, Ways ways, HttpContext http, CancellationToken ct) =>
        {
            var key = Key(http.User);
            if (!held.TryGetValue(key, out (string Id, byte[] Data) file) || file.Id != form["ready"].ToString()) return Results.LocalRedirect(await api.ToAsync("/feeding/files?wrong=gone") + "#file");
            try
            {
                var brought = await api.ImportAsync(file.Data, save: true, home.Zone.Id, ct);
                held.Remove(key);
                var told = brought.ProblemCount > 0 ? "&told=" + Tell(held, http.User, brought, ways.Get(FeedingSettings.FileHeld)) : "";
                return Results.LocalRedirect(await api.ToAsync($"/feeding/files?added={brought.Kinds.Sum(k => k.Added)}{told}"));
            }
            catch (ApiValidationException)
            {
                return Results.LocalRedirect(await api.ToAsync("/feeding/files?wrong=file") + "#file");
            }
        }).WithMetadata(new NoFeatureAttribute("The API looks at what's in it."));
        routes.MapGet("/charts/{name}/figures", async (string name, string? range, string? view, string? from, string? to, ChartMaker maker, FeedingClient api, Household home, Ways ways, HttpContext http, CancellationToken ct) =>
        {
            if (ChartAt.Of(name, range, view, to, home.Today, from, opens: ways.Mine(FeedingSettings.ChartDays)) is not { } at) return Results.NotFound();
            var chart = await maker.MakeAsync(at, ct);
            var child = await api.NameAsync();
            // Said in the file as well, whose name may be changed or lost.
            var (columns, rows) = ChartFigures.For(chart.Columns, chart.Rows);
            if (child.Length > 0) (columns, rows) = (["Child", .. columns], [.. rows.Select(r => (IReadOnlyList<string>)[child, .. r])]);
            return File(http, Csv.Of(columns, rows), Csv.ContentType, name, "csv", home, child);
        }).WithMetadata(new ByChartAttribute());
    }

    /// <summary>Held for a while, for whoever sent it and in the home it was sent in, so that it needn't be chosen twice. One each: the next takes its place.</summary>
    public static string Hold(IMemoryCache held, ClaimsPrincipal person, byte[] file, TimeSpan howLong)
    {
        var id = Guid.NewGuid().ToString("N");
        held.Set(Key(person), (id, file), howLong);
        return id;
    }

    /// <summary>Which rows weren't brought in, held as long, to be said on the page that follows.</summary>
    private static string Tell(IMemoryCache held, ClaimsPrincipal person, ImportRecordsResponse brought, TimeSpan howLong)
    {
        var id = Guid.NewGuid().ToString("N");
        held.Set((Key(person), "told"), (id, brought), howLong);
        return id;
    }

    public static ImportRecordsResponse? Told(IMemoryCache held, ClaimsPrincipal person, string? id) =>
        id is not null && held.TryGetValue((Key(person), "told"), out (string Id, ImportRecordsResponse Brought) told) && told.Id == id ? told.Brought : null;

    private static object Key(ClaimsPrincipal person) => ("feeding.file", CurrentHome.Id, SignInKey.Of(person) ?? throw new ApiUnauthorizedException());

    /// <summary>A name as part of a file's, whatever is in it.</summary>
    public static string InAFile(string child) => child.Length == 0 ? "" : string.Join('-', new string([.. child.Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries)) + "-";

    private static string Named(string file)
    {
        var said = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment");
        said.SetHttpFileName(file);
        return said.ToString();
    }

    private static IResult File(HttpContext http, byte[] data, string type, string what, string ending, Household home, string child)
    {
        // The family's own, so not kept by anything on the way.
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.ContentDisposition = Named($"feeding-{what}-{InAFile(child)}{home.Today:yyyy-MM-dd}.{ending}");
        return Results.Bytes(data, type == Csv.ContentType ? type + "; charset=utf-8" : type);
    }
}
