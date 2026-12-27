using System.Net;
using System.Net.Sockets;

namespace Foyer.Tests;

/// <summary>
/// Ports for the servers tests start. One that's merely free now can be anybody's by the time it's used: test programs run side by side, and the
/// system gives the usual ones to every connection made. These are from below those, and kept from other test programs until this one ends.
/// </summary>
internal static class Ports
{
    private const int From = 20_000, To = 32_000;
    private static readonly List<FileStream> Kept = [];

    public static int Free()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "foyer-test-ports")).FullName;
        lock (Kept)
        {
            for (var n = 0; n < 1000; n++)
            {
                var port = Random.Shared.Next(From, To);
                FileStream mine;
                try { mine = new(Path.Combine(folder, $"{port}"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { continue; }   // another's
                if (IsFree(IPAddress.Loopback, port) && IsFree(IPAddress.IPv6Loopback, port))
                {
                    Kept.Add(mine);
                    return port;
                }

                mine.Dispose();
            }
        }

        throw new InvalidOperationException("No free port.");
    }

    private static bool IsFree(IPAddress address, int port)
    {
        try
        {
            using var listener = new TcpListener(address, port);
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
