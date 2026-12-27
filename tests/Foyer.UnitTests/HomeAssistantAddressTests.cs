using System.Net;
using Foyer.Host.Connections;

namespace Foyer.UnitTests;

public sealed class HomeAssistantAddressTests
{
    [Theory]
    [InlineData("192.168.1.20", true, true)]
    [InlineData("10.0.0.5", true, true)]
    [InlineData("172.18.0.4", false, true)]
    [InlineData("fd00::20", true, true)]
    [InlineData("::ffff:192.168.1.20", true, true)]
    // Foyer itself, and where clouds keep their keys.
    [InlineData("127.0.0.1", true, false)]
    [InlineData("::1", false, false)]
    [InlineData("::ffff:127.0.0.1", true, false)]
    [InlineData("0.0.0.0", true, false)]
    [InlineData("169.254.169.254", true, false)]
    [InlineData("fe80::1", true, false)]
    [InlineData("224.0.0.1", true, false)]
    // Outside the house only over https: the token goes with it.
    [InlineData("93.184.216.34", true, false)]
    [InlineData("93.184.216.34", false, true)]
    public void Only_the_house_or_somewhere_private_to_it(string address, bool plain, bool may) => Assert.Equal(may, HomeAssistantLink.MayReach(IPAddress.Parse(address), plain));

    [Fact]
    public void Never_foyer_itself()
    {
        var ours = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address);
        Assert.All(ours, a => Assert.False(HomeAssistantLink.MayReach(a, plain: false)));
    }

    [Theory]
    [InlineData("192.168.1.20:8123", "http://192.168.1.20:8123/")]
    [InlineData(" https://house.example.com/lovelace/0?x=1 ", "https://house.example.com/")]
    [InlineData("ftp://192.168.1.20", null)]
    [InlineData("http://me:pw@192.168.1.20", null)]
    [InlineData("http://", null)]
    [InlineData("", null)]
    public void An_address_is_kept_without_the_rest(string said, string? kept) => Assert.Equal(kept, HomeAssistantLink.Read(said));
}
