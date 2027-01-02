using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>The two-home test for what's said without a question: every hub there is, listened to in the first home while everything is changed in the other, and the other way about so that it's known to say anything.</summary>
public sealed class HubsTests(ByFilter homes, ITestOutputHelper output) : IClassFixture<ByFilter>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_hub_says_nothing_of_the_other_homes()
    {
        var hubs = homes.Foyer.Front.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<HubMetadata>() is not null && !e.RoutePattern.RawText!.EndsWith("/negotiate", StringComparison.Ordinal))
            .Select(e => (Route: "/" + e.RoutePattern.RawText!.Trim('/'), Hub: e.Metadata.GetMetadata<HubMetadata>()!.HubType)).DistinctBy(h => h.Route).ToList();
        Assert.True(hubs.Count >= 2, $"Only {hubs.Count} found.");
        List<string> wrong = [];
        using var browser = await homes.Foyer.SignInAsync("Alex");
        List<Line> here = [], there = [];
        try
        {
            foreach (var (route, hub) in hubs)
            {
                here.Add(await Line.OpenAsync(homes, browser, route, homes.First));
                there.Add(await Line.OpenAsync(homes, browser, route, homes.Other));
                // Each thing a page may say to it, about every kind of id there is: one of theirs is as one nobody has.
                foreach (var method in hub.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName && m.GetBaseDefinition().DeclaringType == hub))
                {
                    var table = method.GetParameters() is [] ? null : homes.Own.TableOf(MadeUpHome.Parts.First(p => hub.Assembly.GetName().Name!.StartsWith(p, StringComparison.OrdinalIgnoreCase)), method.GetParameters()[0].Name!);
                    if (method.GetParameters().Length > 0 && table is null) wrong.Add($"{route} {method.Name}: what its {method.GetParameters()[0].Name} is of isn't known.");
                    var id = table is null ? null : homes.Own.Pick([("id", table)], 0)["id"];
                    string[] Given(Func<string, string> as_) => id is null ? [] : [as_(id)];
                    var theirs = await here[^1].SayAsync(method.Name, Given(Theirs.IdOf));
                    var nobodys = await here[^1].SayAsync(method.Name, Given(i => Theirs.NobodysOf(i, 0)));
                    if (theirs != nobodys) wrong.Add($"{route} {method.Name}: {theirs} of theirs, and {nobodys} of what nobody has.");
                    await here[^1].SayAsync(method.Name, Given(i => i));
                    var own = await there[^1].SayAsync(method.Name, Given(Theirs.IdOf));
                    if (id is not null && own == theirs) wrong.Add($"{route} {method.Name} says the same in the home whose it is: {own}");
                }
            }

            foreach (var line in here.Concat(there)) line.Heard.Clear();
            // Sam is an adult there as well.
            using var other = (await homes.ApiAsync(homes.Foyer, "Sam")).In(homes.Other);
            using var first = await homes.ApiAsync(homes.Foyer, "Sam");
            var methods = new Methods(homes.Foyer, homes.Own);
            foreach (var method in methods.All.Where(m => m.OnlyLooks))
                foreach (var ask in methods.For(method, 0)) if (await Answers.AskAsync(first, ask.Request(i => i), Ct) is { IsFine: true } said) methods.Learn(method, said.Text);
            var done = 0;
            foreach (var method in methods.All.Where(m => !m.OnlyLooks && !m.Name.Contains("Push", StringComparison.Ordinal)))
                foreach (var ask in methods.For(method, 0)) if ((await Answers.AskAsync(other, ask.Request(Theirs.IdOf), Ct)).IsFine) done++;
            await Task.Delay(500, Ct);
            output.WriteLine($"{done} changes in the other home. Heard there: {string.Join(" ", there.Select(l => l.Heard.Count))}");
            Assert.True(done > 100, $"Only {done} changes were made.");
            foreach (var (line, hub) in here.Zip(hubs)) foreach (var said in line.Heard.Distinct().Take(5)) wrong.Add($"{hub.Route} said in the first home what was done in the other: {said}");
            foreach (var (line, hub) in there.Zip(hubs)) if (line.Heard.IsEmpty) wrong.Add($"{hub.Route} said nothing in the home where it was done either.");
            foreach (var (endpoint, notice) in homes.Foyer.Pushes.Sent) if (!endpoint.Contains(Theirs.Mark, StringComparison.OrdinalIgnoreCase)) wrong.Add($"A phone of the first home's was told of the other's: {notice}");
            output.WriteLine($"{homes.Foyer.Pushes.Sent.Count} notices.");
        }
        finally
        {
            foreach (var line in here.Concat(there)) line.Dispose();
        }

        foreach (var one in wrong) output.WriteLine("WRONG " + one);
        Assert.Empty(wrong);
    }

    /// <summary>A page's connection, as it comes over the wire, so that a message by any name is heard.</summary>
    private sealed class Line : IDisposable
    {
        private const char End = '\x1e';
        private readonly ClientWebSocket socket = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> asked = new();
        private int calls;

        public ConcurrentQueue<string> Heard { get; } = new();

        public static async Task<Line> OpenAsync(TwoHomes homes, HttpClient browser, string route, Guid home)
        {
            var line = new Line();
            using (var probe = new HttpRequestMessage(HttpMethod.Get, "/")) { using var _ = await browser.SendAsync(probe, Ct); line.socket.Options.SetRequestHeader("Cookie", string.Join("; ", probe.Headers.GetValues("Cookie"))); }
            line.socket.Options.SetRequestHeader(SecondHome.Header, home.ToString());
            line.socket.Options.SetRequestHeader("Origin", homes.Foyer.Address.GetLeftPart(UriPartial.Authority));
            await line.socket.ConnectAsync(new UriBuilder(new Uri(homes.Foyer.Address, route)) { Scheme = "ws" }.Uri, Ct);
            await line.SendAsync("""{"protocol":"json","version":1}""");
            _ = line.ListenAsync();
            return line;
        }

        private Task SendAsync(string text) => socket.SendAsync(Encoding.UTF8.GetBytes(text + End), WebSocketMessageType.Text, true, Ct);

        /// <summary>What it answers, or how it refuses.</summary>
        public async Task<string> SayAsync(string method, string[] with)
        {
            var id = $"{Interlocked.Increment(ref calls)}";
            var answer = asked[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await SendAsync(JsonSerializer.Serialize(new { type = 1, invocationId = id, target = method, arguments = with }));
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        }

        private async Task ListenAsync()
        {
            var (buffer, rest) = (new byte[16384], "");
            try
            {
                while (true)
                {
                    var got = await socket.ReceiveAsync(buffer, Ct);
                    if (got.MessageType == WebSocketMessageType.Close) return;
                    var parts = (rest + Encoding.UTF8.GetString(buffer, 0, got.Count)).Split(End);
                    rest = parts[^1];
                    foreach (var text in parts[..^1])
                    {
                        using var said = JsonDocument.Parse(text);
                        var type = said.RootElement.TryGetProperty("type", out var t) ? t.GetInt32() : 0;
                        if (type == 1) Heard.Enqueue(text);
                        if (type == 3) asked[said.RootElement.GetProperty("invocationId").GetString()!].TrySetResult(said.RootElement.TryGetProperty("error", out var error) ? "refused: " + error : "answered " + (said.RootElement.TryGetProperty("result", out var result) ? result.ToString() : ""));
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException) { }
        }

        public void Dispose() => socket.Dispose();
    }
}
