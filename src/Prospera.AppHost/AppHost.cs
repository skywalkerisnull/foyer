// Local development composition (ARCH-045): Postgres, the mock OIDC provider, and the all-in-one server.
var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres").WithImageTag("17-alpine").WithDataVolume("prospera-dev-pg");
var db = postgres.AddDatabase("prospera");

var oidc = builder.AddContainer("oidc", "ghcr.io/navikt/mock-oauth2-server", "8.1.0")
    .WithHttpEndpoint(port: 8092, targetPort: 8080, name: "http")
    .WithBindMount("../../deploy/mock-oidc.json", "/config/mock-oidc.json", isReadOnly: true)
    .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json");

var server = builder.AddDotnetProject("server", "../Prospera.Server/Prospera.Server.csproj")
    .WithHttpEndpoint(port: 8093, name: "http")
    .WithReference(db)
    .WaitFor(db)
    .WaitFor(oidc)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Auth__Authority", "http://localhost:8092/prospera")
    .WithEnvironment("Auth__MockSignIn", "true")
    .WithEnvironment("Auth__InventedData", "true")
    .WithEnvironment("Auth__AssistantAudience", "prospera-assistant-api")
    .WithEnvironment("Auth__AssistantScope", "assistant_read")
    .WithEnvironment("Auth__AssistantClientId", "prospera-assistant")
    .WithEnvironment("Auth__RequireHttpsMetadata", "false");

server.WithEnvironment(ctx => ctx.EnvironmentVariables["Api__BaseUrl"] = server.GetEndpoint("http"));

builder.Build().Run();
