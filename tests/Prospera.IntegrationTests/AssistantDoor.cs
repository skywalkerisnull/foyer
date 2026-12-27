using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using Prospera.Server;
using Prospera.Server.Auth;
using Prospera.Server.Mcp;

namespace Prospera.IntegrationTests;

/// <summary>
/// Foyer has no way in for AI assistants: <c>/prospera/mcp</c> isn't mapped (<see cref="ArrangementTests"/>). So that what they would be told
/// stays tested all the same, this puts the MCP server, and the API as its tools call it, in front of the host of a test that asks for it.
/// </summary>
internal static class AssistantDoor
{
    private static readonly PathString Metadata = "/.well-known/oauth-protected-resource" + AssistantAuth.Path;

    public static void AddAssistantDoor(this IServiceCollection services, string issuer)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Authority"] = issuer, ["Auth:RequireHttpsMetadata"] = "false", ["Auth:MockSignIn"] = "true", ["Auth:InventedData"] = "true",
            ["Auth:AssistantAudience"] = "prospera-assistant-api", ["Auth:AssistantScope"] = "assistant_read", ["Auth:AssistantClientId"] = "prospera-assistant",
        }).Build();
        // The same library serves Foyer's own server for assistants, with one set of options for both: in these hosts it is Prospera's.
        services.RemoveAll<McpServerTool>();
        Assert.True(services.AddAssistants(settings));
        services.PostConfigure<HttpServerTransportOptions>(o => o.ConfigureSessionOptions = null);
        // Tests ask more in a minute than an assistant may. One of them puts the limit back.
        services.AddSingleton(new AssistantLimit(100_000));
        services.AddSingleton<IStartupFilter, Door>();
    }

    /// <summary>Foyer's mock sign-in, which also knows an assistant and some that aren't quite.</summary>
    public static byte[] ProviderWithAssistants(string config)
    {
        var root = JsonNode.Parse(config)!;
        var mappings = root["tokenCallbacks"]![0]!["requestMappings"]!.AsArray();
        foreach (var (scope, client, role, scopes) in ((string, string, string?, string?)[])
        [
            ("assistant_read", "prospera-assistant", "parent", "other assistant_read"), ("assistant_no_scope", "prospera-assistant", "parent", null),
            ("assistant_other_client", "another-client", "parent", "assistant_read"), ("assistant_no_role", "prospera-assistant", null, "assistant_read"),
        ])
        {
            var claims = new JsonObject { ["aud"] = new JsonArray("prospera-assistant-api"), ["azp"] = client, ["sub"] = "${clientId}", ["name"] = "${clientId}" };
            if (role is not null) claims["roles"] = new JsonArray(role);
            if (scopes is not null) claims["scp"] = scopes;
            mappings.Insert(0, new JsonObject { ["requestParam"] = "scope", ["match"] = $"(?i).*\\b{scope}\\b.*", ["claims"] = claims });
        }

        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    private sealed class Door : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.MapWhen(IsAssistants, door =>
            {
                door.UseRouting();
                // Foyer's server says where to sign in for any address, so Prospera's is asked first.
                door.Use(async (context, rest) =>
                {
                    var provider = context.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>();
                    if (await provider.GetHandlerAsync(context, AssistantAuth.SignInScheme) is IAuthenticationRequestHandler ours && await ours.HandleRequestAsync()) return;
                    await rest(context);
                });
                door.UseAuthentication();
                // Foyer's own choice between cookie and bearer knows no assistants.
                door.Use(async (context, rest) =>
                {
                    // With the tools' secret only an assistant's token counts, and never a person's own.
                    if (!context.Request.Path.StartsWithSegments(AssistantAuth.Path)) context.User = (await context.AuthenticateAsync(AssistantAuth.Scheme)).Principal ?? new();
                    await rest(context);
                });
                door.UseAuthorization();
                door.UseRateLimiter(); // after authorization: strangers can't use the limit up
                door.UseEndpoints(e =>
                {
                    var routes = e.MapGroup("/prospera");
                    new ProsperaModule().Map(routes);
                    routes.MapAssistants();
                });
            });
            next(app);
        };

        private static bool IsAssistants(HttpContext context) =>
            context.Request.Path.StartsWithSegments(AssistantAuth.Path) || context.Request.Path.StartsWithSegments(Metadata)
            || (context.Request.Path.StartsWithSegments("/prospera") && context.RequestServices.GetRequiredService<AssistantLoopback>().Signed(context.Request));
    }
}
