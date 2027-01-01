using System.Net;
using Foyer.Host.Lumen;
using Foyer.Host.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace Foyer.UnitTests;

public class ServiceReviewUnitTests
{
    /// <summary>A change laid over the configuration between the reading of the address and of the key.</summary>
    private sealed class Swapping : ConfigurationProvider, IConfigurationSource
    {
        private bool swapped;

        public Swapping() => (Data["Lumen:LiteLlm:BaseUrl"], Data["Lumen:LiteLlm:ApiKey"]) = ("http://one.example", "key-for-one");

        public override bool TryGet(string key, out string? value)
        {
            var found = base.TryGet(key, out value);
            if (!swapped && found && key.Equals("Lumen:LiteLlm:BaseUrl", StringComparison.OrdinalIgnoreCase))
            {
                swapped = true;
                (Data["Lumen:LiteLlm:BaseUrl"], Data["Lumen:LiteLlm:ApiKey"]) = ("http://two.example", "key-for-two");
            }

            // The key is read first or last as the binder pleases, so the swap is felt either way round.
            if (!swapped && found && key.Equals("Lumen:LiteLlm:ApiKey", StringComparison.OrdinalIgnoreCase))
            {
                swapped = true;
                (Data["Lumen:LiteLlm:BaseUrl"], Data["Lumen:LiteLlm:ApiKey"]) = ("http://two.example", "key-for-two");
            }

            return found;
        }

        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;
    }

    [Fact]
    public void A_key_is_never_read_with_another_gateways_address()
    {
        var options = LumenOptions.Of(new ConfigurationBuilder().Add(new Swapping()).Build());
        Assert.Equal(("http://two.example", "key-for-two"), (options.BaseUrl, options.ApiKey));
    }

    [Fact]
    public async Task Nothing_from_a_page_reaches_one_of_Foyers_own_containers_by_another_name()
    {
        IReadOnlySet<string> ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "postgres.invalid", "192.0.2.5" };
        var ct = TestContext.Current.CancellationToken;
        Assert.Empty(await HomeAddress.AllowedAsync("postgres.invalid", [IPAddress.Parse("192.0.2.9")], ours, ct));
        Assert.Equal([IPAddress.Parse("192.0.2.9")], await HomeAddress.AllowedAsync("elsewhere.example", [IPAddress.Parse("192.0.2.5"), IPAddress.Parse("192.0.2.9"), IPAddress.Loopback], ours, ct));
    }

    [Theory]
    [InlineData("rtsp://u:p@ss@192.0.2.20:554/s?a=b", "rtsp://192.0.2.20:554", "/s?a=b")]
    [InlineData("rtsp://192.0.2.20", "rtsp://192.0.2.20", "")]
    [InlineData("rtsp://u:12/3@192.0.2.20/s", null, null)]
    [InlineData("not an address", null, null)]
    public void An_address_is_taken_apart_only_where_its_parts_are_certain(string said, string? origin, string? after)
    {
        var parts = ServiceKind.Split(said);
        Assert.Equal((origin, after), (parts?.Origin, parts?.After));
    }
}
