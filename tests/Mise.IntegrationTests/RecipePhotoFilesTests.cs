using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Host.Data;
using Foyer.Host.Files;
using Foyer.Host.Home;
using Foyer.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Data;
using Mise.Server.Recipes;

namespace Mise.IntegrationTests;

/// <summary>A recipe's photos and the files they're kept in (Foyer's ADR-0024): neither is ever without the other for long, a backup brought back finds its pictures, and Mise goes on without them.</summary>
[Collection(MiseCollection.Third)]
public sealed class RecipePhotoFilesTests(MiseFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];
    private readonly string folder = Directory.CreateTempSubdirectory("mise-files-").FullName;
    private readonly List<WebApplicationFactory<Program>> servers = [];
    private HttpClient parent = null!;

    public async ValueTask InitializeAsync() => parent = await fixture.ApiClientAsync("parent");

    public async ValueTask DisposeAsync()
    {
        parent.Dispose();
        foreach (var server in servers) await server.DisposeAsync();
        Folders.Open(folder);
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>A server of its own, with files of its own.</summary>
    private async Task<(WebApplicationFactory<Program> Server, HttpClient Client)> WithAsync(Action<IServiceCollection>? also = null, params (string Key, string Value)[] settings)
    {
        WebApplicationFactory<Program> server = null!;
        server = fixture.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Files:Folder", folder);
            b.UseSetting("Foyer:RunBy", "test-parent,parent-files");
            foreach (var (key, value) in settings) b.UseSetting(key, value);
            b.ConfigureTestServices(s =>
            {
                // Its own pages ask its own API.
                s.AddHttpClient<Mise.Server.Web.MiseApiClient>().ConfigurePrimaryHttpMessageHandler(() => server.Server.CreateHandler());
                s.AddHttpClient<Foyer.Host.Home.HomeClient>(c => c.BaseAddress = new Uri("http://localhost/")).ConfigurePrimaryHttpMessageHandler(() => server.Server.CreateHandler());
                also?.Invoke(s);
            });
        });
        servers.Add(server);
        var client = server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.TokenForAsync("parent"));
        return (server, client);
    }

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static string S(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";

    private async Task<string> RecipeAsync() => S(await OkAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", new { title = $"Flatbread {tag}", servings = 4, method = new[] { new { text = "Mix." }, new { text = "Rest." } } }, Ct)), "id");

    private static Task<HttpResponseMessage> SendAsync(HttpClient who, string recipe, string id = "") => who.PostAsJsonAsync($"/mise/v1/recipes/{recipe}/photos", new { content = TestPhotos.Dough(900, 600), id }, Ct);

    private static async Task<Guid> AddAsync(HttpClient who, string recipe) => Guid.Parse(S(await OkAsync(await SendAsync(who, recipe)), "id"));

    /// <summary>The folder of this home's photos, as a store calls it.</summary>
    private string At() => $"homes/{fixture.Factory.Services.GetRequiredService<Homes>().One}/mise";

    private string At(string name) => Path.Combine(folder, At(), name);
    private int There(params Guid[] photos) => photos.SelectMany(RecipePhotoFiles.Both).Count(n => File.Exists(At(n)));

    private static async Task<T> DbAsync<T>(WebApplicationFactory<Program> server, Func<MiseDbContext, Task<T>> what)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await what(scope.ServiceProvider.GetRequiredService<MiseDbContext>());
    }

    /// <summary>The background work, now.</summary>
    private static async Task TidyAsync(WebApplicationFactory<Program> server)
    {
        var watch = server.Services.GetRequiredService<FilesWatch>();
        await watch.TidyAsync(Ct);
        await watch.LookAsync(Ct);
    }

    /// <summary>As if that many days had gone by since these were let go.</summary>
    private static Task<int> LongAgoAsync(WebApplicationFactory<Program> server, int days, params Guid[] photos)
    {
        var (names, since) = (photos.SelectMany(RecipePhotoFiles.Both).ToList(), DateTimeOffset.UtcNow.AddDays(-days));
        return DbAsync(server, db => db.Set<FileToRemoveEntity>().Where(f => names.Contains(f.Name)).ExecuteUpdateAsync(s => s.SetProperty(f => f.Since, since), Ct));
    }

    private static Task<int> ToGoAsync(WebApplicationFactory<Program> server, params Guid[] photos)
    {
        var names = photos.SelectMany(RecipePhotoFiles.Both).ToList();
        return DbAsync(server, db => db.Set<FileToRemoveEntity>().CountAsync(f => names.Contains(f.Name), Ct));
    }

    [Fact]
    [Setting("home.files_kept")]
    public async Task Removed_or_gone_with_its_recipe_a_photo_is_gone_at_once_and_its_files_after_as_long_as_is_said()
    {
        var (server, client) = await WithAsync(null, ("Home:FilesKept", "10"));
        var recipe = await RecipeAsync();
        var (one, two) = (await AddAsync(client, recipe), await AddAsync(client, recipe));
        Assert.Equal(4, There(one, two));
        Assert.Equal(0, await ToGoAsync(server, one, two));

        await OkAsync(await client.DeleteAsync($"/mise/v1/recipe-photos/{one}", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/mise/v1/recipe-photos/{one}/file", Ct)).StatusCode);
        Assert.Equal((2, 4), (await ToGoAsync(server, one, two), There(one, two)));
        await OkAsync(await client.DeleteAsync($"/mise/v1/recipes/{recipe}", Ct));
        Assert.Equal((4, 4), (await ToGoAsync(server, one, two), There(one, two)));

        await TidyAsync(server);
        Assert.Equal(4, await LongAgoAsync(server, 9, one, two));
        await TidyAsync(server);
        Assert.Equal(4, There(one, two));
        await LongAgoAsync(server, 11, one);
        await TidyAsync(server);
        Assert.Equal((0, 2, 2), (There(one), There(two), await ToGoAsync(server, one, two)));
    }

    [Fact]
    public async Task A_backup_brought_back_finds_its_pictures_and_keeps_them()
    {
        var (server, client) = await WithAsync();
        var recipe = await RecipeAsync();
        var photo = await AddAsync(client, recipe);
        var row = await DbAsync(server, db => db.RecipePhotos.AsNoTracking().SingleAsync(p => p.Id == photo, Ct));
        await OkAsync(await client.DeleteAsync($"/mise/v1/recipe-photos/{photo}", Ct));
        await LongAgoAsync(server, 400, photo);
        await DbAsync(server, async db => { db.RecipePhotos.Add(row); return await db.SaveChangesAsync(Ct); });
        await TidyAsync(server);
        Assert.Equal((2, 0), (There(photo), await ToGoAsync(server, photo)));
        Assert.True((await client.GetAsync($"/mise/v1/recipe-photos/{photo}/file", Ct)).IsSuccessStatusCode);

        // The same photo sent again after it was removed: wanted again, however long ago that was.
        await OkAsync(await client.DeleteAsync($"/mise/v1/recipe-photos/{photo}", Ct));
        await LongAgoAsync(server, 400, photo);
        await OkAsync(await SendAsync(client, recipe, photo.ToString()));
        Assert.Equal((2, 0), (There(photo), await ToGoAsync(server, photo)));
    }

    [Fact]
    public async Task A_file_nothing_names_goes_only_after_as_long_from_when_it_was_seen()
    {
        var (server, _) = await WithAsync();
        var left = Guid.CreateVersion7();
        var files = server.Services.GetRequiredKeyedService<IFiles>("mise");
        await files.PutAsync(RecipePhotoFiles.Large(left), new MemoryStream([1]), "image/jpeg", Ct);
        File.SetLastWriteTimeUtc(At(RecipePhotoFiles.Large(left)), DateTime.UtcNow.AddYears(-1));
        await TidyAsync(server);
        Assert.Equal((1, 1), (There(left), await ToGoAsync(server, left)));
        await LongAgoAsync(server, 31, left);
        await TidyAsync(server);
        Assert.Equal((0, 0), (There(left), await ToGoAsync(server, left)));
    }

    /// <summary>
    /// A server whose home isn't the one the files are of, and that has the row all the same, as rows aren't kept apart yet: asked at every address that serves a photo, it answers as for a photo there never was.
    /// The files are where the first home's were before homes, or in another home's folder.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_homes_photo_is_at_none_of_its_addresses(bool beforeHomes)
    {
        var first = Guid.NewGuid();
        var (server, client) = await WithAsync(s => s.AddSingleton(new FirstHome(first)));
        var photo = await AddAsync(client, await RecipeAsync());
        using var browser = await fixture.PageClientAsync("parent-files", server);

        static string[] AddressesOf(Guid id) => [$"/mise/v1/recipe-photos/{id}/file", $"/mise/v1/recipe-photos/{id}/file?size=RECIPE_PHOTO_SIZE_SMALL", $"/mise/recipe-photos/{id}/large", $"/mise/recipe-photos/{id}/small"];
        async Task<List<(HttpStatusCode, string)>> AnswersAsync(Guid id)
        {
            List<(HttpStatusCode, string)> said = [];
            foreach (var address in AddressesOf(id))
            {
                using var answer = await (address.Contains("/v1/", StringComparison.Ordinal) ? client : browser).GetAsync(address, Ct);
                // Which request it was, and a token against forged forms, are no part of what it says.
                var words = System.Text.RegularExpressions.Regex.Replace(await answer.Content.ReadAsStringAsync(Ct), "CfDJ8[A-Za-z0-9_-]+|(?<=\"traceId\":\")[^\"]*", "");
                said.Add((answer.StatusCode, words.Replace(id.ToString(), "", StringComparison.Ordinal)));
            }

            return said;
        }

        // Its own, in its own folder: every address has it.
        Assert.All(await AnswersAsync(photo), a => Assert.Equal(HttpStatusCode.OK, a.Item1));
        foreach (var name in RecipePhotoFiles.Both(photo))
        {
            var from = At(name);
            var to = beforeHomes ? Path.Combine(folder, "mise", name) : Path.Combine(folder, "homes", first.ToString(), "mise", name);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
        }

        var never = await AnswersAsync(Guid.CreateVersion7());
        Assert.All(never, a => Assert.Equal(HttpStatusCode.NotFound, a.Item1));
        Assert.Equal(never, await AnswersAsync(photo));
        Assert.All(RecipePhotoFiles.Both(photo), n => Assert.True(File.Exists(beforeHomes ? Path.Combine(folder, "mise", n) : Path.Combine(folder, "homes", first.ToString(), "mise", n))));
    }

    /// <summary>Between its files and its row a recipe can be deleted by somebody else.</summary>
    [Fact]
    public async Task Files_whose_row_comes_to_nothing_are_removed()
    {
        var recipe = await RecipeAsync();
        var put = new List<string>();
        var (_, client) = await WithAsync(s =>
        {
            s.AddKeyedSingleton<IFiles>("mise", (sp, _) => new Meanwhile(new PartFiles("mise", sp.GetRequiredService<ChosenStore>(), sp.GetRequiredService<ISettings>(), sp.GetRequiredService<StoreMark>().IsOursAsync, sp.GetRequiredService<FirstHome>()), async name =>
            {
                put.Add(name);
                if (put.Count == 2) await OkAsync(await parent.DeleteAsync($"/mise/v1/recipes/{recipe}", Ct));
            }));
        });
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, recipe)).StatusCode);
        Assert.Equal(2, put.Count);
        Assert.DoesNotContain(put, n => File.Exists(At(n)));
    }

    [Fact]
    public async Task Sent_twice_at_once_its_kept_once_with_its_files()
    {
        var (server, client) = await WithAsync();
        var recipe = await RecipeAsync();
        var id = Guid.CreateVersion7();
        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync(client, recipe, id.ToString())))) await OkAsync(answer);
        Assert.Equal((2, 1), (There(id), await DbAsync(server, db => db.RecipePhotos.CountAsync(p => p.RecipeId == Guid.Parse(recipe), Ct))));
    }

    [Fact]
    public async Task While_the_store_is_away_everything_else_works()
    {
        var (server, client) = await WithAsync();
        var recipe = await RecipeAsync();
        var photo = await AddAsync(client, recipe);
        Folders.Shut(folder);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(client, recipe)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync($"/mise/v1/recipe-photos/{photo}/file", Ct)).StatusCode);
        Assert.Single((await OkAsync(await client.GetAsync($"/mise/v1/recipes/{recipe}", Ct)))["photos"]!.AsArray());
        Assert.True((await client.GetAsync("/health/ready", Ct)).IsSuccessStatusCode);

        // The pages: the picture's own address says it's away and isn't kept, the recipe is all there, and whoever adds one is told in plain words.
        using var browser = await fixture.PageClientAsync("parent-files", server);
        var picture = await browser.GetAsync($"/mise/recipe-photos/{photo}/small", Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, picture.StatusCode);
        Assert.False(picture.Headers.CacheControl?.ToString().Contains("immutable", StringComparison.Ordinal) ?? false);
        Assert.Contains("Mix.", await browser.GetStringAsync($"/mise/recipes/{recipe}", Ct));
        var html = await browser.GetStringAsync($"/mise/recipes/{recipe}/photos/add", Ct);
        var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        var refused = await browser.PostAsync($"/mise/recipes/{recipe}/photos", new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" }, { new ByteArrayContent(TestPhotos.Dough(900, 600)) { Headers = { ContentType = new("image/jpeg") } }, "photo", "IMG_0001.jpg" },
        }, Ct);
        Assert.Contains("Photos can't be kept just now.", WebUtility.HtmlDecode(await browser.GetStringAsync(refused.Headers.Location, Ct)));

        Assert.False(await server.Services.GetRequiredService<FilesWatch>().LookAsync(Ct));
        var told = WebUtility.HtmlDecode(await browser.GetStringAsync("/running", Ct));
        Assert.Contains("Photos can\u2019t be added", told);
        Assert.DoesNotContain(folder, told);

        // It can still be removed, and its files go when they can.
        await OkAsync(await client.DeleteAsync($"/mise/v1/recipe-photos/{photo}", Ct));
        Folders.Open(folder);
        await LongAgoAsync(server, 31, photo);
        await TidyAsync(server);
        Assert.Equal(0, There(photo));
        Assert.DoesNotContain("Photos can\u2019t be added", WebUtility.HtmlDecode(await browser.GetStringAsync("/running", Ct)));
        await AddAsync(client, recipe);
    }

    [Fact]
    public async Task With_nowhere_to_keep_them_photos_arent_offered_at_all()
    {
        var recipe = await RecipeAsync();
        var (server, client) = await WithAsync(null, ("Files:Store", "tape"));
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, recipe)).StatusCode);
        using var browser = await fixture.PageClientAsync("parent-files", server);
        foreach (var page in new[] { $"recipes/{recipe}", $"recipes/{recipe}/edit", "recipes/new" })
        {
            var html = await browser.GetStringAsync("/mise/" + page, Ct);
            foreach (var word in new[] { "data-add-photo", "data-step-photos", "add photos", "Add a photo" }) Assert.DoesNotContain(word, html);
        }

        Assert.Contains("Photos aren't kept here", WebUtility.HtmlDecode(await browser.GetStringAsync($"/mise/recipes/{recipe}/photos/add", Ct)));
        Assert.True((await client.GetAsync("/health/ready", Ct)).IsSuccessStatusCode);
        await server.Services.GetRequiredService<FilesWatch>().LookAsync(Ct);
        var told = WebUtility.HtmlDecode(await browser.GetStringAsync("/running", Ct));
        Assert.Contains("Files__Store isn't one of volume, s3, azure, database.", told);
        Assert.DoesNotContain("tape", told);
    }

    /// <summary>As after changing the store without copying first.</summary>
    [Fact]
    public async Task Pictures_that_arent_in_the_store_chosen_are_counted_and_the_command_is_named()
    {
        var recipe = await RecipeAsync();
        var (_, before) = await WithAsync();
        var photo = await AddAsync(before, recipe);
        var (server, client) = await WithAsync(null, ("Files:Store", "database"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/mise/v1/recipe-photos/{photo}/file", Ct)).StatusCode);
        await TidyAsync(server);
        async Task<int> MissingAsync()
        {
            var files = (await OkAsync(await client.GetAsync("/v1/running/settings", Ct)))["files"]!.AsArray().Single(f => S(f, "part") == "mise");
            Assert.Equal("database", S(files, "store"));
            return files!["missing"]?.GetValue<int>() ?? 0;
        }

        var missing = await MissingAsync();
        Assert.InRange(missing, 2, 10_000);
        using var browser = await fixture.PageClientAsync("parent-files", server);
        Assert.Contains("docker compose run --rm foyer files copy --from volume --to database", await browser.GetStringAsync("/running", Ct));

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var said = new StringWriter();
            Assert.Equal(0, await FilesCommand.CopyAsync("volume", "database", scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), server.Services, said, Ct));
        }

        await TidyAsync(server);
        Assert.Equal(missing - 2, await MissingAsync());
        var picture = await client.GetAsync($"/mise/v1/recipe-photos/{photo}/file", Ct);
        Assert.Equal(await File.ReadAllBytesAsync(At(RecipePhotoFiles.Large(photo)), Ct), await picture.Content.ReadAsByteArrayAsync(Ct));
        await using var home = server.Services.CreateAsyncScope();
        Assert.True(await home.ServiceProvider.GetRequiredService<HomeDbContext>().Files.AnyAsync(f => f.Name == At() + "/" + RecipePhotoFiles.Small(photo), Ct));
    }

    [Fact]
    public async Task In_a_store_across_the_network_that_stops_in_the_middle()
    {
        await using var weed = await FileServers.StartS3Async();
        var (server, client) = await WithAsync(null, ("Files:Store", "s3"), ("Files:Endpoint", FileServers.Of(weed).AbsoluteUri), ("Files:AccessKey", FileServers.AccessKey), ("Files:SecretKey", FileServers.SecretKey), ("Home:FilesWait", "10"));
        var recipe = await RecipeAsync();
        // Its first file makes the bucket, and takes it a few seconds.
        var photo = await AddAsync(client, recipe);
        using var picture = await client.GetAsync($"/mise/v1/recipe-photos/{photo}/file?size=RECIPE_PHOTO_SIZE_SMALL", Ct);
        Assert.Equal("image/jpeg", picture.Content.Headers.ContentType?.MediaType);
        Assert.InRange((await picture.Content.ReadAsByteArrayAsync(Ct)).Length, 1000, 200_000);

        var gone = await AddAsync(client, recipe);
        await OkAsync(await client.DeleteAsync($"/mise/v1/recipe-photos/{gone}", Ct));
        await LongAgoAsync(server, 31, gone);
        await TidyAsync(server);
        List<string> left = [];
        await foreach (var file in server.Services.GetRequiredService<ChosenStore>().Store!.ListAsync(At(), Ct)) left.Add(file.Name[(At().Length + 1)..]);
        Assert.Equal(RecipePhotoFiles.Both(photo).Order(), left.Order());

        await weed.StopAsync(Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(client, recipe)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync($"/mise/v1/recipe-photos/{photo}/file", Ct)).StatusCode);
        Assert.Single((await OkAsync(await client.GetAsync($"/mise/v1/recipes/{recipe}", Ct)))["photos"]!.AsArray());
    }

    private sealed class Meanwhile(IFiles files, Func<string, Task> then) : IFiles
    {
        public bool AreKept => files.AreKept;
        public Task<KeptFile?> OpenAsync(string name, CancellationToken ct) => files.OpenAsync(name, ct);
        public Task RemoveAsync(string name, CancellationToken ct) => files.RemoveAsync(name, ct);

        public async Task PutAsync(string name, Stream content, string type, CancellationToken ct)
        {
            await files.PutAsync(name, content, type, ct);
            await then(name);
        }
    }
}
