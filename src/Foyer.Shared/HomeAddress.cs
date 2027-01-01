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
    /// <summary>An IPv4 address written inside IPv6 is that address, and is compared as it.</summary>
    private static IPAddress Unwrapped(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    public static bool IsNever(IPAddress address)
    {
        address = Unwrapped(address);
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6Multicast) return true;
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork ? b[0] == 0 || (b[0] == 169 && b[1] == 254) || b[0] >= 224 : address.Equals(IPAddress.Parse("fd00:ec2::254"));
    }

    /// <summary>Connects only where an address may be, looked up at the moment of connecting, so a name can't point elsewhere between.</summary>
    /// <param name="applies">Whether the address came from a page. What the server's files say is whoever has the server's own business.</param>
    /// <param name="ours">What is Foyer's own (<see cref="Ours"/>), which nothing from a page reaches either.</param>
    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Connect(Func<bool> applies, Func<OurAddresses> ours) => async (context, ct) =>
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        if (applies())
        {
            addresses = await AllowedAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, addresses, ours(), ct);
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

    /// <summary>Which of a host's addresses something given on a page may go to, on that port.</summary>
    public static async Task<IPAddress[]> AllowedAsync(string host, int port, IPAddress[] addresses, OurAddresses ours, CancellationToken ct)
    {
        host = host.TrimEnd('.');
        if (ours.Containers.Contains(host) || ours.Listeners.Any(l => l.Port == port && l.Host.Equals(host, StringComparison.OrdinalIgnoreCase))) return [];
        var theirs = new HashSet<IPAddress>();
        foreach (var name in ours.Containers.Concat(ours.Listeners.Where(l => l.Port == port).Select(l => l.Host)))
        {
            try
            {
                theirs.UnionWith((IPAddress.TryParse(name, out var said) ? [said] : await Dns.GetHostAddressesAsync(name, ct)).Select(Unwrapped));
            }
            catch (Exception e) when (e is SocketException or ArgumentException)
            {
            }
        }

        return [.. addresses.Where(a => !IsNever(a) && !theirs.Contains(Unwrapped(a)))];
    }

    /// <summary>
    /// What Foyer has for itself, as its own configuration says it. Its containers are nothing's to reach, on any port. What it uses outside them, such as a database, a file store or a trace collector, may
    /// share a machine with a gateway or a camera, so there it's only what they listen on.
    /// </summary>
    public static OurAddresses Ours(IConfiguration configuration)
    {
        var containers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "localhost", "postgres", "foyer" };
        foreach (var address in configuration.GetSection("Remote").AsEnumerable().Concat(configuration.GetSection("Self").AsEnumerable()).Select(c => c.Value))
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var at) && at.Host.Length > 0) containers.Add(at.IdnHost);
        }

        var listeners = new List<(string Host, int Port)>();
        var database = new DbConnectionStringBuilder { ConnectionString = configuration.GetConnectionString("foyer") ?? "" };
        var hosts = database.TryGetValue("Host", out var said) || database.TryGetValue("Server", out said) ? said as string : null;
        var usual = database.TryGetValue("Port", out var port) && int.TryParse(port as string, out var number) ? number : 5432;
        foreach (var host in (hosts ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = host.Split(':');
            listeners.Add((parts[0], parts.Length == 2 && int.TryParse(parts[1], out var own) ? own : usual));
        }

        if (Uri.TryCreate(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"], UriKind.Absolute, out var traces) && traces.Host.Length > 0) listeners.Add((traces.IdnHost, traces.Port));
        if (Uri.TryCreate(configuration["Files:Endpoint"], UriKind.Absolute, out var files) && files.Host.Length > 0)
        {
            // The file store that comes with Foyer, by its name in the compose file, is one of its containers.
            if (files.IdnHost == "files") containers.Add(files.IdnHost);
            else listeners.Add((files.IdnHost, files.Port));
        }

        return new(containers, listeners);
    }

    /// <summary>
    /// An address in its parts: what's before the last <c>@</c>, where it leads, and what follows that. Null when it can't be told for sure which is which, such as a password with a slash in it written as it is,
    /// and then none of it is to be shown.
    /// </summary>
    public static (string UserInfo, string Origin, string After)? Split(string said)
    {
        var start = said.IndexOf("://", StringComparison.Ordinal) + 3;
        if (start < 4) return null;
        var after = said[start..];
        var at = after.LastIndexOf('@');
        var who = at < 0 ? "" : after[..at];
        if (who.IndexOfAny(['/', '?', '#']) >= 0) return null;
        var there = after[(at + 1)..];
        var end = there.IndexOfAny(['/', '?', '#']);
        var origin = said[..start] + (end < 0 ? there : there[..end]);
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? (who, origin, end < 0 ? "" : there[end..]) : null;
    }

    /// <summary>Where a server's configuration says a service's values came from a page rather than its files.</summary>
    public static string FromPage(string service) => "Services:Page:" + service;
}

/// <summary>See <see cref="HomeAddress.Ours"/>.</summary>
public sealed record OurAddresses(IReadOnlySet<string> Containers, IReadOnlyList<(string Host, int Port)> Listeners);
