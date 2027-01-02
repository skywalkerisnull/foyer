using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Foyer.Host.Remembering;
using Foyer.Tests;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace Foyer.IntegrationTests;

/// <summary>Two containers on one database, with Valkey behind what they remember and without (ADR-0028, section 7).</summary>
public class ValkeyTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Remembered<string> Kind = new("a.shared", TimeSpan.FromHours(1), s => s.Length) { Shared = true };

    private static ServiceProvider Container(Valkey valkey, string keys)
    {
        var said = new ConfigurationBuilder().AddInMemoryCollection([new("Memory:Store", "valkey"), new("Memory:Address", valkey.Address), new("DataProtection:KeysPath", keys)]).Build();
        var all = new ServiceCollection().AddLogging().AddSingleton(new ChosenMemory(said)).AddSingleton<ValkeyLink>();
        all.AddDataProtection().SetApplicationName("foyer").PersistKeysToFileSystem(new(keys));
        return all.BuildServiceProvider();
    }

    private static async Task<HomeMemory> MemoryAsync(ServiceProvider container)
    {
        var link = container.GetRequiredService<ValkeyLink>();
        await link.ConnectAsync(Ct);
        await link.Memory!.LookAsync(Ct);
        return new(1 << 20, link.Memory, "1");
    }

    private static async Task<string> AskAsync(HomeMemory memory, Guid home, string answer)
    {
        using var _ = CurrentHome.Be(home);
        return await memory.OfAsync(Kind, "7", _ => Task.FromResult(answer), Ct);
    }

    [Fact]
    public async Task One_container_has_what_another_worked_out_and_nobody_else_can_read_it()
    {
        await using var valkey = await Valkey.StartAsync();
        var (keys, home) = (Directory.CreateTempSubdirectory("foyer-keys-").FullName, Guid.NewGuid());
        await using var one = Container(valkey, keys);
        using var here = await MemoryAsync(one);
        Assert.Equal("Oats", await AskAsync(here, home, "Oats"));

        await using var raw = await ConnectionMultiplexer.ConnectAsync(valkey.Address);
        var db = raw.GetDatabase();
        var held = raw.GetServers().Single().Keys().ToList();
        Assert.Contains($"foyer:{home:N}/a.shared/r1/7", held.Select(k => k.ToString()));
        foreach (var key in held)
        {
            // Each goes by itself after a while.
            Assert.NotNull(await db.KeyTimeToLiveAsync(key));
            foreach (var part in await db.HashGetAllAsync(key)) Assert.DoesNotContain("Oats", Encoding.UTF8.GetString((byte[])part.Value!), StringComparison.Ordinal);
        }

        await using var two = Container(valkey, keys);
        using var there = await MemoryAsync(two);
        Assert.Equal("Oats", await AskAsync(there, home, "worked out again"));
        Assert.Equal("another's", await AskAsync(there, Guid.NewGuid(), "another's"));

        await using var strange = Container(valkey, Directory.CreateTempSubdirectory("foyer-keys-").FullName);
        using var alone = await MemoryAsync(strange);
        Assert.False(strange.GetRequiredService<ValkeyLink>().Memory!.IsInUse);
        Assert.Equal("its own", await AskAsync(alone, home, "its own"));
    }

    [Fact]
    public async Task One_that_says_nothing_holds_nobody_up_for_long()
    {
        await using var valkey = await Valkey.StartAsync();
        await using var container = Container(valkey, Directory.CreateTempSubdirectory("foyer-keys-").FullName);
        using var memory = await MemoryAsync(container);
        var link = container.GetRequiredService<ValkeyLink>();
        Assert.True(link.Memory!.IsInUse);
        await valkey.PauseAsync();
        var took = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) Assert.Equal($"{i}", await AskAsync(memory, Guid.NewGuid(), $"{i}"));
        // The first finds it out, and the rest don't ask. Each waiting by itself would be twenty times as long.
        Assert.InRange(took.Elapsed.TotalSeconds, 0, 5);
        Assert.False(link.Memory.IsInUse);

        await valkey.GoOnAsync();
        for (var tries = 0; !link.Memory.IsInUse; tries++)
        {
            Assert.True(tries < 60, "It's there again and isn't used.");
            await link.Memory.LookAsync(Ct);
            if (!link.Memory.IsInUse) await Task.Delay(500, Ct);
        }
    }

    /// <summary>What's known of who may open what is used again for five seconds here, the longest it can be set to: so it's the word between containers that does it.</summary>
    [Theory, InlineData("memory"), InlineData("valkey")]
    public async Task What_an_adult_takes_away_in_one_container_is_gone_in_the_other_at_once(string store)
    {
        await using var valkey = store == "valkey" ? await Valkey.StartAsync() : null;
        string[] said = ["--Home:PartsKept=5000", "--Memory:Store=" + store, "--Memory:Address=" + valkey?.Address];
        await using var one = await Arrangement.StartAsync(services, false, null, said);
        await using var two = await Arrangement.StartOnAsync(one.Database, services, false, null, null, null, [.. said, "--DataProtection:KeysPath=" + one.Keys]);
        if (valkey is not null)
            foreach (var each in new[] { one, two })
                for (var tries = 0; !each.Front.Services.GetRequiredService<ValkeyLink>().Memory!.IsInUse; tries++)
                {
                    Assert.True(tries < 100, "Valkey isn't used.");
                    await Task.Delay(100, Ct);
                }

        foreach (var each in new[] { one, two })
            for (var tries = 0; !each.Front.Services.GetRequiredService<MemorySignal>().IsListening; tries++)
            {
                Assert.True(tries < 100, "Nobody listens.");
                await Task.Delay(100, Ct);
            }

        var (here, there) = (await one.ApiAsync("parent"), await two.ApiAsync("parent"));
        foreach (var on in new[] { false, true, false })
        {
            await there.GetAsync("/alpha/v1/meals", Ct);
            (await here.PutAsJsonAsync("/v1/parts/alpha", new { on }, Ct)).EnsureSuccessStatusCode();
            var took = Stopwatch.StartNew();
            while ((await there.GetAsync("/alpha/v1/meals", Ct)).StatusCode == HttpStatusCode.OK != on) await Task.Delay(20, Ct);
            Assert.InRange(took.Elapsed.TotalSeconds, 0, 3);
        }
    }
}
