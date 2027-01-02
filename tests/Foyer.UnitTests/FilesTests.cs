using Foyer.Contracts.Home.V1;
using Foyer.Host.Files;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Foyer.UnitTests;

/// <summary>Where files go (ADR-0024), as far as it can be told without a store: what the server's files say, what a file may be called, and that nothing secret is ever repeated.</summary>
public sealed class FilesTests : IDisposable
{
    private const string Secret = "a-secret-nobody-should-see";
    private readonly string folder = Directory.CreateTempSubdirectory("foyer-files-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static IConfiguration Given(params (string Key, string Value)[] said) => new ConfigurationBuilder().AddInMemoryCollection(said.Select(s => KeyValuePair.Create<string, string?>("Files:" + s.Key, s.Value))).Build();

    private static ChosenStore Choose(Heard log, params (string, string)[] said) => new(Given(said), null!, log);

    [Fact]
    public async Task With_nothing_said_its_a_folder()
    {
        // The usual one can't be made here, unless somebody has: only that it was tried.
        var log = new Heard();
        var usual = Choose(log);
        Assert.True(usual.Store is VolumeStore || usual.Doubt!.Contains("/var/lib/foyer/files", StringComparison.Ordinal));

        // Compose sends what .env leaves out as empty.
        var chosen = Choose(log, ("Store", ""), ("Folder", Path.Combine(folder, "made")), ("SecretKey", ""));
        Assert.Equal("volume", chosen.Store!.Kind);
        var files = new PartFiles("alpha", chosen, new Chosen(), _ => Task.FromResult(true), new FirstHome(CurrentHome.Id));
        Assert.True(files.AreKept);
        await files.PutAsync("photos/one.jpg", new MemoryStream([1]), "image/jpeg", Ct);
        Assert.Equal([1], await File.ReadAllBytesAsync(Path.Combine(folder, $"made/homes/{CurrentHome.Id}/alpha/photos/one.jpg"), Ct));
    }

    [Theory]
    [InlineData("Files__Store isn't one of volume, s3, azure, database.", "Store", Secret)]
    [InlineData("Files__Endpoint and Files__AccessKey aren't set.", "Store", "s3", "SecretKey", Secret)]
    [InlineData("Files__SecretKey isn't set.", "Store", "S3", "Endpoint", "http://files:8333", "AccessKey", Secret)]
    [InlineData("Files__Endpoint isn't an address", "Store", "s3", "Endpoint", "files/" + Secret, "AccessKey", "foyer", "SecretKey", Secret)]
    [InlineData("Files__Account and Files__AccountKey aren't set. Files__ConnectionString does instead.", "Store", "azure")]
    [InlineData("Files__ConnectionString isn't a connection string", "Store", "azure", "ConnectionString", "AccountKey=" + Secret)]
    [InlineData("Files__Account and Files__AccountKey aren't an account's address and its key.", "Store", "azure", "Account", "https://home.blob.core.windows.net", "AccountKey", Secret + "!")]
    [InlineData("Files__Folder has to be a whole path.", "Folder", "files/" + Secret)]
    public async Task What_is_wrong_is_said_by_the_variables_name_and_never_by_whats_in_it(string says, params string[] said)
    {
        var log = new Heard();
        var chosen = Choose(log, [.. said.Chunk(2).Select(s => (s[0], s[1]))]);
        Assert.Null(chosen.Store);
        Assert.StartsWith(says, chosen.Doubt);
        Assert.Contains(chosen.Doubt!, Assert.Single(log.Said));
        Assert.DoesNotContain(Secret, log.Said[0]);
        Assert.InRange(chosen.Doubt!.Length, 1, 400);

        // Nothing is offered, and whoever asks all the same is told as when it's away.
        var files = new PartFiles("alpha", chosen, new Chosen(), _ => Task.FromResult(true), new FirstHome(CurrentHome.Id));
        Assert.False(files.AreKept);
        await Assert.ThrowsAsync<FilesAwayException>(() => files.OpenAsync("one.jpg", Ct));
        await Assert.ThrowsAsync<FilesAwayException>(() => files.PutAsync("one.jpg", new MemoryStream(), "image/jpeg", Ct));
    }

    [Fact]
    public void A_folder_that_cant_be_written_in_is_no_store()
    {
        File.WriteAllText(Path.Combine(folder, "a-file"), "");
        var log = new Heard();
        Assert.Contains("Foyer can't write in the folder", Choose(log, ("Folder", Path.Combine(folder, "a-file"))).Doubt);
        Assert.DoesNotContain(folder, log.Said[0]);
    }

    [Fact]
    public void Each_other_store_is_made_from_its_own_variables()
    {
        Assert.Equal("s3", Choose(new(), ("Store", "s3"), ("Endpoint", "http://files:8333"), ("AccessKey", "foyer"), ("SecretKey", Secret)).Store!.Kind);
        Assert.Equal("azure", Choose(new(), ("Store", "azure"), ("Account", "https://home.blob.core.windows.net"), ("AccountKey", "c2VjcmV0")).Store!.Kind);
        Assert.Equal("azure", Choose(new(), ("Store", "Azure"), ("ConnectionString", "DefaultEndpointsProtocol=https;AccountName=home;AccountKey=c2VjcmV0;EndpointSuffix=core.windows.net")).Store!.Kind);
    }

    [Theory]
    [InlineData("recipe-photos/0193f6a2-0000-7000-8000-000000000001/large.jpg", true)]
    [InlineData("a", true)]
    [InlineData("a.b.c/d-1", true)]
    [InlineData("a..b", false)]
    [InlineData("a.", false)]
    [InlineData("-a", false)]
    [InlineData("a/", false)]
    [InlineData("a/../b", false)]
    [InlineData("a:b", false)]
    [InlineData(null, false)]
    public void What_a_file_may_be_called(string? name, bool may) => Assert.Equal(may, FileNames.IsOne(name));

    [Fact]
    public void Nor_any_longer_than_that() => Assert.Equal((true, false), (FileNames.IsOne(new('a', FileNames.Longest)), FileNames.IsOne(new('a', FileNames.Longest + 1))));

    [Fact]
    public void Whoever_runs_Foyer_is_told_once_and_what_to_do()
    {
        static List<(string Words, string? Command)> Told(params PartsFiles[] files) => [.. RunningLook.OfFiles(files)];
        Assert.Empty(Told());
        Assert.Empty(Told(new PartsFiles { Part = "alpha", Store = "volume" }));

        var none = Assert.Single(Told(new() { Part = "alpha", Wrong = "Files__Store isn't one of these." }, new() { Part = "beta", Wrong = "Files__Store isn't one of these." }));
        Assert.Contains("aren\u2019t offered", none.Words);
        Assert.Contains("Files__Store isn't one of these.", none.Words);
        Assert.Contains("getting-started.md", none.Words);

        var anothers = Assert.Single(Told(new PartsFiles { Part = "alpha", Store = "s3", Wrong = StoreMark.Words(Whose.Anothers, "s3"), Others = true, Missing = 4 }));
        Assert.Contains("holds another Foyer\u2019s files", anothers.Words);
        Assert.Contains("a bucket or folder of its own", anothers.Words);
        Assert.Equal("docker compose run --rm foyer files claim", anothers.Command);

        // What can't be seen isn't counted as lost.
        var away = Assert.Single(Told(new PartsFiles { Part = "alpha", Store = "s3", Wrong = "The store \u201cs3\u201d took too long.", Missing = 4 }));
        Assert.Contains("can\u2019t be added", away.Words);

        var lost = Assert.Single(Told(new() { Part = "alpha", Store = "s3", Missing = 1 }, new() { Part = "beta", Store = "s3", Missing = 2 }));
        Assert.StartsWith("3 photos or other files aren\u2019t in the store in use, \u201cs3\u201d", lost.Words);
        Assert.Equal("docker compose run --rm foyer files copy --from volume --to s3", lost.Command);
        Assert.StartsWith("1 photo or other file isn\u2019t", Told(new PartsFiles { Part = "alpha", Store = "volume", Missing = 1 })[0].Words);
    }

    [Fact]
    public void Which_store_and_its_keys_are_only_said_to_be_set()
    {
        var told = ServersOwn.InFiles(new ConfigurationBuilder().AddInMemoryCollection([new("Files:Store", "s3"), new("Files:SecretKey", Secret)]).Build()).Single(f => f.Key == "Files");
        Assert.Equal("set", told.Says);
    }

    [Fact]
    public async Task The_command_says_how_its_used_when_it_isnt_used_so()
    {
        foreach (var args in (string[][])[[], ["copy"], ["copy", "--from", "volume"], ["copy", "volume", "s3"], ["remove", "--from", "volume", "--to", "s3"]])
        {
            var say = new StringWriter();
            Assert.Equal(2, await FilesCommand.RunAsync(args, say, Ct));
            Assert.Contains("files copy --from <store> --to <store>", say.ToString());
        }
    }

    private sealed class Heard : ILogger<ChosenStore>
    {
        public List<string> Said { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Said.Add(formatter(state, exception) + exception);
    }
}
