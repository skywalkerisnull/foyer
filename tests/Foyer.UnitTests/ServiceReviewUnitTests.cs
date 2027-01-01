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

    /// <summary>The name Coles is asked under is one household's agreement with a partner. A new one starts without, and nothing in the repository gives it another's (ADR-0026).</summary>
    [Fact]
    public void A_new_household_is_given_nobodys_name_at_coles()
    {
        Assert.False(ServiceKind.Coles.IsSet(ServiceKind.Coles.Read(new ConfigurationBuilder().Build())));
        Assert.False(new Mise.Server.Coles.ColesOptions { Enabled = true }.CanSearch);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Foyer.slnx"))) root = root.Parent!;
        var given = Directory.EnumerateFiles(Path.Combine(root.FullName, "deploy"), "*", SearchOption.AllDirectories).Where(f => !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal))
            .Concat(Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Foyer.Host"), "appsettings*.json"))
            .SelectMany(File.ReadLines).Where(l => l.Contains("COLES_SEARCH_PARTNER", StringComparison.Ordinal) || l.Contains("SearchPartner", StringComparison.Ordinal)).Select(l => l.Trim()).Distinct();
        Assert.Equal(["#COLES_SEARCH_PARTNER=", "Coles__SearchPartner: ${COLES_SEARCH_PARTNER:-}"], given.Order(StringComparer.Ordinal));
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
        var ours = new OurAddresses(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "postgres.invalid", "192.0.2.5" }, [("192.0.2.8", 8333)]);
        var ct = TestContext.Current.CancellationToken;
        IPAddress five = IPAddress.Parse("192.0.2.5"), eight = IPAddress.Parse("192.0.2.8"), nine = IPAddress.Parse("192.0.2.9");
        Assert.Empty(await HomeAddress.AllowedAsync("postgres.invalid", 80, [nine], ours, ct));
        Assert.Equal([nine], await HomeAddress.AllowedAsync("elsewhere.example", 80, [five, nine, IPAddress.Loopback], ours, ct));
        // Outside Foyer's own containers, only what's listened on there.
        Assert.Equal([eight], await HomeAddress.AllowedAsync("elsewhere.example", 4000, [eight], ours, ct));
        Assert.Empty(await HomeAddress.AllowedAsync("elsewhere.example", 8333, [eight], ours, ct));
    }

    [Theory]
    [InlineData("::ffff:192.0.2.5", "192.0.2.5")]
    [InlineData("192.0.2.5", "::ffff:192.0.2.5")]
    public async Task An_IPv4_address_written_inside_IPv6_is_the_same_one(string theirs, string asked)
    {
        var ct = TestContext.Current.CancellationToken;
        var ours = new OurAddresses(new HashSet<string> { theirs }, []);
        Assert.Empty(await HomeAddress.AllowedAsync("elsewhere.example", 5432, [IPAddress.Parse(asked)], ours, ct));
        var listening = new OurAddresses(new HashSet<string>(), [(theirs, 5432)]);
        Assert.Empty(await HomeAddress.AllowedAsync("elsewhere.example", 5432, [IPAddress.Parse(asked)], listening, ct));
    }

    [Fact]
    public void The_file_store_that_comes_with_Foyer_is_one_of_its_containers_and_one_elsewhere_is_not()
    {
        static OurAddresses Of(string endpoint) => HomeAddress.Ours(new ConfigurationBuilder().AddInMemoryCollection([new("Files:Endpoint", endpoint)]).Build());
        Assert.Contains("files", Of("http://files:8333").Containers);
        Assert.DoesNotContain("192.0.2.8", Of("http://192.0.2.8:8333").Containers);
        Assert.Contains(("192.0.2.8", 8333), Of("http://192.0.2.8:8333").Listeners);
    }

    [Theory]
    [InlineData("rtsp://u:p@ss@192.0.2.20:554/s?a=b", "rtsp://192.0.2.20:554", "/s?a=b")]
    [InlineData("rtsp://192.0.2.20", "rtsp://192.0.2.20", "")]
    [InlineData("rtsp://u:12/3@192.0.2.20/s", null, null)]
    [InlineData("not an address", null, null)]
    public void An_address_is_taken_apart_only_where_its_parts_are_certain(string said, string? origin, string? after)
    {
        var parts = HomeAddress.Split(said);
        Assert.Equal((origin, after), (parts?.Origin, parts?.After));
    }
}
