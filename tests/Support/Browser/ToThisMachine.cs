using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Foyer.Tests;

/// <summary>
/// A small SOCKS5 proxy for one container, to this machine's "localhost" and nowhere else: a test's browser never reaches the outside.
/// It listens only on this machine's address on the container's own network, and hangs up on anyone but that container.
/// </summary>
internal sealed class ToThisMachine : IDisposable
{
    private readonly IPAddress from;
    private readonly TcpListener listener;
    private static readonly ConcurrentQueue<string> Refused = new();

    public ToThisMachine(string container)
    {
        from = IPAddress.Parse(container);
        // Nothing is sent: it only says which of this machine's addresses the container is reached from.
        using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        route.Connect(from, 9);
        listener = new(((IPEndPoint)route.LocalEndPoint!).Address, 0);
        listener.Start();
        _ = AcceptAsync();
    }

    public EndPoint Address => listener.LocalEndpoint;

    /// <summary>Throws if a page asked the outside for anything since this was last called.</summary>
    public static void NothingOutside()
    {
        var asked = new List<string>();
        while (Refused.TryDequeue(out var one)) asked.Add(one);
        if (asked.Count > 0) throw new InvalidOperationException("A page, in this test or one beside it, asked for something outside this machine: " + string.Join(", ", asked));
    }

    public void Dispose() => listener.Dispose();

    private async Task AcceptAsync()
    {
        try
        {
            while (true) _ = PassOnAsync(await listener.AcceptTcpClientAsync());
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
        {
            // The run is over.
        }
    }

    private async Task PassOnAsync(TcpClient browser)
    {
        using var _ = browser;
        using var server = new TcpClient { NoDelay = true };
        try
        {
            if (!from.Equals(((IPEndPoint)browser.Client.RemoteEndPoint!).Address)) return;
            browser.NoDelay = true;
            var asked = browser.GetStream();
            if (await PortAsync(asked) is not { } port) return;
            try
            {
                await server.ConnectAsync(IPAddress.Loopback, port);
            }
            catch (SocketException)
            {
                await asked.WriteAsync(Answer(5));   // refused
                return;
            }

            await asked.WriteAsync(Answer(0));
            await Task.WhenAll(CopyAsync(browser, server), CopyAsync(server, browser));
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            // One of the two went away, as they do.
        }
    }

    /// <summary>The port asked for, or null when it isn't this machine's, which has then been said.</summary>
    private async Task<int?> PortAsync(NetworkStream asked)
    {
        var b = new byte[256];
        await asked.ReadExactlyAsync(b.AsMemory(0, 2));
        await asked.ReadExactlyAsync(b.AsMemory(0, b[1]));
        await asked.WriteAsync(new byte[] { 5, 0 });   // no password

        await asked.ReadExactlyAsync(b.AsMemory(0, 4));
        var (wants, kind) = (b[1], b[3]);
        if (kind == 3) await asked.ReadExactlyAsync(b.AsMemory(0, 1));
        var length = kind switch { 1 => 4, 4 => 16, _ => b[0] };
        await asked.ReadExactlyAsync(b.AsMemory(0, length + 2));
        // Chromium gives even an address as a name.
        var name = kind == 3 ? Encoding.ASCII.GetString(b, 0, length) : new IPAddress(b.AsSpan(0, length)).ToString();
        var here = name == "localhost" || (IPAddress.TryParse(name, out var address) && IPAddress.IsLoopback(address));
        var port = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(length));
        if (wants == 1 && here) return port;
        if (wants == 1 && (name, port) == ("fonts.googleapis.com", 80))
        {
            // The mock provider's sign-in page wants a font from there. It gets none, without the browser complaining or anyone outside being asked.
            await asked.WriteAsync(Answer(0));
            _ = await asked.ReadAsync(b);
            await asked.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/css\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
            asked.Socket.Shutdown(SocketShutdown.Send);
            await asked.CopyToAsync(Stream.Null);
            return null;
        }

        Refused.Enqueue($"{name}:{port} at {DateTime.Now:HH:mm:ss}");
        await asked.WriteAsync(Answer(2));   // not allowed
        return null;
    }

    private static byte[] Answer(byte what) => [5, what, 0, 1, 0, 0, 0, 0, 0, 0];

    private static async Task CopyAsync(TcpClient from, TcpClient to)
    {
        try
        {
            await from.GetStream().CopyToAsync(to.GetStream());
            to.Client.Shutdown(SocketShutdown.Send);
        }
        catch
        {
            // Broken off: the other way, which may be waiting for more, ends with it.
            from.Dispose();
            to.Dispose();
            throw;
        }
    }
}
