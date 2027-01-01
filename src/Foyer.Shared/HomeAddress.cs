using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;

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
    /// <param name="ours">The names of Foyer's own containers (<see cref="Ours"/>), which nothing from a page reaches either.</param>
    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Connect(Func<bool> applies, Func<IReadOnlySet<string>> ours) => async (context, ct) =>
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        if (applies())
        {
            addresses = await AllowedAsync(context.DnsEndPoint.Host, addresses, ours(), ct);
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

    /// <summary>Which of a host's addresses something given on a page may go to.</summary>
    public static async Task<IPAddress[]> AllowedAsync(string host, IPAddress[] addresses, IReadOnlySet<string> ours, CancellationToken ct)
    {
        if (ours.Contains(host.TrimEnd('.'))) return [];
        var theirs = new HashSet<IPAddress>();
        foreach (var name in ours)
        {
            try
            {
                theirs.UnionWith(await Dns.GetHostAddressesAsync(name, ct));
            }
            catch (Exception e) when (e is SocketException or ArgumentException)
            {
            }
        }

        return [.. addresses.Where(a => !IsNever(a) && !theirs.Contains(a))];
    }

    /// <summary>The containers Foyer has for itself, by the names its own configuration calls them, and the usual ones.</summary>
    public static IReadOnlySet<string> Ours(IConfiguration configuration)
    {
        var ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "localhost", "postgres", "foyer" };
        var database = new DbConnectionStringBuilder { ConnectionString = configuration.GetConnectionString("foyer") ?? "" };
        var hosts = database.TryGetValue("Host", out var said) || database.TryGetValue("Server", out said) ? said as string : null;
        foreach (var host in (hosts ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) ours.Add(host.Split(':')[0]);
        var addresses = configuration.GetSection("Remote").AsEnumerable().Concat(configuration.GetSection("Self").AsEnumerable()).Select(c => c.Value)
            .Append(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]).Append(configuration["Files:Endpoint"]);
        foreach (var address in addresses)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var at) && at.Host.Length > 0) ours.Add(at.IdnHost);
        }

        return ours;
    }

    /// <summary>Where a server's configuration says a service's values came from a page rather than its files.</summary>
    public static string FromPage(string service) => "Services:Page:" + service;
}
