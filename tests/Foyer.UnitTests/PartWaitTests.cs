using System.Net;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Yarp.ReverseProxy.Forwarder;

namespace Foyer.UnitTests;

public class PartWaitTests
{
    /// <summary>The part takes a second. Reading gives up well before that, and sending waits for it.</summary>
    [Fact]
    public async Task What_is_sent_to_a_part_is_waited_for_longer_than_a_page()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var part = App();
        part.Map("/any/{**rest}", async (HttpContext http) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1), http.RequestAborted);
            return http.Request.Method;
        });
        await part.StartAsync(ct);
        await using var front = App(s => s.AddHttpForwarder());
        using var client = new HttpMessageInvoker(new SocketsHttpHandler());
        front.MapPart("any", part.Urls.Single(), HttpTransformer.Default, client, new() { ActivityTimeout = TimeSpan.FromMilliseconds(100) }, new() { ActivityTimeout = TimeSpan.FromSeconds(30) });
        await front.StartAsync(ct);
        using var browser = new HttpClient { BaseAddress = new(front.Urls.Single()) };

        using var read = await browser.GetAsync(new Uri("/any/page", UriKind.Relative), ct);
        using var sent = await browser.PostAsync(new Uri("/any/files", UriKind.Relative), null, ct);

        Assert.Equal(HttpStatusCode.GatewayTimeout, read.StatusCode);
        Assert.Equal((HttpStatusCode.OK, "POST"), (sent.StatusCode, await sent.Content.ReadAsStringAsync(ct)));
    }

    private static WebApplication App(Action<IServiceCollection>? add = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        add?.Invoke(builder.Services);
        return builder.Build();
    }
}
