using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Foyer.Host.Lumen;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests;

public class GatewayTests
{
    /// <summary>Says the same thing for as long as it's read, up to far more than anyone should.</summary>
    private sealed class Endless(string first, string then) : Stream
    {
        private const long End = 64_000_000;
        public long Taken { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (Taken >= End) return 0;
            var what = Encoding.UTF8.GetBytes(Taken == 0 ? first + then : then);
            var n = 0;
            for (; n + what.Length <= buffer.Length; n += what.Length) what.CopyTo(buffer[n..]);
            if (n == 0) throw new InvalidOperationException("Too small a block.");
            Taken += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Clients(Stream says) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(says) });
    }

    [Theory]
    [InlineData("data: ", "aaaaaaaa", 2_000_000)]
    [InlineData("", ": still here\n", 9_000_000)]
    [InlineData("", "\n", 9_000_000)]
    [InlineData("", "data: {\"choices\":[]}\n", 9_000_000)]
    public async Task One_that_never_stops_is_hung_up_on(string first, string then, long most)
    {
        var stream = new Endless(first, then);
        var gateway = new Gateway(new Clients(stream), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Lumen:LiteLlm:BaseUrl"] = "http://gateway.example", ["Lumen:LiteLlm:DefaultModel"] = "mock", ["Lumen:SentTo"] = "Nobody" }).Build(), new Chosen(), TimeProvider.System);
        var gamma = new Gamma();
        var going = await Outgoing.OpenAsync(new("mock", "Mock", "Nobody"), [gamma.Info], _ => gamma, null!, TimeSpan.FromSeconds(10), TimeProvider.System, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<NoAnswerException>(async () =>
        {
            await foreach (var _ in gateway.AskAsync(gateway.Now(), going, new JsonArray(), false, 100, null, TestContext.Current.CancellationToken)) { }
        });
        Assert.InRange(stream.Taken, 1, most);
    }
}
