using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using Prospera.Contracts.V1;
using Prospera.Server.Mcp;

namespace Prospera.IntegrationTests;

/// <summary>
/// Foyer's assistants have no tools of Prospera's yet. So that what the tools say stays tested all the same, this answers them at <c>/prospera/mcp</c>, in front of
/// the host of a test that asks for it. The sign-in is Foyer's own for its assistants, and so is each call to the API: <see cref="Proof"/> stands in for the front's word.
/// </summary>
internal static class AssistantDoor
{
    /// <summary>The scope that the mock provider gives an assistant's token for.</summary>
    public const string TokenScope = "assistant_read";

    /// <summary>What Foyer has to be told of the assistant the mock provider knows.</summary>
    public static readonly IReadOnlyDictionary<string, string> Settings = new Dictionary<string, string> { ["Auth:AssistantScope"] = "assistant", ["Auth:Assistants:helper"] = "Helper" };

    /// <summary>Every method of Prospera's: what stops an assistant at the unmarked ones must be Prospera itself.</summary>
    private static readonly string[] Everything =
    [
        .. typeof(Person).Assembly.GetTypes().Select(t => t.GetProperty("Descriptor", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null))
            .OfType<Google.Protobuf.Reflection.ServiceDescriptor>().Where(s => s.FullName.StartsWith("prospera.", StringComparison.Ordinal)).SelectMany(s => s.Methods).Select(m => m.Name),
    ];

    public static void AddAssistantDoor(this IServiceCollection services)
    {
        // The same library serves Foyer's own server for assistants, with one set of options for both: in these hosts it is Prospera's.
        services.RemoveAll<McpServerTool>();
        services.AddAssistants();
        // Foyer's comes first, and lets nothing past it.
        services.PostConfigure<McpServerOptions>(o => o.Filters.Request.CallToolFilters.RemoveAt(0));
        services.PostConfigure<HttpServerTransportOptions>(o => o.ConfigureSessionOptions = null);
        // Tests ask more in a minute than an assistant may. One of them puts the limit back.
        services.AddSingleton(new AssistantLimit(100_000));
        services.AddSingleton<IStartupFilter, Door>();
    }

    /// <summary>The front's word, made as <c>AssistantProof</c> makes it, that this token may be used for these methods, or for any. It lasts as long as a test may.</summary>
    public static string Proof(IServiceProvider services, string token, params string[] methods) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("foyer.assistant-call.v1").Protect(JsonSerializer.Serialize(new
        {
            Token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), Part = "prospera", Methods = methods.Length > 0 ? methods : Everything, Until = DateTimeOffset.UtcNow.AddMinutes(10),
        }));

    /// <summary>Foyer's mock sign-in, which also knows an assistant of anyone's: the client id asked with is the person.</summary>
    public static byte[] ProviderWithAssistants(string config)
    {
        var root = JsonNode.Parse(config)!;
        root["tokenCallbacks"]![0]!["requestMappings"]!.AsArray().Insert(0, JsonNode.Parse($$"""
            { "requestParam": "scope", "match": "(?i).*\\b{{TokenScope}}\\b.*", "claims": { "aud": ["foyer-api"], "azp": "helper", "scp": "assistant", "roles": ["parent"], "sub": "${clientId}", "name": "${clientId}" } }
            """));
        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    private sealed class Door : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // The limit's timer never stops, and would keep this server for as long as the process runs by what flows into it.
            using var _ = ExecutionContext.SuppressFlow();
            app.MapWhen(c => c.Request.Path.StartsWithSegments(McpSetup.Path), door =>
            {
                door.UseRouting();
                door.Use(async (context, rest) =>
                {
                    // Foyer takes an assistant's token by itself only at its own server's address.
                    var path = context.Request.Path;
                    context.Request.Path = "/mcp";
                    context.User = (await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme)).Principal ?? new ClaimsPrincipal();
                    context.Request.Path = path;
                    if (!context.User.HasClaim(c => c.Type == Foyer.Roles.AssistantClaim))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }

                    context.Items[Foyer.AssistantCall.Item] = Proof(context.RequestServices, context.Request.Headers.Authorization.ToString()["Bearer ".Length..]);
                    await rest(context);
                });
                door.UseAuthorization();
                door.UseRateLimiter(); // after authorization: strangers can't use the limit up
                door.UseEndpoints(e => e.MapGroup("/prospera").MapAssistants());
            });
            next(app);
        };
    }
}
