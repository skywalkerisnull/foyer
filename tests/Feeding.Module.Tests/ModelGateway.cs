using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Feeding.Module.Tests;

/// <summary>A language model, as far as LiteLLM's address goes: it says what it's given to say, in order.</summary>
public sealed class ModelGateway : IAsyncDisposable
{
    private readonly Queue<object> says = new();
    private WebApplication app = null!;
    public List<JsonNode> Asked { get; } = [];
    public string Address { get; private set; } = "";

    /// <summary>What to start Foyer with.</summary>
    public string[] Settings => ["--Feeding:Lumen:Enabled=true", "--Lumen:LiteLlm:BaseUrl=" + Address, "--Lumen:LiteLlm:DefaultModel=deepseek", "--Lumen:LiteLlm:ApiKey=k"];

    /// <summary>The same for Foyer's own Lumen, which names who receives things.</summary>
    public string[] ForFoyer => ["--Lumen:LiteLlm:BaseUrl=" + Address, "--Lumen:LiteLlm:DefaultModel=deepseek", "--Lumen:LiteLlm:ApiKey=k", "--Lumen:SentTo=Nobody Pty Ltd"];

    public ModelGateway Says(params string[] pieces) => Then(new { content = pieces });
    public ModelGateway Uses(string tool, object arguments) => Then(new { tool, arguments = JsonSerializer.Serialize(arguments) });
    public ModelGateway Fails() => Then(500);

    /// <summary>Says this much, then nothing until the task is done.</summary>
    public ModelGateway Waits(string first, Task until, string rest) => Then((first, until, rest));

    private ModelGateway Then(object what)
    {
        lock (says) says.Enqueue(what);
        return this;
    }

    public static async Task<ModelGateway> StartAsync()
    {
        var g = new ModelGateway();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        g.app = builder.Build();
        g.app.MapPost("/v1/chat/completions", g.AnswerAsync);
        await g.app.StartAsync();
        g.Address = g.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return g;
    }

    private async Task AnswerAsync(HttpContext http)
    {
        var asked = await JsonNode.ParseAsync(http.Request.Body);
        object? next;
        lock (says)
        {
            Asked.Add(asked!);
            next = says.Count > 0 ? says.Dequeue() : new { content = new[] { "Fine." } };
        }

        if (next is int status)
        {
            http.Response.StatusCode = status;
            return;
        }

        http.Response.ContentType = "text/event-stream";
        if (next is ValueTuple<string, Task, string> slow)
        {
            await SendAsync(new { content = slow.Item1 });
            await slow.Item2.WaitAsync(http.RequestAborted);
            await SendAsync(new { content = slow.Item3 });
        }
        else
        {
            var said = JsonSerializer.SerializeToNode(next)!;
            if (said["tool"] is { } tool) await SendAsync(new { tool_calls = new[] { new { index = 0, id = "call_1", type = "function", function = new { name = (string)tool!, arguments = (string)said["arguments"]! } } } }, "tool_calls");
            else foreach (var piece in said["content"]!.AsArray()) await SendAsync(new { content = (string)piece! });
        }

        // As a real one does: an answer that never says it finished was cut off, and Foyer doesn't show it as whole.
        if (next is ValueTuple<string, Task, string> || next.GetType().GetProperty("content") is not null) await SendAsync(new { }, "stop");

        await http.Response.WriteAsync("data: [DONE]\n\n");

        async Task SendAsync(object delta, string? finish = null)
        {
            await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(new { choices = new[] { new { delta, finish_reason = finish } } })}\n\n");
            await http.Response.Body.FlushAsync();
        }
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();
}
