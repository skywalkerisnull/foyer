using System.Net;
using System.Net.Sockets;

namespace Foyer;

/// <summary>
/// An address given on a page for something Foyer is to call: a gateway or a camera, which may well be on the home's own network, unlike anything <see cref="SafeHttp"/> fetches. What it may never be is this
/// machine itself, a link-local address (where a cloud keeps its machines' own secrets) or one of the containers Foyer has for itself.
/// </summary>
public static class HomeAddress
{
    public static bool IsNever(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6Multicast) return true;
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork ? b[0] == 0 || (b[0] == 169 && b[1] == 254) || b[0] >= 224 : address.Equals(IPAddress.Parse("fd00:ec2::254"));
    }

    /// <summary>Connects only where an address may be, looked up at the moment of connecting, so a name can't point elsewhere between.</summary>
    /// <param name="applies">Whether the address came from a page. What the server's files say is whoever has the server's own business.</param>
    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Connect(Func<bool> applies) => async (context, ct) =>
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        if (applies())
        {
            addresses = [.. addresses.Where(a => !IsNever(a))];
            if (addresses.Length == 0) throw new HttpRequestException("That address isn't one Foyer may call.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    };

    /// <summary>Where a server's configuration says a service's values came from a page rather than its files.</summary>
    public static string FromPage(string service) => "Services:Page:" + service;
}
