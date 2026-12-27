using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>One part calling another's API as the person: their token goes to Foyer's front and nowhere else.</summary>
public class OtherPartClientTests
{
    public sealed class Client(HttpClient http)
    {
        public Uri? Address => http.BaseAddress;
    }

    private static ServiceProvider Build(params (string Key, string Value)[] settings)
    {
        var services = new ServiceCollection().AddHttpContextAccessor().AddTransient<AccessTokenHandler>();
        services.AddOtherPartClient<Client>(new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build(), TimeSpan.FromSeconds(2));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task It_follows_nothing_keeps_nothing_and_goes_through_nobody()
    {
        await using var services = Build();
        var handler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(nameof(Client));
        while (handler is DelegatingHandler { InnerHandler: { } inner }) handler = inner;
        var wire = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.Equal((false, false, false), (wire.AllowAutoRedirect, wire.UseCookies, wire.UseProxy));
    }

    [Theory]
    [InlineData("potager"), InlineData("potager, mise")]
    public void Without_the_front_here_it_must_be_told_where_the_front_is(string modules)
    {
        foreach (var said in new[] { [("Modules", modules)], new[] { ("Modules", modules), ("Self:FrontUrl", " ") } })
        {
            Assert.Contains("Self:FrontUrl", Assert.Throws<InvalidOperationException>(() => Build(said)).Message);
        }

        using var told = Build(("Modules", modules), ("Self:FrontUrl", "http://foyer:8080/"));
        Assert.Equal("http://foyer:8080/", told.GetRequiredService<Client>().Address!.ToString());
    }

    [Theory]
    [InlineData(""), InlineData("Foyer,potager")]
    public void With_the_front_here_it_calls_itself(string modules)
    {
        using var services = Build(("Modules", modules), ("Self:BaseUrl", "http://127.0.0.1:5000/"));
        Assert.Equal("http://127.0.0.1:5000/", services.GetRequiredService<Client>().Address!.ToString());
    }
}
