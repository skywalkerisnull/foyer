using System.Security.Claims;
using Feeding.Contracts.V1;
using Foyer;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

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
        routes.MapPost("/files/bring", async ([FromForm] IFormCollection form, FeedingClient api, Household home, HeldFiles held, Ways ways, HttpContext http, CancellationToken ct) =>
        {
            var ready = form["ready"].ToString();
            if (await held.FindAsync(http.User, HeldFiles.File, ready, ct) is not { } file) return Results.LocalRedirect(await api.ToAsync("/feeding/files?wrong=gone") + "#file");
            try
            {
                var brought = await api.ImportAsync(file, save: true, home.Zone.Id, ct);
                await held.DropAsync(http.User, HeldFiles.File, ready);
                var told = brought.ProblemCount > 0 ? "&told=" + await held.HoldAsync(http.User, HeldFiles.Told, brought.ToByteArray(), ways.Get(FeedingSettings.FileHeld)) : "";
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
