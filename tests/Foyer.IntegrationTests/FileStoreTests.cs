using System.Security.Cryptography;
using System.Text;
using Foyer.Host.Data;
using Foyer.Host.Files;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>What every store must do, whichever is chosen (ADR-0024): the same cases for each of the four, so that files can be moved from one to another and nothing changes.</summary>
public abstract class FileStoreTests(Services services)
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>One with nothing in it.</summary>
    private protected abstract Task<FileStore> NewAsync();

    private static MemoryStream Of(string words) => new(Encoding.UTF8.GetBytes(words));

    private static async Task<string?> ReadAsync(FileStore store, string name)
    {
        await using var file = await store.OpenAsync(name, Ct);
        if (file is null) return null;
        using var reader = new StreamReader(file.Content);
        var words = await reader.ReadToEndAsync(Ct);
        Assert.Equal(file.Size, Encoding.UTF8.GetByteCount(words));
        return $"{file.Type}: {words}";
    }

    private static async Task<List<string>> NamesAsync(FileStore store, string? part = null)
    {
        List<string> names = [];
        await foreach (var file in store.ListAsync(part, Ct)) names.Add(file.Name);
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    [Fact]
    public async Task Put_opened_replaced_and_removed()
    {
        var store = await NewAsync();
        await store.CheckAsync(Ct);
        await store.PutAsync("alpha/photos/one/large.jpg", Of("one"), "image/jpeg", Ct);
        Assert.Equal("image/jpeg: one", await ReadAsync(store, "alpha/photos/one/large.jpg"));
        await store.PutAsync("alpha/photos/one/large.jpg", Of("another, and longer"), "image/jpeg", Ct);
        Assert.Equal("image/jpeg: another, and longer", await ReadAsync(store, "alpha/photos/one/large.jpg"));
        await store.RemoveAsync("alpha/photos/one/large.jpg", Ct);
        Assert.Null(await ReadAsync(store, "alpha/photos/one/large.jpg"));
        await store.RemoveAsync("alpha/photos/one/large.jpg", Ct);
        Assert.Empty(await NamesAsync(store));
    }

    [Fact]
    public async Task One_that_isnt_there_is_nothing_before_anything_has_been_put_too()
    {
        var store = await NewAsync();
        Assert.Null(await ReadAsync(store, "alpha/none.jpg"));
        await store.RemoveAsync("alpha/none.jpg", Ct);
        Assert.Empty(await NamesAsync(store));
        // Nothing has been looked at first: what it needs is made by the first file.
        await (await NewAsync()).PutAsync("alpha/first.txt", Of("first"), "text/plain", Ct);
    }

    [Fact]
    public async Task Its_type_is_kept_whatever_its_name_says()
    {
        var store = await NewAsync();
        await store.PutAsync("alpha/a.jpg", Of("really a picture of another kind"), "image/webp", Ct);
        await store.PutAsync("alpha/plain", Of("no ending"), "application/pdf", Ct);
        Assert.Equal("image/webp: really a picture of another kind", await ReadAsync(store, "alpha/a.jpg"));
        Assert.Equal("application/pdf: no ending", await ReadAsync(store, "alpha/plain"));
        await store.PutAsync("alpha/a.jpg", Of("as named"), "image/jpeg", Ct);
        Assert.Equal("image/jpeg: as named", await ReadAsync(store, "alpha/a.jpg"));
        Assert.Equal(["alpha/a.jpg", "alpha/plain"], await NamesAsync(store));
        await store.PutAsync("alpha/empty.txt", Of(""), "text/plain", Ct);
        Assert.Equal("text/plain: ", await ReadAsync(store, "alpha/empty.txt"));
    }

    [Fact]
    public async Task A_big_one_comes_back_the_same_from_a_stream_that_can_only_be_read_once()
    {
        var store = await NewAsync();
        var bytes = RandomNumberGenerator.GetBytes(24 << 20);
        await store.PutAsync("alpha/big.bin", new OnceOnly(bytes), "application/octet-stream", Ct);
        await using var file = (await store.OpenAsync("alpha/big.bin", Ct))!;
        Assert.Equal(bytes.Length, file.Size);
        Assert.Equal(SHA256.HashData(bytes), await SHA256.HashDataAsync(file.Content, Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/etc/passwd")]
    [InlineData("alpha/../beta/one.jpg")]
    [InlineData("../one.jpg")]
    [InlineData("alpha/./one.jpg")]
    [InlineData("alpha//one.jpg")]
    [InlineData("alpha/one.jpg/")]
    [InlineData("alpha\\one.jpg")]
    [InlineData("alpha/One.jpg")]
    [InlineData("alpha/one two.jpg")]
    [InlineData("alpha/one%2f.jpg")]
    [InlineData("alpha/one\0.jpg")]
    [InlineData("alpha/one.jpg\n")]
    [InlineData("alpha/one.jpg~type")]
    [InlineData("alpha/.hidden")]
    [InlineData("alpha/caf\u00e9.jpg")]
    public async Task An_odd_name_is_refused(string name)
    {
        var store = await NewAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => store.PutAsync(name, Of("x"), "text/plain", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.OpenAsync(name, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.RemoveAsync(name, Ct));
        Assert.Empty(await NamesAsync(store));
    }

    [Fact]
    public async Task Two_at_once_leave_one_of_them_whole()
    {
        var store = await NewAsync();
        var words = Enumerable.Range(0, 8).Select(n => new string((char)('a' + n), 50_000 + n)).ToList();
        await Task.WhenAll(words.Select(w => store.PutAsync("alpha/same.txt", Of(w), "text/plain", Ct)));
        Assert.Contains((await ReadAsync(store, "alpha/same.txt"))!["text/plain: ".Length..], words);
        // Beside each other in a folder that comes and goes.
        await Task.WhenAll(Enumerable.Range(0, 24).Select(async n =>
        {
            await store.PutAsync($"alpha/some/{n}.txt", Of("x"), "text/plain", Ct);
            if (n % 2 == 0) await store.RemoveAsync($"alpha/some/{n}.txt", Ct);
        }));
        Assert.Equal(13, (await NamesAsync(store)).Count);
    }

    [Fact]
    public async Task A_part_has_its_own_and_cant_reach_anothers()
    {
        using var said = InAHome();
        var store = await NewAsync();
        var chosen = Chosen(store);
        using var home = CurrentHome.Be(First);
        var (alpha, beta) = (PartOf("alpha", chosen), PartOf("beta", chosen));
        await alpha.PutAsync("one.txt", Of("alpha's"), "text/plain", Ct);
        Assert.Null(await beta.OpenAsync("one.txt", Ct));
        Assert.Null(await beta.OpenAsync("alpha/one.txt", Ct));
        await beta.RemoveAsync("one.txt", Ct);
        await Assert.ThrowsAsync<ArgumentException>(() => beta.OpenAsync("../alpha/one.txt", Ct));
        await beta.PutAsync("one.txt", Of("beta's"), "text/plain", Ct);
        // A part whose name begins as another's does.
        await store.PutAsync("alphabet/one.txt", Of("alphabet's"), "text/plain", Ct);
        Assert.Equal(["alpha/one.txt"], await NamesAsync(store, "alpha"));
        Assert.Equal("text/plain: alpha's", await ReadAsync(store, "alpha/one.txt"));
        Assert.Equal(["alpha/one.txt", "alphabet/one.txt", "beta/one.txt"], await NamesAsync(store));
    }

    /// <summary>The home whose files were there before they were named by home.</summary>
    protected static readonly Guid First = Guid.Parse("0199e000-0000-7000-8000-00000000000a");
    private static readonly Guid Second = Guid.Parse("0199e000-0000-7000-8000-00000000000b");

    private static PartFiles PartOf(string part, ChosenStore chosen) => new(part, chosen, new Chosen(), Ours, new FirstHome(First));

    private static async Task<string?> AskAsync(IFiles files, Guid home, string name)
    {
        using var _ = CurrentHome.Be(home);
        await using var file = await files.OpenAsync(name, Ct);
        return file is null ? null : await new StreamReader(file.Content).ReadToEndAsync(Ct);
    }

    /// <summary>Whichever home is the one with files from before, another that knows what they're called gets nothing by it, and can't tell them from files that were never there.</summary>
    [Fact]
    public async Task Another_home_gets_nothing_by_a_files_whole_name_old_or_new()
    {
        var store = await NewAsync();
        var files = PartOf("alpha", Chosen(store));
        var third = Guid.Parse("0199e000-0000-7000-8000-00000000000c");
        await store.PutAsync("alpha/photos/old.jpg", Of("from before"), "image/jpeg", Ct);
        using (CurrentHome.Be(First)) await files.PutAsync("photos/one.jpg", Of("the first's"), "image/jpeg", Ct);
        using (CurrentHome.Be(Second)) await files.PutAsync("photos/two.jpg", Of("the second's"), "image/jpeg", Ct);
        // The first's are where the version before looks; another's are only ever in its own folder.
        var there = new[] { "alpha/photos/old.jpg", "alpha/photos/one.jpg", $"homes/{Second}/alpha/photos/two.jpg" };
        Assert.Equal(there, await NamesAsync(store));

        Assert.Equal("from before", await AskAsync(files, First, "photos/old.jpg"));
        Assert.Equal("the first's", await AskAsync(files, First, "photos/one.jpg"));
        Assert.Equal("the second's", await AskAsync(files, Second, "photos/two.jpg"));
        foreach (var (asking, of, name) in new[]
        {
            (Second, First, "photos/old.jpg"), (Second, First, "photos/one.jpg"), (First, Second, "photos/two.jpg"), (third, First, "photos/one.jpg"), (third, Second, "photos/two.jpg"),
        })
        {
            foreach (var whole in (string[])[name, $"alpha/{name}", $"homes/{of}/alpha/{name}"])
            {
                // By the name its own rows would have, that's right only for the home that has it.
                Assert.Null(await AskAsync(files, asking, whole));
                Assert.Null(await AskAsync(files, asking, whole.Replace(".jpg", "-never.jpg", StringComparison.Ordinal)));
                using var _ = CurrentHome.Be(asking);
                await files.RemoveAsync(whole, Ct);
            }
        }

        Assert.Equal(there, await NamesAsync(store));

        // Putting by another's whole name makes one of one's own, and changes nothing of theirs.
        using (CurrentHome.Be(Second))
        {
            await files.PutAsync("alpha/photos/one.jpg", Of("mine"), "image/jpeg", Ct);
            await files.PutAsync($"homes/{First}/alpha/photos/one.jpg", Of("mine"), "image/jpeg", Ct);
            await Assert.ThrowsAsync<ArgumentException>(() => files.OpenAsync($"../{First}/alpha/photos/one.jpg", Ct));
        }

        Assert.Equal("the first's", await AskAsync(files, First, "photos/one.jpg"));
        Assert.All((await NamesAsync(store)).Except(there), n => Assert.StartsWith($"homes/{Second}/alpha/", n, StringComparison.Ordinal));
    }

    /// <summary>A file by one name can be in either place: written by a later version and read by this one, or the other way round.</summary>
    [Fact]
    public async Task The_first_homes_file_is_found_in_either_place_and_leaves_both()
    {
        var store = await NewAsync();
        var files = PartOf("alpha", Chosen(store));
        var own = $"homes/{First}/alpha/one.jpg";
        using var home = CurrentHome.Be(First);
        await store.PutAsync(own, Of("by a later version"), "image/jpeg", Ct);
        Assert.Equal("by a later version", await AskAsync(files, First, "one.jpg"));
        await files.PutAsync("one.jpg", Of("newer"), "image/jpeg", Ct);
        Assert.Equal(["alpha/one.jpg"], await NamesAsync(store));
        await store.PutAsync(own, Of("by a later version"), "image/jpeg", Ct);
        await files.RemoveAsync("one.jpg", Ct);
        Assert.Empty(await NamesAsync(store));
    }

    /// <summary>A second Foyer, or one started on a new database, is given a store that's in use: to it no file there is named by anything.</summary>
    [Fact]
    public async Task On_a_new_database_nothing_in_a_store_thats_in_use_is_ever_removed()
    {
        using var said = InAHome();
        var store = await NewAsync();
        await using var first = await FilesHome.NewAsync(services, store);
        await first.KeepAsync("one.jpg");
        await first.KeepAsync("two.jpg");
        var well = await first.TidyAsync();
        Assert.Equal((false, "", 0), (well.Others, well.Wrong, well.Missing));

        await using var second = await FilesHome.NewAsync(services, store);
        using var asIt = CurrentHome.Be(second.Id);
        var told = await second.TidyAsync(days: 31);
        Assert.True(told.Others);
        Assert.Contains("another Foyer\u2019s files", told.Wrong);
        Assert.Equal(0, await second.ToGoAsync());
        // Nor may it put one there, which the first would remove, or remove one by name. It may look.
        await Assert.ThrowsAsync<FilesAwayException>(() => second.Files.PutAsync("three.jpg", new MemoryStream([1]), "image/jpeg", Ct));
        await Assert.ThrowsAsync<FilesAwayException>(() => second.Files.RemoveAsync("one.jpg", Ct));
        await using (var seen = await second.Files.OpenAsync("one.jpg", Ct)) Assert.NotNull(seen);
        Assert.Equal(["alpha/one.jpg", "alpha/two.jpg", StoreMark.Name], await NamesAsync(store));

        // The first goes on as before, and its own that's let go does go.
        await first.LetGoAsync("two.jpg");
        Assert.False((await first.TidyAsync(days: 31)).Others);
        Assert.Equal(["alpha/one.jpg", StoreMark.Name], await NamesAsync(store));

        // Once somebody says the files are the second's, the first keeps its hands off, from what it has let go too.
        await first.LetGoAsync("one.jpg");
        await StoreMark.WriteAsync(store, await second.MarkAsync(), Ct);
        Assert.True((await first.TidyAsync(days: 31)).Others);
        Assert.Equal(["alpha/one.jpg", StoreMark.Name], await NamesAsync(store));
        Assert.Equal(1, await first.ToGoAsync());
        Assert.False((await second.TidyAsync(days: 29)).Others);
        Assert.Equal(1, await second.ToGoAsync());
        Assert.Equal(["alpha/one.jpg", StoreMark.Name], await NamesAsync(store));
        await second.TidyAsync(days: 2);
        Assert.Equal([StoreMark.Name], await NamesAsync(store));
    }

    /// <summary>The work that tidies a home's files looks in that home's folder and, for the first home alone, where files were before.</summary>
    [Fact]
    public async Task Tidying_one_homes_files_leaves_anothers_alone()
    {
        var store = await NewAsync();
        await using var first = await FilesHome.NewAsync(services, store);
        await first.KeepAsync("kept.jpg");
        await using var second = first.Another();
        await store.PutAsync("alpha/before.jpg", Of("1"), "image/jpeg", Ct);
        await store.PutAsync($"homes/{first.Id}/alpha/later.jpg", Of("2"), "image/jpeg", Ct);
        await store.PutAsync($"homes/{second.Id}/alpha/left.jpg", Of("3"), "image/jpeg", Ct);

        await second.TidyAsync(days: 31);
        Assert.Equal(["alpha/before.jpg", "alpha/kept.jpg", StoreMark.Name, $"homes/{first.Id}/alpha/later.jpg"], await NamesAsync(store));
        Assert.Equal(0, await first.ToGoAsync());

        Assert.Equal(0, (await first.TidyAsync(days: 31)).Missing);
        Assert.Equal(["alpha/kept.jpg", StoreMark.Name], await NamesAsync(store));
    }

    /// <summary>As after a copy from a store that a later version has written to: only the homes' folders, and rows that name what's there.</summary>
    [Fact]
    public async Task Files_in_a_homes_folder_are_known_for_ours_by_our_rows()
    {
        var store = await NewAsync();
        await using var home = await FilesHome.NewAsync(services, store);
        await store.PutAsync($"homes/{home.Id}/alpha/one.jpg", Of("1"), "image/jpeg", Ct);
        await home.KeepAsync("one.jpg", file: false);
        var told = await home.TidyAsync();
        Assert.Equal((false, 0), (told.Others, told.Missing));
        Assert.Equal(await home.MarkAsync(), await StoreMark.ReadAsync(store, Ct));
    }

    [Fact]
    public async Task Files_without_a_mark_are_ours_when_our_rows_name_one_and_let_be_when_they_name_none()
    {
        using var said = InAHome();
        var store = await NewAsync();
        await store.PutAsync("alpha/one.jpg", Of("1"), "image/jpeg", Ct);
        await store.PutAsync("alpha/before.jpg", Of("2"), "image/jpeg", Ct);
        await using (var stranger = await FilesHome.NewAsync(services, store))
        {
            using var asIt = CurrentHome.Be(stranger.Id);
            var told = await stranger.TidyAsync(days: 31);
            Assert.True(told.Others);
            Assert.Contains("doesn\u2019t know", told.Wrong);
            Assert.Equal(0, await stranger.ToGoAsync());
            await Assert.ThrowsAsync<FilesAwayException>(() => stranger.Files.PutAsync("two.jpg", Of("2"), "image/jpeg", Ct));
            Assert.Equal(["alpha/before.jpg", "alpha/one.jpg"], await NamesAsync(store));
        }

        // As just after a copy.
        await using var home = await FilesHome.NewAsync(services, store);
        await home.KeepAsync("one.jpg", file: false);
        Assert.False((await home.TidyAsync()).Others);
        Assert.Equal(await home.MarkAsync(), await StoreMark.ReadAsync(store, Ct));
        Assert.Equal(1, await home.ToGoAsync());
        await home.TidyAsync(days: 31);
        Assert.Equal(["alpha/one.jpg", StoreMark.Name], await NamesAsync(store));
    }

    [Fact]
    public async Task An_empty_store_is_marked_by_the_first_file_and_a_spoilt_mark_is_anothers()
    {
        using var said = InAHome();
        var store = await NewAsync();
        await using var home = await FilesHome.NewAsync(services, store);
        await home.KeepAsync("one.jpg");
        Assert.Equal((Whose.Ours, await home.MarkAsync()), (await home.WhoseAsync(), await StoreMark.ReadAsync(store, Ct)));
        await StoreMark.WriteAsync(store, "", Ct);
        Assert.Equal(Whose.Anothers, await home.WhoseAsync());
    }

    /// <summary>As the host makes it, but of a store that's there already.</summary>
    private protected static ChosenStore Chosen(FileStore store) => new(store);

    /// <summary>A part's files are always a home's, and no request says which here.</summary>
    private protected static IDisposable InAHome() => CurrentHome.Be(Guid.Parse("0199e000-0000-7000-8000-00000000000a"));

    private protected static Task<bool> Ours(CancellationToken ct) => Task.FromResult(true);

    private sealed class OnceOnly(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }
}

public sealed class VolumeStoreTests(Services services) : FileStoreTests(services), IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("foyer-files-").FullName;

    private protected override Task<FileStore> NewAsync() => Task.FromResult<FileStore>(new VolumeStore(Path.Combine(folder, Guid.NewGuid().ToString("N"))));

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task A_picture_is_a_picture_in_the_folder_and_nothing_else_is_left_there()
    {
        var at = Path.Combine(folder, "looked-at");
        var store = new VolumeStore(at);
        using var broken = new Breaks();
        await store.PutAsync("alpha/photos/one/large.jpg", new MemoryStream([1, 2, 3]), "image/jpeg", Ct);
        // Stops half way: what was there stays, and nothing half done is beside it.
        await Assert.ThrowsAsync<FilesAwayException>(() => store.PutAsync("alpha/photos/one/large.jpg", broken, "image/jpeg", Ct));
        Assert.Equal([Path.Combine(at, "alpha/photos/one/large.jpg")], Directory.GetFiles(at, "*", SearchOption.AllDirectories));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(Path.Combine(at, "alpha/photos/one/large.jpg"), Ct));
        await store.RemoveAsync("alpha/photos/one/large.jpg", Ct);
        Assert.Empty(Directory.GetDirectories(Path.Combine(at, "alpha")));
    }

    private sealed class Breaks() : MemoryStream(new byte[200_000])
    {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) => WriteSomeAsync(destination, cancellationToken);

        private static async Task WriteSomeAsync(Stream to, CancellationToken ct)
        {
            await to.WriteAsync(new byte[1000], ct);
            throw new IOException("It broke.");
        }
    }
}

public sealed class S3StoreTests(Services services) : FileStoreTests(services)
{
    private protected override async Task<FileStore> NewAsync() => FileServers.S3At(await FileServers.S3);

    [Fact]
    public async Task Its_bucket_is_nobody_elses_to_look_in()
    {
        var bucket = "t" + Guid.NewGuid().ToString("N");
        using var store = FileServers.S3At(await FileServers.S3, bucket);
        await store.PutAsync("alpha/one.jpg", new MemoryStream([1]), "image/jpeg", Ct);
        using var stranger = new HttpClient { BaseAddress = await FileServers.S3 };
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await stranger.GetAsync(bucket + "/alpha/one.jpg", Ct)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await stranger.GetAsync(bucket, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_wrong_key_is_said_without_the_key_or_the_address()
    {
        var at = await FileServers.S3;
        using var store = FileServers.S3At(at, secret: "not-the-secret");
        foreach (var asked in (Func<Task>[])[() => store.CheckAsync(Ct), () => store.PutAsync("alpha/one.jpg", new MemoryStream([1]), "image/jpeg", Ct), () => store.OpenAsync("alpha/one.jpg", Ct)])
        {
            var said = (await Assert.ThrowsAsync<FilesAwayException>(asked)).ToString();
            Assert.Contains("403", said);
            foreach (var never in new[] { "not-the-secret", $"{at.Port}", at.Host + "/" }) Assert.DoesNotContain(never, said);
        }
    }

    [Fact]
    [Setting("home.files_wait")]
    public async Task One_that_stops_is_away_and_isnt_waited_for_long()
    {
        using var said = InAHome();
        await using var weed = await FileServers.StartS3Async();
        using var store = FileServers.S3At(FileServers.Of(weed));
        using var home = CurrentHome.Be(First);
        var files = new PartFiles("alpha", Chosen(store), new Chosen().With(Foyer.Host.Home.ServerSettings.FilesWait, TimeSpan.FromSeconds(5)), Ours, new FirstHome(First));
        // Its first file, just after it starts, takes it a few seconds.
        await store.PutAsync("alpha/one.jpg", new MemoryStream([1]), "image/jpeg", Ct);
        // Still there, and saying nothing.
        await weed.PauseAsync(Ct);
        var began = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<FilesAwayException>(() => files.OpenAsync("one.jpg", Ct));
        Assert.InRange(began.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(12));
        await weed.UnpauseAsync(Ct);
        await using (var again = await files.OpenAsync("one.jpg", Ct)) Assert.NotNull(again);
        await weed.StopAsync(Ct);
        await Assert.ThrowsAsync<FilesAwayException>(() => files.OpenAsync("one.jpg", Ct));
        await Assert.ThrowsAsync<FilesAwayException>(() => files.PutAsync("two.jpg", new MemoryStream([1]), "image/jpeg", Ct));
    }
}

public sealed class AzureStoreTests(Services services) : FileStoreTests(services)
{
    private protected override async Task<FileStore> NewAsync() => Make(("Files:Account", (await FileServers.Azure).AbsoluteUri), ("Files:AccountKey", FileServers.AzuriteKey), ("Files:Container", "t" + Guid.NewGuid().ToString("N")));

    private static FileStore Make(params (string, string)[] settings)
    {
        Assert.True(ChosenStore.TryMake("azure", FileServers.Settings(settings), null!, out var store, out var doubt), doubt);
        return store;
    }

    [Fact]
    public async Task By_a_connection_string_too_and_a_wrong_key_is_said_without_it()
    {
        var at = (await FileServers.Azure).AbsoluteUri;
        var container = "t" + Guid.NewGuid().ToString("N");
        string Whole(string key) => $"DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey={key};BlobEndpoint={at};";
        var store = Make(("Files:ConnectionString", Whole(FileServers.AzuriteKey)), ("Files:Container", container));
        await store.PutAsync("alpha/one.jpg", new MemoryStream([1]), "image/jpeg", Ct);
        using var stranger = new HttpClient();
        Assert.False((await stranger.GetAsync($"{at}/{container}/alpha/one.jpg", Ct)).IsSuccessStatusCode);

        var wrong = Convert.ToBase64String("not-the-secret-of-the-account"u8);
        var said = (await Assert.ThrowsAsync<FilesAwayException>(() => Make(("Files:ConnectionString", Whole(wrong)), ("Files:Container", container)).CheckAsync(Ct))).ToString();
        Assert.Contains("403", said);
        Assert.DoesNotContain(wrong, said);
        Assert.DoesNotContain("devstoreaccount1", said);
    }
}

public sealed class DatabaseStoreTests(Services services) : FileStoreTests(services)
{
    private readonly Services containers = services;

    private protected override Task<FileStore> NewAsync()
    {
        CurrentHome.Be(Theirs);
        return MakeAsync();
    }

    private async Task<FileStore> MakeAsync() => new DatabaseStore((await HomeAsync(containers)).GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);

    /// <summary>A database, and the home whoever asks for it is in from then on. That's why it isn't async: what an async method says is forgotten as it ends.</summary>
    internal static Task<ServiceProvider> HomeAsync(Services services)
    {
        CurrentHome.Be(Theirs);
        return MakeAsync(services);
    }

    private static readonly Guid Theirs = Guid.Parse("0a000000-0000-7000-8000-000000000001");

    private static async Task<ServiceProvider> MakeAsync(Services services)
    {
        var database = await services.NewDatabaseAsync();
        var home = new ServiceCollection().AddSingleton(NpgsqlDataSource.Create(database)).AddSingleton(TimeProvider.System).AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema).BuildServiceProvider();
        await ModuleDatabase.MigrateAsync<HomeDbContext>(home, Ct);
        return home;
    }
}

/// <summary><c>files copy</c>: moving house from one store to another, with nothing lost on the way.</summary>
public sealed class FilesCopyTests(Services services) : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("foyer-files-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task Never_in_among_anothers_files_and_they_are_ours_only_once_we_say_so()
    {
        await using var home = await DatabaseStoreTests.HomeAsync(services);
        await using var other = await DatabaseStoreTests.HomeAsync(services);
        var settings = FileServers.Settings(("Files:Folder", folder));
        FileStore Store(string kind, IServiceProvider of) => ChosenStore.TryMake(kind, settings, of, out var store, out var doubt) ? store : throw new InvalidOperationException(doubt);
        async Task<string> SayAsync(int code, Func<StringWriter, Task<int>> what)
        {
            var say = new StringWriter();
            Assert.Equal(code, await what(say));
            return say.ToString();
        }

        await Store("database", home).PutAsync("alpha/one.jpg", new MemoryStream([1]), "image/jpeg", Ct);
        await Store("volume", home).PutAsync("alpha/theirs.jpg", new MemoryStream([2]), "image/jpeg", Ct);
        // Files nobody has marked, and not from here: a copy that stopped half way would only have what's here.
        Assert.Contains("holds files that aren't in database", await SayAsync(2, say => FilesCommand.CopyAsync("database", "volume", settings, home, say, Ct)));
        Assert.Contains("with 1 files, is this Foyer's now", await SayAsync(0, say => FilesCommand.ClaimAsync(settings, other, say, Ct)));
        Assert.Contains("already", await SayAsync(0, say => FilesCommand.ClaimAsync(settings, other, say, Ct)));
        Assert.Contains("holds another Foyer's files", await SayAsync(2, say => FilesCommand.CopyAsync("database", "volume", settings, home, say, Ct)));
        Assert.Null(await Store("volume", home).OpenAsync("alpha/one.jpg", Ct));
        Assert.Contains("It was another's", await SayAsync(0, say => FilesCommand.ClaimAsync(settings, home, say, Ct)));
        Assert.Contains("1 files copied to volume", await SayAsync(0, say => FilesCommand.CopyAsync("database", "volume", settings, home, say, Ct)));
    }

    [Fact]
    public async Task From_each_to_the_next_and_again_after_stopping_half_way()
    {
        await using var home = await DatabaseStoreTests.HomeAsync(services);
        var mine = "t" + Guid.NewGuid().ToString("N");
        var settings = FileServers.Settings(("Files:Folder", folder), ("Files:Endpoint", (await FileServers.S3).AbsoluteUri), ("Files:Bucket", mine), ("Files:AccessKey", FileServers.AccessKey), ("Files:SecretKey", FileServers.SecretKey),
            ("Files:Account", (await FileServers.Azure).AbsoluteUri), ("Files:AccountKey", FileServers.AzuriteKey), ("Files:Container", mine));
        FileStore Store(string kind) => ChosenStore.TryMake(kind, settings, home, out var store, out var doubt) ? store : throw new InvalidOperationException(doubt);

        var first = Store("volume");
        for (var n = 0; n < 5; n++) await first.PutAsync($"alpha/photos/{n}.jpg", new MemoryStream(RandomNumberGenerator.GetBytes(1000 + n)), n == 4 ? "image/webp" : "image/jpeg", Ct);
        await first.PutAsync("beta/words.txt", new MemoryStream("the same length"u8.ToArray()), "text/plain", Ct);

        // As if it had been stopped: one there and right, one there and not.
        await Store("s3").PutAsync("beta/words.txt", new MemoryStream("the same_length"u8.ToArray()), "text/plain", Ct);
        await using (var one = (await first.OpenAsync("alpha/photos/0.jpg", Ct))!) await Store("s3").PutAsync("alpha/photos/0.jpg", one.Content, one.Type, Ct);

        async Task<string> CopyAsync(string from, string to, int code = 0)
        {
            var say = new StringWriter();
            Assert.Equal(code, await FilesCommand.CopyAsync(from, to, settings, home, say, Ct));
            Assert.DoesNotContain(FileServers.SecretKey, say.ToString());
            return say.ToString();
        }

        Assert.Contains("5 files copied to s3, 0.0 MB, each checked. 1 were there already. Nothing was deleted", await CopyAsync("volume", "s3"));
        Assert.Contains("0 files copied to s3, 0.0 MB, each checked. 6 were there already.", await CopyAsync("volume", "s3"));
        Assert.Contains("6 files copied to azure", await CopyAsync("s3", "azure"));
        Assert.Contains("6 files copied to database", await CopyAsync("azure", "database"));
        Assert.Contains("FOYER_FILES_STORE=database", await CopyAsync("azure", "database"));
        Assert.Contains("Nothing was copied", await CopyAsync("s3", "s3", 2));
        Assert.Contains("Files__Store isn't one of", await CopyAsync("s3", "tape", 2));

        // Each is this home's from the copy on, and the mark isn't counted as a file.
        await using var scope = home.CreateAsyncScope();
        var mark = await StoreMark.OfHomeAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), Ct);
        foreach (var kind in new[] { "s3", "azure", "database" }) Assert.Equal(mark, await StoreMark.ReadAsync(Store(kind), Ct));
        Assert.Null(await StoreMark.ReadAsync(first, Ct));

        await foreach (var file in first.ListAsync(null, Ct))
        {
            await using var was = (await first.OpenAsync(file.Name, Ct))!;
            await using var now = (await Store("database").OpenAsync(file.Name, Ct))!;
            Assert.Equal((was.Type, was.Size), (now.Type, now.Size));
            Assert.Equal(await SHA256.HashDataAsync(was.Content, Ct), await SHA256.HashDataAsync(now.Content, Ct));
        }
    }
}
