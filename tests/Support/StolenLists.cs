using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Foyer.Tests;

/// <summary>Stands in for Pwned Passwords: it has these and no others, and answers with padding beside them.</summary>
public sealed class StolenLists : HttpMessageHandler
{
    public HashSet<string> Has { get; } = ["four words everybody has"];
    public bool Answering { get; set; } = true;
    /// <summary>All it was ever told.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Asked { get; } = new();
    /// <summary>Whether everything it was asked was marked as not for the traces.</summary>
    public bool Secretly { get; private set; } = true;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Asked.Enqueue($"{request.Method} {request.RequestUri} {string.Join(' ', request.Headers.Select(h => $"{h.Key}={string.Join(',', h.Value)}"))} {request.Content?.ToString() ?? "-"}");
        Secretly &= request.Options.TryGetValue(Foyer.Host.Calendar.WebCalendars.Secret, out _);
        if (!Answering) throw new HttpRequestException("It isn't there.");
        var start = request.RequestUri!.AbsolutePath[^5..];
#pragma warning disable CA5350 // As the real one is kept.
        var lines = Has.Select(p => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(p)))).Where(h => h.StartsWith(start, StringComparison.Ordinal)).Select(h => h[5..] + ":12");
#pragma warning restore CA5350
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Join("\r\n", lines.Append(new string('0', 35) + ":0"))) });
    }
}
