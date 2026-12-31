using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mise.Server.Data;
using SkiaSharp;

namespace Mise.IntegrationTests;

/// <summary>Photos on recipes and their steps (ADR-0015): made again here, kept apart, and of the step they're of whatever becomes of it.</summary>
[Collection(MiseCollection.Third)]
public sealed class RecipePhotoApiTests(MiseFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<WebApplicationFactory<Program>> servers = [];
    private HttpClient parent = null!;

    public async ValueTask InitializeAsync() => parent = await fixture.ApiClientAsync("parent");

    public async ValueTask DisposeAsync()
    {
        parent.Dispose();
        foreach (var server in servers) await server.DisposeAsync();
    }

    /// <summary>A server of its own with this in its files.</summary>
    private async Task<HttpClient> WithAsync(params (string Key, string Value)[] files) => await OnAsync(b => { foreach (var (key, value) in files) b.UseSetting(key, value); });

    private async Task<HttpClient> OnAsync(Action<IWebHostBuilder> configure)
    {
        servers.Add(fixture.Factory.WithWebHostBuilder(configure));
        var client = servers[^1].CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.TokenForAsync("parent"));
        return client;
    }

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode with = HttpStatusCode.BadRequest)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(with == response.StatusCode, $"{(int)response.StatusCode}: {text}");
        return text;
    }

    private static string S(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";
    private static int N(JsonNode? node, string name) => node?[name]?.GetValue<int>() ?? 0;

    private async Task<string> RecipeAsync(params string[] steps) => S(await OkAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", new
    {
        title = $"Flatbread {tag}", servings = 4, method = (steps.Length == 0 ? ["Mix.", "Rest.", "Shape."] : steps).Select(text => new { text }),
    }, Ct)), "id");

    private static Task<HttpResponseMessage> SendAsync(HttpClient who, string recipe, byte[] content, int step = 0, string caption = "", string id = "") =>
        who.PostAsJsonAsync($"/mise/v1/recipes/{recipe}/photos", new { content, stepNumber = step, caption, id }, Ct);

    private async Task<string> AddAsync(string recipe, int step = 0, string caption = "") => S(await OkAsync(await SendAsync(parent, recipe, TestPhotos.Dough(900, 600), step, caption)), "id");

    private async Task<JsonNode> ReadAsync(string recipe) => await OkAsync(await parent.GetAsync($"/mise/v1/recipes/{recipe}", Ct));
    private async Task<(string Id, int Step)[]> PhotosAsync(string recipe) => [.. ((await ReadAsync(recipe))["photos"]?.AsArray() ?? []).Select(p => (S(p, "id"), N(p, "stepNumber")))];

    private async Task<T> DbAsync<T>(Func<MiseDbContext, Task<T>> what)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await what(scope.ServiceProvider.GetRequiredService<MiseDbContext>());
    }

    [Fact]
    public async Task A_photo_is_made_again_in_two_sizes_with_nothing_of_where_it_was_taken()
    {
        var recipe = await RecipeAsync();
        var added = await OkAsync(await SendAsync(parent, recipe, TestPhotos.WithPlace(TestPhotos.Dough(2400, 1800)), caption: "  Straight from the pan "));
        Assert.Equal((1600, 1200, 480, 360, "Straight from the pan"), (N(added, "width"), N(added, "height"), N(added, "smallWidth"), N(added, "smallHeight"), S(added, "caption")));

        var id = S(added, "id");
        foreach (var (size, side) in new[] { ("", 1600), ("?size=RECIPE_PHOTO_SIZE_LARGE", 1600), ("?size=RECIPE_PHOTO_SIZE_SMALL", 480) })
        {
            using var file = await parent.GetAsync($"/mise/v1/recipe-photos/{id}/file{size}", Ct);
            Assert.Equal((HttpStatusCode.OK, "image/jpeg"), (file.StatusCode, file.Content.Headers.ContentType?.MediaType));
            var cache = file.Headers.CacheControl!;
            Assert.True(cache.Private && cache.MaxAge > TimeSpan.FromDays(300) && cache.Extensions.Any(e => e.Name == "immutable"), cache.ToString());
            var bytes = await file.Content.ReadAsByteArrayAsync(Ct);
            using var picture = SKBitmap.Decode(bytes);
            Assert.Equal(side, picture.Width);
            var text = System.Text.Encoding.Latin1.GetString(bytes);
            Assert.DoesNotContain(TestPhotos.Phone, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Exif", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task What_isnt_a_photo_is_refused_in_plain_words()
    {
        var recipe = await RecipeAsync();
        Assert.Contains("HEIC", await RefusedAsync(await SendAsync(parent, recipe, TestPhotos.Heic())));
        Assert.Contains("Take or choose a photo.", await RefusedAsync(await SendAsync(parent, recipe, [])));
        await RefusedAsync(await SendAsync(parent, recipe, TestPhotos.Bomb()));
        Assert.Contains("step any more", await RefusedAsync(await SendAsync(parent, recipe, TestPhotos.Dough(900, 600), step: 4)));
        await RefusedAsync(await SendAsync(parent, Guid.NewGuid().ToString(), TestPhotos.Dough(900, 600)), HttpStatusCode.NotFound);
        Assert.Empty(await PhotosAsync(recipe));
    }

    [Fact]
    public async Task Sent_twice_its_kept_once()
    {
        var (recipe, id, photo) = (await RecipeAsync(), Guid.NewGuid().ToString(), TestPhotos.Dough(900, 600));
        var both = await Task.WhenAll(SendAsync(parent, recipe, photo, id: id), SendAsync(parent, recipe, photo, id: id));
        foreach (var one in both) Assert.Equal(id, S(await OkAsync(one), "id"));
        Assert.Equal([(id, 0)], await PhotosAsync(recipe));
        // And never answered for another recipe's.
        await RefusedAsync(await SendAsync(parent, await RecipeAsync(), photo, id: id));
    }

    [Fact]
    public async Task Everyone_sees_them_only_who_may_change_recipes_adds_and_removes_and_nobody_signed_out_sees_any()
    {
        var recipe = await RecipeAsync();
        var photo = await AddAsync(recipe);
        using var child = await fixture.ApiClientAsync("child");
        Assert.True((await child.GetAsync($"/mise/v1/recipe-photos/{photo}/file", Ct)).IsSuccessStatusCode);
        await RefusedAsync(await SendAsync(child, recipe, TestPhotos.Dough(900, 600)), HttpStatusCode.Forbidden);
        await RefusedAsync(await child.PatchAsJsonAsync($"/mise/v1/recipe-photos/{photo}", new { caption = "Mine" }, Ct), HttpStatusCode.Forbidden);
        await RefusedAsync(await child.PostAsJsonAsync($"/mise/v1/recipes/{recipe}/photos:order", new { photoIds = new[] { photo } }, Ct), HttpStatusCode.Forbidden);
        await RefusedAsync(await child.DeleteAsync($"/mise/v1/recipe-photos/{photo}", Ct), HttpStatusCode.Forbidden);

        using var nobody = await fixture.ApiClientAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync($"/mise/v1/recipe-photos/{photo}/file", Ct)).StatusCode);
        // The page's address answers as any page does.
        using var signedOut = fixture.Factory.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new("https://localhost") });
        var picture = await signedOut.GetAsync($"/mise/recipe-photos/{photo}/small", Ct);
        var page = await signedOut.GetAsync($"/mise/recipes/{recipe}", Ct);
        Assert.Equal((page.StatusCode, page.Headers.Location?.AbsolutePath), (picture.StatusCode, picture.Headers.Location?.AbsolutePath));
        Assert.NotEqual(HttpStatusCode.OK, picture.StatusCode);
        Assert.Equal([(photo, 0)], await PhotosAsync(recipe));
    }

    [Fact]
    public async Task The_first_of_the_dish_is_the_main_one_until_another_is_put_first()
    {
        var recipe = await RecipeAsync();
        var (step, first, second) = (await AddAsync(recipe, 1), await AddAsync(recipe), await AddAsync(recipe));
        Assert.Equal([(step, 1), (first, 0), (second, 0)], await PhotosAsync(recipe));
        await OkAsync(await parent.PostAsJsonAsync($"/mise/v1/recipes/{recipe}/photos:order", new { photoIds = new[] { second } }, Ct));
        Assert.Equal([(second, 0), (step, 1), (first, 0)], await PhotosAsync(recipe));
        await RefusedAsync(await parent.PostAsJsonAsync($"/mise/v1/recipes/{recipe}/photos:order", new { photoIds = new[] { await AddAsync(await RecipeAsync()) } }, Ct));

        // The plan shows it too.
        var meal = await OkAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = "2062-03-04", slot = "MEAL_SLOT_DINNER", recipeId = recipe }, Ct));
        Assert.Equal(second, S(meal["photo"], "id"));
    }

    [Fact]
    public async Task A_step_keeps_its_photo_when_its_moved_reworded_or_joined_by_another()
    {
        var recipe = await RecipeAsync("Mix.", "Rest.", "Shape.");
        var (mix, rest, dish) = (await AddAsync(recipe, 1), await AddAsync(recipe, 2), await AddAsync(recipe));
        async Task SaveAsync(params object[] method) => await OkAsync(await parent.PutAsJsonAsync($"/mise/v1/recipes/{recipe}", new { title = $"Flatbread {tag}", servings = 4, method }, Ct));

        // By name, as the editor sends it.
        await SaveAsync(new { text = "Warm the bowl." }, new { text = "Rest it in a warm place.", photoIds = new[] { rest } }, new { text = "Mix.", photoIds = new[] { mix } });
        Assert.Equal([(mix, 3), (rest, 2), (dish, 0)], await PhotosAsync(recipe));
        Assert.Equal([rest], (await ReadAsync(recipe))["method"]![1]!["photoIds"]!.AsArray().Select(p => p!.GetValue<string>()));

        // By its words, for somebody who says nothing of photos.
        await SaveAsync(new { text = "Mix." }, new { text = "Rest it in a warm place." });
        Assert.Equal([(mix, 1), (rest, 2), (dish, 0)], await PhotosAsync(recipe));

        // Its step gone, it stays, after the others.
        await SaveAsync(new { text = "Rest it in a warm place.", photoIds = new[] { rest } });
        Assert.Equal([(rest, 1), (dish, 0), (mix, 0)], await PhotosAsync(recipe));

        // And can be given a step again.
        await OkAsync(await parent.PatchAsJsonAsync($"/mise/v1/recipe-photos/{mix}", new { stepNumber = 1 }, Ct));
        await RefusedAsync(await parent.PatchAsJsonAsync($"/mise/v1/recipe-photos/{mix}", new { stepNumber = 2 }, Ct));
        Assert.Contains((mix, 1), await PhotosAsync(recipe));
    }

    [Fact]
    public async Task Removed_or_with_its_recipe_both_pictures_go()
    {
        var recipe = await RecipeAsync();
        var (one, two) = (Guid.Parse(await AddAsync(recipe)), Guid.Parse(await AddAsync(recipe, 1)));
        Task<int> KeptAsync() => DbAsync(async db => await db.RecipePhotos.CountAsync(p => p.Id == one || p.Id == two, Ct) + (10 * await db.RecipePhotoFiles.CountAsync(p => p.PhotoId == one || p.PhotoId == two, Ct)));
        Assert.Equal(22, await KeptAsync());
        await OkAsync(await parent.DeleteAsync($"/mise/v1/recipe-photos/{one}", Ct));
        Assert.Equal(11, await KeptAsync());
        await RefusedAsync(await parent.GetAsync($"/mise/v1/recipe-photos/{one}/file", Ct), HttpStatusCode.NotFound);
        await OkAsync(await parent.DeleteAsync($"/mise/v1/recipes/{recipe}", Ct));
        Assert.Equal(0, await KeptAsync());
    }

    [Fact]
    public async Task Nothing_that_reads_recipes_reads_a_picture()
    {
        var recipe = await RecipeAsync();
        var photo = await AddAsync(recipe);
        await AddAsync(recipe, 2);
        await OkAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = "2062-04-05", slot = "MEAL_SLOT_DINNER", recipeId = recipe }, Ct));

        var heard = new Heard();
        using var client = await OnAsync(b => b.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command", "Information").ConfigureLogging(l => l.AddProvider(heard)));
        await OkAsync(await client.GetAsync("/mise/v1/recipes/" + recipe, Ct));
        heard.Said.Clear();
        foreach (var read in new[] { $"recipes/{recipe}", $"recipes?query={tag}", "weeks/2062-04-05", $"recipes/{recipe}/cook-plan?servings=4" }) await OkAsync(await client.GetAsync("/mise/v1/" + read, Ct));
        var cook = S(await OkAsync(await client.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe, servings = 4 }, Ct)), "id");
        var plan = await OkAsync(await client.GetAsync($"/mise/v1/cook-sessions/{cook}", Ct));
        Assert.Single(plan["plan"]!["steps"]![1]!["photos"]!.AsArray());

        Assert.Contains(heard.Said, s => s.Contains("recipe_photos", StringComparison.Ordinal));
        Assert.DoesNotContain(heard.Said, s => s.Contains("recipe_photo_files", StringComparison.Ordinal));
        // And it would have been heard.
        Assert.True((await client.GetAsync($"/mise/v1/recipe-photos/{photo}/file", Ct)).IsSuccessStatusCode);
        Assert.Contains(heard.Said, s => s.Contains("recipe_photo_files", StringComparison.Ordinal));
    }

    [Fact]
    [Setting("mise.recipe_photo_side")]
    public async Task A_photo_is_kept_as_large_as_the_home_says()
    {
        var recipe = await RecipeAsync();
        using var small = await WithAsync(("Mise:RecipePhotoSide", "800"));
        Assert.Equal((800, 480), (N(await OkAsync(await SendAsync(small, recipe, TestPhotos.Dough(2400, 1800))), "width"), N((await ReadAsync(recipe))["photos"]![0], "smallWidth")));
        Assert.Equal(1600, N(await OkAsync(await SendAsync(parent, recipe, TestPhotos.Dough(2400, 1800))), "width"));
    }

    [Fact]
    [Setting("mise.recipe_photos_each")]
    public async Task A_recipe_has_no_more_than_the_home_says()
    {
        var recipe = await RecipeAsync();
        await AddAsync(recipe);
        await AddAsync(recipe, 1);
        using var few = await WithAsync(("Mise:RecipePhotosEach", "2"));
        await RefusedAsync(await SendAsync(few, recipe, TestPhotos.Dough(900, 600)));
        Assert.Equal(2, (await PhotosAsync(recipe)).Length);
        await AddAsync(recipe);
    }

    [Fact]
    [Setting("mise.cook_photo_file")]
    public async Task One_file_can_be_as_large_as_whoever_runs_Foyer_says()
    {
        var (recipe, photo) = (await RecipeAsync(), TestPhotos.Dough(2400, 1800));
        using var little = await WithAsync(("Mise:CookPhotoFile", (2 * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var big = new byte[(2 * 1024 * 1024) + 1];
        photo.CopyTo(big, 0);
        Assert.Contains("bigger than 2 MB", await RefusedAsync(await SendAsync(little, recipe, big)));
    }

    [Fact]
    public async Task The_form_works_by_itself_and_needs_its_token()
    {
        var recipe = await RecipeAsync();
        using var browser = await fixture.PageClientAsync("parent-photos");
        var html = await browser.GetStringAsync($"/mise/recipes/{recipe}/photos/add?step=2", Ct);
        string Value(string name) => Regex.Match(html, $"name=\"{name}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        MultipartFormDataContent Form(bool token, byte[]? photo)
        {
            var form = new MultipartFormDataContent { { new StringContent(Value("back")), "back" }, { new StringContent("2"), "step" }, { new StringContent(Value("photoId")), "photoId" }, { new StringContent("Puffed up"), "caption" } };
            if (token) form.Add(new StringContent(Value("__RequestVerificationToken")), "__RequestVerificationToken");
            // A browser sends both boxes, the one left alone with nothing in it.
            form.Add(new ByteArrayContent([]), "photo", "nothing");
            if (photo is not null) form.Add(new ByteArrayContent(photo) { Headers = { ContentType = new("image/jpeg") } }, "photo", "IMG_0001.jpg");
            return form;
        }

        var address = $"/mise/recipes/{recipe}/photos";
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync(address, Form(false, TestPhotos.Dough(900, 600)), Ct)).StatusCode);
        var nothing = await browser.PostAsync(address, Form(true, null), Ct);
        Assert.Equal(HttpStatusCode.SeeOther, nothing.StatusCode);
        Assert.Contains("Take or choose a photo.", WebUtility.HtmlDecode(await browser.GetStringAsync(nothing.Headers.Location, Ct)));
        Assert.Empty(await PhotosAsync(recipe));

        var done = await browser.PostAsync(address, Form(true, TestPhotos.Dough(900, 600)), Ct);
        Assert.Equal((HttpStatusCode.SeeOther, $"/mise/recipes/{recipe}"), (done.StatusCode, done.Headers.Location?.OriginalString));
        var photo = Assert.Single(await PhotosAsync(recipe));
        Assert.Equal(2, photo.Step);
        Assert.Contains($"/mise/recipe-photos/{photo.Id}/small", await browser.GetStringAsync($"/mise/recipes/{recipe}", Ct));

        using var picture = await browser.GetAsync($"/mise/recipe-photos/{photo.Id}/small", Ct);
        Assert.Equal(("image/jpeg", true), (picture.Content.Headers.ContentType?.MediaType, picture.Headers.CacheControl?.ToString().Contains("immutable", StringComparison.Ordinal)));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"/mise/recipe-photos/{Guid.NewGuid()}/small", Ct)).StatusCode);

        // Removing it has to be said.
        var gone = await browser.PostAsync($"{address}/{photo.Id}/delete", new FormUrlEncodedContent([new("__RequestVerificationToken", Value("__RequestVerificationToken"))]), Ct);
        Assert.Equal(HttpStatusCode.SeeOther, gone.StatusCode);
        Assert.Single(await PhotosAsync(recipe));

        using var child = await fixture.PageClientAsync("child-photos");
        Assert.DoesNotContain("data-add-photo", await child.GetStringAsync($"/mise/recipes/{recipe}", Ct));
        Assert.NotEqual(HttpStatusCode.OK, (await child.GetAsync($"/mise/recipes/{recipe}/photos/add", Ct)).StatusCode);
        Assert.DoesNotContain("/delete", await child.GetStringAsync($"/mise/recipes/{recipe}/photos/{photo.Id}", Ct));
    }

    private sealed class Heard : ILoggerProvider
    {
        public ConcurrentQueue<string> Said { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Writes(categoryName.EndsWith("Database.Command", StringComparison.Ordinal) ? Said : null);
        public void Dispose() { }

        private sealed class Writes(ConcurrentQueue<string>? to) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => to is not null;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => to?.Enqueue(formatter(state, exception));
        }
    }
}
