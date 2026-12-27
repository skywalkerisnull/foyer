using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Tests;

/// <summary>MediaMTX, as far as signalling goes.</summary>
public sealed class CameraGateway : IAsyncDisposable
{
    private WebApplication app = null!;
    public List<string> Asked { get; } = [];
    public int Answer { get; set; } = 201;
    public int Ending { get; set; } = 200;
    public string? Password { get; private set; }
    public string Address { get; private set; } = "";

    public static async Task<CameraGateway> StartAsync()
    {
        var g = new CameraGateway();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        g.app = builder.Build();
        g.app.Run(async http =>
        {
            using var body = new StreamReader(http.Request.Body);
            var sent = await body.ReadToEndAsync();
            lock (g.Asked) g.Asked.Add($"{http.Request.Method} {http.Request.Path} {http.Request.ContentType} {sent} {http.Request.Headers.Cookie.Count + http.Request.Headers.Authorization.Count}");
            g.Password = http.Request.Headers.Authorization;
            http.Response.StatusCode = http.Request.Method == "POST" ? g.Answer : g.Ending;
            if (http.Request.Method != "POST" || g.Answer != 201) return;
            http.Response.Headers.Location = "/nursery/whep/5e55-10";
            http.Response.ContentType = "application/sdp";
            await http.Response.WriteAsync("v=0 answer");
        });
        await g.app.StartAsync();
        g.Address = g.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/nursery/whep";
        return g;
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();
}
