using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Server;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

public class ClientAloneTests
{
    /// <summary>The front has only the client of a part that runs in another container, beside what Foyer gives every part.</summary>
    [Fact]
    public void A_front_without_Prosperas_own_services_can_make_its_client()
    {
        var services = new ServiceCollection();
        services.AddHttpContextAccessor();
        services.AddTransient<Foyer.AccessTokenHandler>();
        services.AddLogging().AddSingleton(TimeProvider.System).AddSingleton<Foyer.ISettings, AssistantToolsTests.Usual>().AddSingleton<Foyer.IZones, AssistantToolsTests.Usual>();
        services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        new ProsperaModule().AddClient(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ProsperaApiClient>());
        // Its tools run in the front too.
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Prospera.Server.Mcp.AssistantGate>());
    }
}
