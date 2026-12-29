using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Potager.Links;

namespace Potager.Tests;

/// <summary>Mise's pantry, as far as the garden's link goes.</summary>
internal sealed class Pantry : IAsyncDisposable
{
    private readonly WebApplication _app;
    public ConcurrentDictionary<string, JsonNode> Items { get; } = new();
    public ConcurrentQueue<string> Asked { get; } = new();
    /// <summary>Before anything is done, and after it's done but not answered.</summary>
    public TimeSpan Slow { get; set; }
    public TimeSpan Late { get; set; }
    public bool Down { get; set; }
    public string Url => _app.Urls.First();

    private Pantry()
    {
        var builder = WebApplication.CreateBuilder();
        HostingAbstractionsWebHostBuilderExtensions.UseUrls(builder.WebHost, "http://127.0.0.1:0");
        _app = builder.Build();
        _app.Run(AnswerAsync);
    }

    public static async Task<Pantry> StartAsync()
    {
        var pantry = new Pantry();
        await pantry._app.StartAsync(TestContext.Current.CancellationToken);
        return pantry;
    }

    public bool Ready(string name) => Items.Values.Any(i => (string)i["name"]! == name && (bool)i["inSeason"]!);

    private async Task AnswerAsync(HttpContext c)
    {
        Asked.Enqueue(c.Request.Method);
        if (Down) { c.Response.StatusCode = 503; return; }
        await Task.Delay(Slow, c.RequestAborted);
        c.Response.ContentType = "application/json";
        JsonNode? said = null;
        if (c.Request.Method != "GET")
        {
            said = (await JsonNode.ParseAsync(c.Request.Body))!;
            var id = c.Request.Method == "PUT" ? c.Request.Path.Value!.Split('/')[^1] : Guid.NewGuid().ToString();
            (said["id"], said["key"]) = (id, MisePantry.Key((string)said["name"]!));
            Items[id] = said;
            await Task.Delay(Late, c.RequestAborted);
        }

        await c.Response.WriteAsync(said?.ToJsonString() ?? new JsonObject { ["items"] = new JsonArray([.. Items.Values.Select(i => i.DeepClone())]) }.ToJsonString(), c.RequestAborted);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
