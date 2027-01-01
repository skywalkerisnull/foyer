using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Potager.EndToEndTests;

/// <summary>The garden's map, on a phone. The garden is invented: 9 by 7 metres.</summary>
public partial class MapJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static ILocator Button(IPage page, string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private static async Task<JsonNode> AddAsync(HttpClient api, string path, object body)
    {
        using var answer = await api.PostAsJsonAsync("/potager/v1/" + path, body, Ct);
        var said = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, said);
        return JsonNode.Parse(said)!;
    }

    private sealed record Phone(Arrangement Foyer, HttpClient Api, IPage Page, List<string> Problems) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Api.Dispose();
            await Page.Context.CloseAsync();
            await Foyer.DisposeAsync();
        }

        private int pictures;

        /// <summary>A picture of what's on the screen, for whoever asks for them: SHOTS is the folder.</summary>
        public async Task PictureAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("SHOTS") is not { } folder) return;
            await StillAsync();
            await File.WriteAllBytesAsync(Path.Combine(folder, $"walk-{Page.ViewportSize!.Width}-{++pictures:00}-{name}.png"), await Page.ScreenshotAsync(), Ct);
        }

        public Task GoAsync(string path) => Page.GotoAsync(new Uri(Foyer.Address, "/potager/" + path).ToString());

        /// <summary>Where a bed is, as the server has it: across, down, turned, wide and long.</summary>
        public async Task<string> WhereAsync(string name)
        {
            var bed = (await Api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["beds"]!.AsArray().FirstOrDefault(b => (string)b!["name"]! == name);
            return bed?["placement"] is { } at ? $"{at["xCm"]} {at["yCm"]} {at["turnDeg"]} {bed["widthCm"]} {bed["lengthCm"]}" : "";
        }

        public async Task HasAsync(string name, string where)
        {
            for (var i = 0; i < 50 && await WhereAsync(name) != where; i++) await Task.Delay(100, Ct);
            Assert.Equal(where, await WhereAsync(name));
        }

        /// <summary>A place on the map, in points on the screen.</summary>
        public async Task<(double X, double Y)> AtAsync(double x, double y)
        {
            var point = await Page.EvaluateAsync<double[]>("([x, y]) => { const p = new DOMPoint(x, y).matrixTransform(document.querySelector('.map .ground').getScreenCTM()); return [p.x, p.y]; }", new[] { x, y });
            return (point[0], point[1]);
        }

        public async Task<(double X, double Y)> GripAsync(string which)
        {
            var box = (await Page.Locator($"[data-grip={which}]").BoundingBoxAsync())!;
            // A finger's width.
            Assert.True(box is { Width: >= 43, Height: >= 43 }, $"{box.Width} by {box.Height}");
            return (box.X + box.Width / 2, box.Y + box.Height / 2);
        }

        /// <summary>The service worker has taken charge, as it has on any phone that has been here before.</summary>
        public async Task WorkerAsync()
        {
            await Page.EvaluateAsync("navigator.serviceWorker.ready.then(() => null)");
            // A page that opened as it took over isn't its own; the next one is.
            await Page.ReloadAsync();
            await Page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");
        }

        /// <summary>One page has faded into the next: until then the browser hears no finger.</summary>
        public Task StillAsync() => Page.WaitForFunctionAsync("() => !document.getAnimations().some(a => a.effect?.pseudoElement?.startsWith('::view-transition'))");

        /// <summary>
        /// Presses it, and again when the browser made no click of that, as a person would. Chromium makes none of a press soon after a drag. Once there's been a click it isn't pressed again: what that does is ours.
        /// </summary>
        public async Task PressAsync(ILocator on)
        {
            for (var tries = 1; tries <= 4; tries++)
            {
                await on.EvaluateAsync("el => { window.clicked = false; el.addEventListener('click', () => { window.clicked = true; }, { once: true, capture: true }); }");
                await on.TapAsync();
                for (var i = 0; i < 10; i++)
                {
                    if (await Page.EvaluateAsync<bool>("window.clicked !== false")) return;
                    await Task.Delay(100, Ct);
                }

                TestContext.Current.TestOutputHelper?.WriteLine($"Press {tries} got no click.");
            }

            Assert.Fail("Pressed four times, and no click came of it.");
        }

        /// <summary>One finger, put down, moved in steps and lifted: real touches, so the browser would scroll if it were going to.</summary>
        public async Task DragAsync((double X, double Y) from, (double X, double Y) to, bool onMap = true)
        {
            await StillAsync();
            // A finger off the map draws nothing, and what's missing would only be noticed later.
            if (onMap) Assert.True(await Page.EvaluateAsync<bool>("([x, y]) => Boolean(document.elementFromPoint(x, y)?.closest('.map'))", new[] { from.X, from.Y }), $"There's no map at {from.X:0}, {from.Y:0}: it's off the screen, or under something.");
            var touch = await Page.Context.NewCDPSessionAsync(Page);
            Task SendAsync(string type, params object[] points) => touch.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = type, ["touchPoints"] = points });
            await SendAsync("touchStart", new { x = from.X, y = from.Y });
            for (var i = 1; i <= 8; i++) await SendAsync("touchMove", new { x = from.X + (to.X - from.X) * i / 8, y = from.Y + (to.Y - from.Y) * i / 8 });
            await SendAsync("touchEnd");
            await touch.DetachAsync();
            // A tap within about 0.7 s of a drag's end gets no click from Chromium, wherever it lands, and the next one does. A person presses again; here it's waited out.
            await Task.Delay(1200, Ct);
        }
    }

    private async Task<Phone> StartAsync(bool script = true, bool drawn = true, bool touch = true, bool house = false)
    {
        var foyer = await Arrangement.StartAsync(services, false, house ? ["potager", "tablinum"] : ["potager"], () => [new Mise.Server.MiseModule(), new PotagerModule(), .. house ? (Foyer.IModule[])[new Tablinum.TablinumModule()] : []], null, "--Push:Enabled=false");
        var api = await foyer.ApiAsync("parent");
        if (drawn)
        {
            (await api.PostAsJsonAsync("/potager/v1/areas", new { name = "Garden", widthCm = 900, lengthCm = 700 }, Ct)).EnsureSuccessStatusCode();
            await AddAsync(api, "beds", new { name = "Box 1", kind = "BED_KIND_RAISED", widthCm = 300, lengthCm = 200, placement = new { xCm = 300, yCm = 300 } });
        }

        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, HasTouch = touch, ViewportSize = touch ? new() { Width = 390, Height = 844 } : new() { Width = 1280, Height = 900 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        var problems = new List<string>();
        page.PageError += (_, e) => problems.Add(e);
        page.Console += (_, m) => { if (m.Type == "error") problems.Add(m.Text); };
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return new(foyer, api, page, problems);
    }

    /// <summary>An empty garden, drawn for the first time: nine boxes, and a patio. Every press is counted, and so is everything typed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_whole_garden_is_drawn_in_two_dozen_presses_and_one_word(bool touch)
    {
        await using var phone = await StartAsync(drawn: false, touch: touch);
        var (page, presses) = (phone.Page, 0);
        Task PressAsync(ILocator what) { presses++; return touch ? what.TapAsync() : what.ClickAsync(); }
        Task LinkAsync(string name) => PressAsync(page.Locator("main").GetByRole(AriaRole.Link, new() { Name = name, Exact = true }));
        Task ButtonAsync(string name) => PressAsync(Button(page, name));
        async Task DragAsync((double X, double Y) from, (double X, double Y) to)
        {
            if (touch) { await phone.DragAsync(from, to); return; }
            await page.Mouse.MoveAsync((float)from.X, (float)from.Y);
            await page.Mouse.DownAsync();
            await page.Mouse.MoveAsync((float)to.X, (float)to.Y, new() { Steps = 8 });
            await page.Mouse.UpAsync();
        }

        await phone.GoAsync("garden");
        await LinkAsync("Draw the garden");
        await ButtonAsync("10 × 8 m");
        await LinkAsync("Wicking box");
        await ButtonAsync("WaterUps Oasis 1680");
        await Expect(page.GetByLabel("How much water it holds, litres")).ToHaveValueAsync("140");
        await Expect(page.GetByLabel("It has a float that shows its level")).Not.ToBeCheckedAsync();
        await PressAsync(page.GetByLabel("It has a float that shows its level"));
        await ButtonAsync("Put it on the map");
        await phone.HasAsync("Box 1", "500 400 0 167 87");
        await ButtonAsync("Add 2 more like Box 1");
        await Expect(page.Locator(".map a.b")).ToHaveCountAsync(3);

        await DragAsync(await phone.AtAsync(500, 400), await phone.AtAsync(500, 150));
        var moved = "";
        for (var i = 0; i < 50 && (moved = await phone.WhereAsync("Box 1")).StartsWith("500 400", StringComparison.Ordinal); i++) await Task.Delay(100, Ct);
        Assert.InRange(int.Parse(moved.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture), 130, 170);
        await ButtonAsync("Turn 90°");
        await phone.HasAsync("Box 1", moved.Replace(" 0 167", " 90 167", StringComparison.Ordinal));
        await LinkAsync("Close");

        await LinkAsync("Wicking box");
        await ButtonAsync("WaterUps Square Planter");
        // The form is drawn again with its litres: a tick before that would be lost.
        await Expect(page.GetByLabel("How much water it holds, litres")).ToHaveValueAsync("18");
        await PressAsync(page.GetByLabel("It has a float that shows its level"));
        await ButtonAsync("Put it on the map");
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 4");
        await ButtonAsync("Add 5 more like Box 4");
        await Expect(page.Locator(".map a.b")).ToHaveCountAsync(9);
        await LinkAsync("Close");

        await LinkAsync("Add another area");
        presses++;
        await page.GetByLabel("What it's called").FillAsync("Patio");
        await ButtonAsync("5 × 4 m");
        await Expect(page.Locator(".areas [aria-current]")).ToHaveTextAsync("Patio");
        await Expect(page.Locator(".map a.b")).ToHaveCountAsync(0);
        await PressAsync(page.Locator(".areas a").First);
        await Expect(page.Locator(".map a.b")).ToHaveCountAsync(9);
        await PressAsync(page.Locator(".map a.b", new() { HasText = "Box 2" }));
        await ButtonAsync("Move to Patio");
        await Expect(page.Locator(".areas [aria-current]")).ToHaveTextAsync("Patio");
        await phone.HasAsync("Box 2", "250 200 0 167 87");
        await PressAsync(page.GetByRole(AriaRole.Button, new() { Name = "Undo the last change" }));
        for (var i = 0; i < 50 && await phone.WhereAsync("Box 2") == "250 200 0 167 87"; i++) await Task.Delay(100, Ct);
        Assert.NotEqual("250 200 0 167 87", await phone.WhereAsync("Box 2"));

        var beds = (await phone.Api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["beds"]!.AsArray();
        Assert.Equal([.. Enumerable.Repeat((167, 87, 140, true), 3), .. Enumerable.Repeat((47, 47, 18, true), 6)], beds.OrderBy(b => (string)b!["name"]!, StringComparer.Ordinal).Select(b => ((int)b!["widthCm"]!, (int)b["lengthCm"]!, (int)b["reservoirLitres"]!, (bool)b["hasFloat"]!)));
        // And opening the garden, which every start is by. The drag isn't a press.
        Assert.Equal(22, presses);
        Assert.Empty(phone.Problems);
    }

    /// <summary>What someone with a phone in one hand does: three long boxes and six small ones, one of each turned. Every tap is counted, and every scroll to what's tapped.</summary>
    [Fact]
    public async Task Nine_boxes_with_two_turned_are_drawn_with_one_thumb()
    {
        await using var phone = await StartAsync(drawn: false);
        var (page, taps, scrolls) = (phone.Page, 0, new List<string>());
        async Task TapAsync(ILocator what)
        {
            await what.WaitForAsync();
            await phone.StillAsync();
            if (!await InReachAsync(what)) scrolls.Add(what.ToString()!);
            taps++;
            await what.TapAsync();
        }
        Task LinkAsync(string name) => TapAsync(page.Locator("main").GetByRole(AriaRole.Link, new() { Name = name, Exact = true }));
        Task ButtonAsync(string name) => TapAsync(Button(page, name));
        async Task OnMapAsync(string name)
        {
            // The small ones are looked at closer first, by the same tap.
            for (var i = 0; i < 2 && !(await page.Locator(".sheet h2").AllTextContentsAsync()).Contains(name); i++)
            {
                await phone.StillAsync();
                taps++;
                var at = (await phone.WhereAsync(name)).Split(' ');
                var (x, y) = await phone.AtAsync(int.Parse(at[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(at[1], System.Globalization.CultureInfo.InvariantCulture));
                await page.Touchscreen.TapAsync((float)x, (float)y);
                await Task.Delay(700, Ct);
            }

            await Expect(page.Locator(".sheet h2")).ToHaveTextAsync(name);
        }

        await phone.GoAsync("garden");
        await phone.PictureAsync("empty");
        await LinkAsync("Draw the garden");
        await phone.PictureAsync("how-big");
        await ButtonAsync("10 × 8 m");
        await phone.PictureAsync("nothing-yet");
        await LinkAsync("Wicking box");
        await phone.PictureAsync("which");
        await ButtonAsync("WaterUps Oasis 1680");
        await Expect(page.Locator(".ghost .shape")).ToBeVisibleAsync();
        await phone.PictureAsync("picked");
        await TapAsync(page.GetByLabel("It has a float that shows its level"));
        await phone.PictureAsync("float");
        await ButtonAsync("Put it on the map");
        await phone.HasAsync("Box 1", "500 400 0 167 87");
        await phone.PictureAsync("put");
        await ButtonAsync("Add 2 more like Box 1");
        await Expect(page.Locator(".map a.b")).ToHaveCountAsync(3);
        await phone.PictureAsync("three");
        await OnMapAsync("Box 2");
        await ButtonAsync("Turn 90°");
        for (var i = 0; i < 50 && !(await phone.WhereAsync("Box 2")).Contains(" 90 ", StringComparison.Ordinal); i++) await Task.Delay(100, Ct);
        await phone.PictureAsync("turned");
        await LinkAsync("Close");
        await LinkAsync("Wicking box");
        await ButtonAsync("WaterUps Square Planter");
        await phone.PictureAsync("square");
        await TapAsync(page.GetByLabel("It has a float that shows its level"));
        await ButtonAsync("Put it on the map");
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 4");
        await phone.PictureAsync("square-put");
        await ButtonAsync("Add 5 more like Box 4");
        await Expect(page.Locator(".map a.b")).ToHaveCountAsync(9);
        await phone.PictureAsync("nine");
        await OnMapAsync("Box 9");
        await phone.PictureAsync("closer");
        await ButtonAsync("Turn 15° clockwise");
        for (var i = 0; i < 50 && !(await phone.WhereAsync("Box 9")).Contains(" 15 ", StringComparison.Ordinal); i++) await Task.Delay(100, Ct);
        await phone.PictureAsync("small-turned");
        await LinkAsync("Done");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Garden");
        await Expect(page.Locator(".map .b")).ToHaveCountAsync(9);
        await phone.PictureAsync("done");
        // The two scrolls are to say it has a float.
        Assert.True((taps, scrolls.Count) == (19, 2), $"{taps} taps, and scrolled to {string.Join(", ", scrolls)}");
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task Six_small_boxes_side_by_side_are_told_apart_and_each_can_be_tapped()
    {
        await using var phone = await StartAsync(drawn: false);
        var page = phone.Page;
        (await phone.Api.PostAsJsonAsync("/potager/v1/areas", new { name = "Garden", widthCm = 1000, lengthCm = 800 }, Ct)).EnsureSuccessStatusCode();
        var ids = new List<string>();
        foreach (var (_, _, _, body) in Boxes.Nine()) ids.Add((string)(await AddAsync(phone.Api, "beds", body))["id"]!);
        await phone.GoAsync("garden");
        // Their numbers for their names, none on another.
        var shown = "[...document.querySelectorAll('.map .name, .map .num')].filter(t => t.getBoundingClientRect().width > 0)";
        Assert.Equal(["4", "5", "6", "7", "8", "9"], (await page.EvaluateAsync<string[]>(shown + ".map(t => t.textContent)")).Where(t => t.Length == 1));
        Assert.False(await page.EvaluateAsync<bool>($"(() => {{ const at = {shown}.map(t => t.getBoundingClientRect()); return at.some((a, i) => at.some((b, j) => i < j && a.left < b.right && b.left < a.right && a.top < b.bottom && b.top < a.bottom)); }})()"));

        // A finger that's on two of them looks closer, and then it's on one.
        foreach (var n in (int[])[4, 6, 9])
        {
            await phone.GoAsync("garden");
            var (_, x, y, _) = Boxes.Nine().ElementAt(n - 1);
            // Between it and its neighbour.
            var near = await phone.AtAsync(n == 9 ? x - 25 : x + 25, y);
            await page.Touchscreen.TapAsync((float)near.X, (float)near.Y);
            await Expect(page.Locator($"#map-{ids[n - 1]}")).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("small"));
            Assert.EndsWith("/potager/garden", page.Url, StringComparison.Ordinal);
            var body = (await page.Locator($"#map-{ids[n - 1]} .shape").BoundingBoxAsync())!;
            Assert.True(body is { Width: >= 44, Height: >= 44 }, $"{body.Width} by {body.Height}");
            var on = await phone.AtAsync(x, y + 12);
            await page.Touchscreen.TapAsync((float)on.X, (float)on.Y);
            await page.WaitForURLAsync(url => url.Contains(ids[n - 1], StringComparison.Ordinal));
        }

        Assert.Empty(phone.Problems);
    }

    /// <summary>Five more of one, without the script.</summary>
    [Fact]
    public async Task Copies_and_a_known_planter_need_no_script()
    {
        await using var phone = await StartAsync(script: false, drawn: false);
        var page = phone.Page;
        (await phone.Api.PostAsJsonAsync("/potager/v1/areas", new { name = "Garden", widthCm = 1000, lengthCm = 800 }, Ct)).EnsureSuccessStatusCode();
        await phone.GoAsync("garden/edit?add=box");
        await Button(page, "WaterUps Square Planter").ClickAsync();
        // Something typed goes over what the list filled in, and nothing typed is worked out only when asked.
        await page.GetByLabel("How much water it holds, litres").FillAsync("");
        await page.GetByLabel("Not sure: use about 20 litres").CheckAsync();
        await Button(page, "Put it on the map").ClickAsync();
        await Button(page, "Add 5 more like Box 1").ClickAsync();
        await Expect(page.Locator(".map a.b")).ToHaveCountAsync(6);
        var beds = (await phone.Api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["beds"]!.AsArray();
        Assert.All(beds, b => Assert.Equal((47, 47, 20), ((int)b!["widthCm"]!, (int)b["lengthCm"]!, (int)b["reservoirLitres"]!)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_garden_is_drawn_with_numbers_alone(bool script)
    {
        await using var phone = await StartAsync(script, drawn: false);
        var page = phone.Page;
        await phone.GoAsync("garden/edit");
        await Expect(page.Locator("h1")).ToHaveTextAsync("How big is the garden?");
        await Expect(page.GetByLabel("What it's called")).ToHaveValueAsync("Garden");
        await page.GetByLabel("Across, m").FillAsync("9");
        await page.GetByLabel("Up and down, m").FillAsync("7");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Changing the garden");

        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Bed", Exact = true }).ClickAsync();
        await page.GetByLabel("Raised bed").CheckAsync();
        await page.GetByLabel("Wide, m").FillAsync("2");
        await page.GetByLabel("Long, m").FillAsync("1");
        await page.GetByLabel("Name").FillAsync("Box 1");
        await Button(page, "Put it on the map").ClickAsync();
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 1");
        await phone.HasAsync("Box 1", "450 350 0 200 100");
        await Button(page, "Right 5 cm").ClickAsync();
        await phone.HasAsync("Box 1", "455 350 0 200 100");
        await Button(page, "Turn 15° clockwise").ClickAsync();
        await phone.HasAsync("Box 1", "455 350 15 200 100");
        await page.GetByLabel("From the left, m").FillAsync("3.4");
        await Button(page, "Save").ClickAsync();
        await phone.HasAsync("Box 1", "340 350 15 200 100");
        await page.GetByRole(AriaRole.Button, new() { Name = "Undo the last change" }).ClickAsync();
        await phone.HasAsync("Box 1", "455 350 15 200 100");
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task A_bed_is_dragged_resized_and_turned_by_touch()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit");
        // What isn't chosen isn't moved: the map is, or nothing.
        await phone.DragAsync(await phone.AtAsync(300, 300), await phone.AtAsync(500, 400));
        await phone.HasAsync("Box 1", "300 300 0 300 200");
        var bed = await phone.AtAsync(300, 300);
        await page.Touchscreen.TapAsync((float)bed.X, (float)bed.Y);
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 1");

        await phone.DragAsync(await phone.AtAsync(300, 300), await phone.AtAsync(502, 399));
        await phone.HasAsync("Box 1", "500 400 0 300 200");
        await Expect(page.GetByLabel("From the left, m")).ToHaveValueAsync("5.00");

        // By the corner: the one across from it stays.
        var (from, one, two) = (await phone.GripAsync("size"), await phone.AtAsync(0, 0), await phone.AtAsync(-100, 40));
        await phone.DragAsync(from, (from.X + two.X - one.X, from.Y + two.Y - one.Y));
        await phone.HasAsync("Box 1", "450 420 0 200 240");

        // A quarter turn: the handle goes from the top to the right.
        await phone.DragAsync(await phone.GripAsync("turn"), await phone.AtAsync(700, 420));
        await phone.HasAsync("Box 1", "450 420 90 200 240");
        Assert.Empty(phone.Problems);
    }

    /// <summary>On a slow connection the form for a new one is still being drawn again, with a known planter's size, while they go on with it.</summary>
    [Fact]
    public async Task What_is_ticked_typed_and_pressed_while_the_form_is_drawn_again_isnt_lost()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit?add=box");
        var (asked, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        await page.RouteAsync("**/potager/garden/edit*", async route =>
        {
            if (route.Request.Method == "POST" && asked.TrySetResult()) await answer.Task;
            await route.ContinueAsync();
        });
        await Button(page, "WaterUps Square Planter").ClickAsync();
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await page.GetByLabel("It has a float that shows its level").CheckAsync();
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("By the door");
        await Button(page, "Put it on the map").ClickAsync();
        answer.SetResult();

        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("By the door");
        var bed = (await phone.Api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["beds"]!.AsArray().Single(b => (string)b!["name"]! == "By the door")!;
        Assert.Equal((47, 18, true), ((int)bed["widthCm"]!, (int)bed["reservoirLitres"]!, (bool)bed["hasFloat"]!));
        Assert.Empty(phone.Problems);
    }

    /// <summary>On a slow phone the next number is typed, and Save pressed, before the last move is answered: the form drawn again keeps it, and it's saved.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_number_typed_while_the_last_move_is_sent_isnt_lost(bool saved)
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit");
        await page.Locator("a.b").ClickAsync();
        await Expect(page.Locator(".hold")).ToBeAttachedAsync();
        var (asked, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        await page.RouteAsync("**/potager/garden/edit*", async route =>
        {
            if (route.Request.Method == "POST" && asked.TrySetResult()) await answer.Task;
            await route.ContinueAsync();
        });
        await Button(page, "Turn 15° clockwise").ClickAsync();
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await page.GetByLabel("From the left, m").FillAsync("3.4");
        if (saved) await Button(page, "Save").ClickAsync();
        var drawn = page.WaitForResponseAsync(r => r.Request.Method == "POST" && r.Url.Contains("/garden/edit", StringComparison.Ordinal));
        answer.SetResult();
        await drawn;

        if (!saved)
        {
            await phone.HasAsync("Box 1", "300 300 15 300 200");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Undo the last change" })).ToBeVisibleAsync();
            await Expect(page.GetByLabel("From the left, m")).ToHaveValueAsync("3.4");
            await Button(page, "Save").ClickAsync();
        }

        await phone.HasAsync("Box 1", "340 300 15 300 200");
        Assert.Empty(phone.Problems);
    }

    /// <summary>The steps are chosen in Settings, and the map goes by them. With SHOTS, the garden's settings and the map are kept to look at.</summary>
    [Fact]
    public async Task The_map_goes_by_the_steps_chosen_in_settings()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        var settings = new Uri(phone.Foyer.Address, "/settings/apps/potager").ToString();
        async Task ChooseAsync(string id, Func<ILocator, Task> choose)
        {
            await page.GotoAsync(settings);
            await page.EvaluateAsync("document.querySelectorAll('main details').forEach(d => d.open = true)");
            var row = page.Locator($"form[id='potager.{id}']");
            await choose(row);
            await row.GetByRole(AriaRole.Button, new() { NameRegex = new("^Save ") }).ClickAsync();
            await Expect(page.Locator($"[id='potager.{id}'] small[role=status]")).ToHaveTextAsync("Saved.");
        }

        await ChooseAsync("map_steps", row => row.Locator("input[type=number]").FillAsync("20"));
        await ChooseAsync("map_turn", row => row.Locator("select").SelectOptionAsync("10"));
        await Arrangement.SettleAsync();

        await phone.GoAsync("garden/edit");
        await page.Locator("a.b").ClickAsync();
        await Expect(page.Locator(".hold")).ToBeAttachedAsync();
        await Button(page, "Right 20 cm").ClickAsync();
        await Button(page, "Turn 10° clockwise").ClickAsync();
        await phone.HasAsync("Box 1", "320 300 10 300 200");
        // By the handle, a quarter of the way round and a bit.
        await phone.DragAsync(await phone.GripAsync("turn"), await phone.AtAsync(720, 400));
        await phone.HasAsync("Box 1", "320 300 100 300 200");
        Assert.Empty(phone.Problems);

        if (Environment.GetEnvironmentVariable("SHOTS") is not { } folder) return;
        var state = await page.Context.StorageStateAsync();
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (1280, ColorScheme.Light), (1280, ColorScheme.Dark) })
        {
            await using var context = await browser.Chromium.NewContextAsync(new() { StorageState = state, ColorScheme = scheme, ViewportSize = new() { Width = width, Height = 900 } });
            var look = await context.NewPageAsync();
            await look.GotoAsync(settings);
            await look.ScreenshotAsync(new() { Path = Path.Combine(folder, $"settings-closed-{width}-{scheme}.png") });
            await look.EvaluateAsync("document.querySelectorAll('main details').forEach(d => d.open = true)");
            Assert.True(await look.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), $"Settings runs off the side at {width}");
            await look.SetViewportSizeAsync(width, await look.EvaluateAsync<int>("(() => { const m = document.querySelector('main'); return m.scrollHeight + innerHeight - m.clientHeight; })()"));
            await look.ScreenshotAsync(new() { Path = Path.Combine(folder, $"settings-{width}-{scheme}.png"), FullPage = true });
            await look.SetViewportSizeAsync(width, 900);
            await look.GotoAsync(page.Url);
            await look.ScreenshotAsync(new() { Path = Path.Combine(folder, $"map-steps-{width}-{scheme}.png"), FullPage = true });
        }
    }

    [Fact]
    public async Task Undo_puts_it_back()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit");
        await page.Locator("a.b").ClickAsync();
        await Expect(page.Locator(".hold")).ToBeAttachedAsync();
        // Two in a row, without waiting for the first to be heard.
        await phone.DragAsync(await phone.AtAsync(300, 300), await phone.AtAsync(500, 300));
        await phone.DragAsync(await phone.AtAsync(500, 300), await phone.AtAsync(500, 500));
        await phone.HasAsync("Box 1", "500 500 0 300 200");
        var undo = page.Locator("#undo");
        await undo.ClickAsync();
        await phone.HasAsync("Box 1", "500 300 0 300 200");
        await Expect(page.GetByLabel("From the top, m")).ToHaveValueAsync("3.00");
        await undo.ClickAsync();
        await phone.HasAsync("Box 1", "300 300 0 300 200");
        // And the bed itself, which was drawn a moment ago by whoever set this up: not theirs to undo.
        await Expect(undo).ToHaveCountAsync(0);

        // Pressed before the arrows' change is sent, it's only that which goes.
        await Button(page, "Right 5 cm").ClickAsync();
        await Button(page, "Right 5 cm").ClickAsync();
        await phone.HasAsync("Box 1", "310 300 0 300 200");
        await undo.ClickAsync();
        await phone.HasAsync("Box 1", "300 300 0 300 200");
        Assert.Empty(phone.Problems);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("back")]
    [InlineData("reload")]
    public async Task What_the_arrows_did_is_sent_when_the_page_is_left(string how)
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden");
        // As on a phone that has been here before: then a page being left can't send anything by itself.
        await phone.WorkerAsync();
        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true }).ClickAsync();
        await page.Locator("a.b").ClickAsync();
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 1");
        await phone.StillAsync();
        await Button(page, "Right 5 cm").ClickAsync();
        // Straight away: a change waits 600 ms for the next press.
        if (how == "closed") await page.GotoAsync("about:blank");
        else if (how == "back") await page.EvaluateAsync("history.back()");
        else await page.ReloadAsync();
        await phone.HasAsync("Box 1", "305 300 0 300 200");
    }

    /// <summary>The bell and search swap the page in, which no page being left is told of.</summary>
    [Theory]
    [InlineData("/search")]
    [InlineData("/attention")]
    public async Task What_the_arrows_did_is_sent_before_a_link_at_the_top_is_followed(string to)
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit");
        await page.Locator("a.b").ClickAsync();
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 1");
        await phone.StillAsync();
        await Button(page, "Right 5 cm").ClickAsync();
        await page.Locator($"header a[href='{to}']").ClickAsync();
        await page.WaitForURLAsync("**" + to);
        await phone.HasAsync("Box 1", "305 300 0 300 200");
        Assert.Empty(phone.Problems);
    }

    /// <summary>A phone stops what a hidden page was sending, so nothing the page itself sends then gets anywhere here.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_move_just_before_the_app_is_put_away_is_sent_or_said_to_be_lost(bool lost)
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden");
        await phone.WorkerAsync();
        await phone.GoAsync("garden/edit");
        await page.Locator("a.b").ClickAsync();
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 1");
        await phone.StillAsync();
        await page.EvaluateAsync("window.seen = on => { Object.defineProperty(document, 'hidden', { value: !on, configurable: true }); document.dispatchEvent(new Event('visibilitychange')); }");
        if (lost)
        {
            var bed = (await phone.Api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["beds"]![0]!;
            await AddAsync(phone.Api, $"beds/{bed["id"]}:place", new { placement = new { xCm = 600, yCm = 500 } });
        }

        await page.RouteAsync("**/potager/garden/edit*", route => route.Request.Method == "POST" ? route.AbortAsync() : route.ContinueAsync());
        await Button(page, "Right 5 cm").ClickAsync();
        await page.EvaluateAsync("window.seen(false)");
        await Task.Delay(1000, Ct);
        Assert.Equal(lost ? "600 500 0 300 200" : "305 300 0 300 200", await phone.WhereAsync("Box 1"));
        await page.UnrouteAllAsync();
        await page.EvaluateAsync("window.seen(true)");
        if (lost) await Expect(page.GetByText("Your last move wasn't saved.")).ToBeVisibleAsync();
        await Expect(page.GetByLabel("From the left, m")).ToHaveValueAsync(lost ? "6.00" : "3.05");
        // And it goes on from there.
        await Button(page, "Right 5 cm").ClickAsync();
        await phone.HasAsync("Box 1", lost ? "605 500 0 300 200" : "310 300 0 300 200");
    }

    [Fact]
    public async Task What_is_sent_on_leaving_never_goes_over_someone_elses_move()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden");
        // As on a phone that has been here before: then a page being left can't send anything by itself.
        await phone.WorkerAsync();
        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true }).ClickAsync();
        await page.Locator("a.b").ClickAsync();
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 1");
        // The first one gets no answer.
        var (held, sent) = (new TaskCompletionSource(), new TaskCompletionSource<string>());
        await page.RouteAsync("**/potager/garden/edit*", async route =>
        {
            if (route.Request.Method != "POST" || held.Task.IsCompleted) await route.ContinueAsync();
            else held.SetResult();
        });
        await page.EvaluateAsync("(() => { const post = ServiceWorker.prototype.postMessage; ServiceWorker.prototype.postMessage = function (m, ...more) { if (m.move) console.info('move ' + JSON.stringify(m.move)); return post.call(this, m, ...more); }; })()");
        page.Console += (_, m) => { if (m.Text.StartsWith("move ", StringComparison.Ordinal)) sent.TrySetResult(m.Text); };
        await Button(page, "Right 5 cm").ClickAsync();
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var bed = (await phone.Api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["beds"]![0]!;
        await AddAsync(phone.Api, $"beds/{bed["id"]}:place", new { placement = new { xCm = 600, yCm = 500 } });
        await Button(page, "Right 5 cm").ClickAsync();
        await page.EvaluateAsync("history.back()");
        Assert.Contains((string)bed["revision"]!, await sent.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct), StringComparison.Ordinal);
        await Task.Delay(1000, Ct);
        Assert.Equal("600 500 0 300 200", await phone.WhereAsync("Box 1"));
        await Expect(page.GetByText("Your last move wasn't saved.")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_page_that_goes_under_a_finger_doesnt_hold_the_next_map()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit?bed=" + (string)(await phone.Api.GetFromJsonAsync<JsonNode>("/potager/v1/garden", Ct))!["beds"]![0]!["id"]!);
        var (touch, from) = (await page.Context.NewCDPSessionAsync(page), await phone.AtAsync(300, 300));
        await touch.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = "touchStart", ["touchPoints"] = new[] { new { x = from.X, y = from.Y } } });
        // The other page comes while it's down, and the finger's lifting is never heard.
        await page.EvaluateAsync("addEventListener('pointerup', event => event.stopImmediatePropagation(), { capture: true, once: true }); document.querySelector('main a[href=\"/potager/garden\"]').click()");
        await Expect(page.Locator("[data-map=view]")).ToBeVisibleAsync();
        for (var up = 20; up <= 200; up += 20) await touch.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = "touchMove", ["touchPoints"] = new[] { new { x = from.X, y = from.Y - up } } });
        await touch.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = "touchEnd", ["touchPoints"] = Array.Empty<object>() });
        // Playwright scrolls about for a button that the change of page is still drawn over.
        await phone.StillAsync();
        Assert.Equal(0, await page.EvaluateAsync<double>("document.getElementById('main').scrollTop"));
        await page.Locator("[data-zoom=in]").ClickAsync();
        await page.Locator("[data-zoom=in]").ClickAsync();
        var (box, to) = ((await page.Locator(".map .frame").BoundingBoxAsync())!, await page.Locator(".map svg").First.GetAttributeAsync("viewBox"));
        // One finger moves it; were the last one still counted, this would be a pinch.
        await phone.DragAsync((box.X + 150, box.Y + 150), (box.X + 90, box.Y + 100));
        var now = await page.Locator(".map svg").First.GetAttributeAsync("viewBox");
        Assert.NotEqual(to, now);
        Assert.Equal(to!.Split(' ')[2], now!.Split(' ')[2]);
        await phone.HasAsync("Box 1", "300 300 0 300 200");
    }

    [Fact]
    public async Task A_tap_on_the_map_goes_without_loading_the_page_again()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit");
        await page.EvaluateAsync("window.still = true");
        await page.Locator("a.b").ClickAsync();
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 1");
        Assert.True(await page.EvaluateAsync<bool>("window.still === true"));
    }

    /// <summary>Whether all of it can be seen, with nothing over it.</summary>
    /// <summary>One a redraw has just replaced is nowhere: the new one is looked at.</summary>
    private static async Task<bool> InReachAsync(ILocator what)
    {
        bool? reached = null;
        for (var tries = 0; reached is null && tries < 20; tries++)
            reached = await what.EvaluateAsync<bool?>("e => { if (!e.isConnected) return null; const r = e.getBoundingClientRect(), hit = document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2); return r.top >= 0 && r.bottom <= innerHeight && (hit === e || e.contains(hit)); }");
        return reached == true;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_box_is_turned_before_its_saved(bool script)
    {
        await using var phone = await StartAsync(script);
        var page = phone.Page;
        await phone.GoAsync("garden/edit?add=box");
        await Button(page, "WaterUps Oasis 1680").TapAsync();
        await Expect(page.GetByLabel("How much water it holds, litres")).ToHaveValueAsync("140");
        await phone.PictureAsync("picked" + script);
        // Under the map, before anything that's scrolled to.
        foreach (var name in new[] { "Turn 15° anticlockwise", "Turn 90°", "Turn 15° clockwise", "Put it on the map" }) Assert.True(await InReachAsync(Button(page, name)), name);
        await Button(page, "Turn 90°").TapAsync();
        await Expect(page.Locator("[data-turned]")).ToHaveTextAsync("Turned 90°.");
        await Button(page, "Turn 15° clockwise").TapAsync();
        await Expect(page.Locator("[data-turned]")).ToHaveTextAsync("Turned 105°.");
        await page.GetByLabel("It has a float that shows its level").CheckAsync();
        await page.GetByLabel("Name").FillAsync("");
        await Button(page, "Put it on the map").TapAsync();
        await Expect(page.Locator(".sheet [role=alert]")).ToHaveTextAsync("Give it a name.");
        await Expect(page.Locator("[data-turned]")).ToHaveTextAsync("Turned 105°.");
        await Expect(page.GetByLabel("It has a float that shows its level")).ToBeCheckedAsync();
        await page.GetByLabel("Name").FillAsync("Long box");
        await Button(page, "Put it on the map").TapAsync();
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Long box");
        Assert.EndsWith(" 105 167 87", await phone.WhereAsync("Long box"), StringComparison.Ordinal);
        foreach (var name in new[] { "Turn 90°", "Add 1 more like Long box" }) Assert.True(await InReachAsync(Button(page, name)), name);
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task A_new_box_has_the_handles_a_placed_one_has_and_is_saved_where_its_shown()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit?add=bed");
        await Expect(page.Locator("[data-grip=turn]")).ToBeHiddenAsync();
        await page.GetByLabel("Wide, m").FillAsync("2");
        await page.GetByLabel("Long, m").FillAsync("1");
        // Clear of the box that's there, where it will be: not on it, to jump when it's saved.
        async Task<(int X, int Y)> SaysAsync() => ((int)Math.Round(double.Parse(await page.Locator("input[name='New.X']").InputValueAsync(), System.Globalization.CultureInfo.InvariantCulture) * 100), (int)Math.Round(double.Parse(await page.Locator("input[name='New.Y']").InputValueAsync(), System.Globalization.CultureInfo.InvariantCulture) * 100));
        var (x, y) = await SaysAsync();
        Assert.True(Math.Abs(x - 300) >= 250 || Math.Abs(y - 300) >= 150, $"{x} {y}");
        var (middle, shown) = (await phone.AtAsync(x, y), (await page.Locator(".ghost .shape").BoundingBoxAsync())!);
        Assert.InRange(shown.X + shown.Width / 2, middle.X - 2, middle.X + 2);
        // A quarter turn by its handle, then somewhere else by itself.
        await phone.DragAsync(await phone.GripAsync("turn"), await phone.AtAsync(x + 250, y));
        await Expect(page.Locator("[data-turned]")).ToHaveTextAsync("Turned 90°.");
        await phone.DragAsync(await phone.AtAsync(x, y), await phone.AtAsync(700, 500));
        (x, y) = await SaysAsync();
        Assert.True(x is > 680 and < 720 && y is > 480 and < 520, $"{x} {y}");
        await page.GetByLabel("Name").FillAsync("Back bed");
        await Button(page, "Put it on the map").TapAsync();
        await phone.HasAsync("Back bed", $"{x} {y} 90 200 100");
        // Its handles are there, to go on with.
        await phone.GripAsync("turn");
        await phone.GripAsync("size");
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task Theres_nothing_to_turn_on_a_round_one()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit?add=pot");
        await page.GetByLabel("Across, m").FillAsync("0.6");
        await Expect(page.Locator("[data-grip=size]")).ToBeVisibleAsync();
        await Expect(page.Locator("[data-grip=turn]")).ToBeHiddenAsync();
        await Expect(Button(page, "Turn 90°")).ToBeHiddenAsync();
        await phone.GoAsync("garden/edit?add=bed");
        await page.GetByLabel("Wide, m").FillAsync("2");
        await page.GetByLabel("Long, m").FillAsync("1");
        await Button(page, "Turn 90°").TapAsync();
        await page.GetByRole(AriaRole.Radio, new() { Name = "Round", Exact = true }).CheckAsync();
        await Expect(page.Locator("[data-grip=turn]")).ToBeHiddenAsync();
        await Expect(Button(page, "Turn 90°")).ToBeHiddenAsync();
        await page.GetByLabel("Name").FillAsync("Ring");
        await Button(page, "Put it on the map").TapAsync();
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Ring");
        Assert.EndsWith(" 0 200 200", await phone.WhereAsync("Ring"), StringComparison.Ordinal);
        await Expect(page.Locator("[data-grip=turn]")).ToBeHiddenAsync();
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task A_new_bed_is_drawn_with_a_finger()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit?add=bed");
        await phone.DragAsync(await phone.AtAsync(500, 450), await phone.AtAsync(801, 649));
        await Expect(page.GetByLabel("Wide, m")).ToHaveValueAsync("3.00");
        await Expect(page.GetByLabel("Long, m")).ToHaveValueAsync("2.00");
        await page.GetByLabel("Name").FillAsync("Back bed");
        await Button(page, "Put it on the map").ClickAsync();
        await phone.HasAsync("Back bed", "650 550 0 300 200");
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task One_whose_size_is_known_is_moved_and_never_drawn_again()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit?add=bed");
        await page.GetByLabel("Wide, m").FillAsync("1.67");
        await page.GetByLabel("Long, m").FillAsync("0.87");
        // Its outline is somewhere clear until it's put somewhere, and any drag takes it along.
        await phone.DragAsync(await phone.AtAsync(100, 600), await phone.AtAsync(100, 550));
        var (x0, y0) = (float.Parse(await page.Locator("input[name='New.X']").InputValueAsync(), System.Globalization.CultureInfo.InvariantCulture) * 100, float.Parse(await page.Locator("input[name='New.Y']").InputValueAsync(), System.Globalization.CultureInfo.InvariantCulture) * 100);
        await phone.DragAsync(await phone.AtAsync(x0, y0), await phone.AtAsync(601, 549));
        await Expect(page.Locator("input[name='New.X']")).ToHaveValueAsync("6.00");
        await Expect(page.Locator("input[name='New.Y']")).ToHaveValueAsync("5.50");
        // Two fingers look closer, and leave it where it was.
        var touch = await page.Context.NewCDPSessionAsync(page);
        Task SendAsync(string type, params object[] points) => touch.SendAsync("Input.dispatchTouchEvent", new() { ["type"] = type, ["touchPoints"] = points });
        var (x, y) = await phone.AtAsync(450, 350);
        await SendAsync("touchStart", new { x, y, id = 0 });
        await SendAsync("touchMove", new { x = x + 12, y, id = 0 });
        await SendAsync("touchStart", new { x = x + 12, y, id = 0 }, new { x = x + 60, y, id = 1 });
        await SendAsync("touchMove", new { x = x - 10, y, id = 0 }, new { x = x + 90, y, id = 1 });
        await SendAsync("touchEnd");
        await Expect(page.Locator("input[name='New.X']")).ToHaveValueAsync("6.00");
        // A tap puts it there, on another bed or not, and opens nothing.
        var on = await phone.AtAsync(400, 380);
        await page.Touchscreen.TapAsync((float)on.X, (float)on.Y);
        await Expect(page.Locator("input[name='New.X']")).ToHaveValueAsync("4.00");
        await Expect(page.GetByLabel("Wide, m")).ToHaveValueAsync("1.67");
        await page.GetByLabel("Name").FillAsync("Back bed");
        await Button(page, "Put it on the map").ClickAsync();
        await phone.HasAsync("Back bed", "400 380 0 167 87");
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task Dragging_scrolls_the_page_until_the_map_is_looked_at_closer()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        for (var i = 0; i < 6; i++) await AddAsync(phone.Api, "beds", new { name = "Pot " + i, kind = "BED_KIND_POT" });
        await phone.GoAsync("garden");
        var frame = (await page.Locator(".map .frame").BoundingBoxAsync())!;
        Assert.True(frame.Height <= 844 * 0.6 + 1, $"{frame.Height}");
        // All of it's there to see: nothing to pan, so it's the page that goes.
        await phone.DragAsync((195, frame.Y + frame.Height / 2.0), (195, frame.Y + frame.Height / 2.0 - 120));
        Assert.True(await page.EvaluateAsync<int>("document.querySelector('main').scrollTop") > 0);
        // It runs on a little by itself.
        await Task.Delay(1000, Ct);
        await page.EvaluateAsync("document.querySelector('main').scrollTo(0, 0)");
        await page.Locator("[data-zoom=in]").ClickAsync();
        await page.Locator("[data-zoom=in]").ClickAsync();
        var (centre, box) = ((X: frame.X + frame.Width / 2.0, Y: frame.Y + frame.Height / 2.0), await page.Locator(".map svg").First.GetAttributeAsync("viewBox"));
        await phone.DragAsync(centre, (centre.X - 60, centre.Y - 100));
        Assert.Equal(0, await page.EvaluateAsync<int>("document.querySelector('main').scrollTop"));
        Assert.NotEqual(box, await page.Locator(".map svg").First.GetAttributeAsync("viewBox"));
        Assert.EndsWith("/potager/garden", new Uri(page.Url).AbsolutePath, StringComparison.Ordinal);
        // Beside it, the page scrolls as ever.
        await phone.DragAsync((195, frame.Y + frame.Height + 60), (195, frame.Y + frame.Height - 200), onMap: false);
        Assert.True(await page.EvaluateAsync<int>("document.querySelector('main').scrollTop") > 0);
        await phone.HasAsync("Box 1", "300 300 0 300 200");
        await Task.Delay(1000, Ct);

        // Dragged out of sight, it's there again when all of it is; and a tap on a bed's name goes to its page.
        await page.EvaluateAsync("document.querySelector('main').scrollTo(0, 0)");
        await page.Locator("[data-zoom=out]").ClickAsync();
        await page.Locator("[data-zoom=out]").ClickAsync();
        await page.Locator(".map .its .name").TapAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Box 1");
    }

    private static async Task<(string Bed, string Basil)> PlantedAsync(Phone phone)
    {
        var bed = (string)(await phone.Api.GetFromJsonAsync<JsonNode>("/potager/v1/beds", Ct))!["beds"]![0]!["id"]!;
        var basil = (string)(await phone.Api.GetFromJsonAsync<JsonNode>("/potager/v1/plants", Ct))!["plants"]!.AsArray().First(p => (string)p!["name"]! == "Basil")!["id"]!;
        // The left half.
        return (bed, (string)(await AddAsync(phone.Api, "plantings", new { plantId = basil, bedId = bed, patch = new { xCm = 0, yCm = 0, widthCm = 150, lengthCm = 200 } }))["id"]!);
    }

    private static async Task TapAsync(Phone phone, double x, double y)
    {
        var (across, down) = await phone.AtAsync(x, y);
        await phone.Page.Touchscreen.TapAsync((float)across, (float)down);
    }

    [Fact]
    public async Task Tapping_bare_ground_offers_what_to_plant_there()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        var (bed, _) = await PlantedAsync(phone);
        await phone.GoAsync("garden");
        // The bed goes from 150 to 450 across; the right half is bare.
        await TapAsync(phone, 400, 350);
        await Expect(page.Locator("h1")).ToHaveTextAsync("Plant something");
        await Expect(page.GetByLabel("Where")).ToHaveValueAsync(bed + ":150:0:150:200");
        // To the point on the screen, which is some centimetres.
        var spot = System.Text.RegularExpressions.Regex.Match(new Uri(page.Url).Query, $"^\\?bed={bed}&x=(\\d+)&y=(\\d+)$");
        Assert.InRange(int.Parse(spot.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 246, 254);
        Assert.InRange(int.Parse(spot.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), 146, 154);
        await page.GetByLabel("What").SelectOptionAsync(new SelectOptionValue { Label = await page.Locator("#plant option[data-name=Beans]").First.TextContentAsync() });
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator(".map .plot")).ToHaveCountAsync(2);
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task Tapping_a_planting_opens_it()
    {
        await using var phone = await StartAsync();
        var (_, basil) = await PlantedAsync(phone);
        await phone.GoAsync("garden");
        await TapAsync(phone, 190, 370);
        await Expect(phone.Page.Locator("h1")).ToHaveTextAsync("Basil");
        Assert.EndsWith("/potager/plantings/" + basil, phone.Page.Url, StringComparison.Ordinal);
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task The_garden_on_another_day_is_only_looked_at()
    {
        await using var phone = await StartAsync();
        await PlantedAsync(phone);
        var page = phone.Page;
        await phone.GoAsync("garden");
        var before = page.Locator("section", new() { HasText = "Another day" }).Locator("a").Nth(3);
        await before.ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("The garden on 15 ");
        await Expect(page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true })).ToHaveCountAsync(0);
        await Expect(page.Locator("a.bare, a.plot")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "Back to today" }).ClickAsync();
        await Expect(page.Locator("a.plot")).Not.ToHaveCountAsync(0);
        Assert.Empty(phone.Problems);
    }

    [Fact]
    public async Task The_map_is_worked_by_keyboard()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden/edit");
        await page.Locator("a.b").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".sheet h2")).ToHaveTextAsync("Box 1");
        for (var i = 0; i < 3; i++) await page.Keyboard.PressAsync("ArrowRight");
        await page.Keyboard.PressAsync("Shift+ArrowDown");
        await phone.HasAsync("Box 1", "315 400 0 300 200");
        // In a box, an arrow is the box's.
        await page.GetByLabel("Wide, m").FocusAsync();
        await page.Keyboard.PressAsync("ArrowLeft");
        await page.GetByLabel("Wide, m").FillAsync("2.5");
        await page.Keyboard.PressAsync("Enter");
        await phone.HasAsync("Box 1", "315 400 0 250 200");
    }

    [Fact]
    public async Task Editing_is_greyed_without_a_connection()
    {
        await using var phone = await StartAsync();
        var page = phone.Page;
        await phone.GoAsync("garden");
        var edit = page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true });
        await page.Context.SetOfflineAsync(true);
        await page.EvaluateAsync("window.dispatchEvent(new Event('offline'))");
        await Expect(edit).ToHaveAttributeAsync("aria-disabled", "true");
        await Expect(page.Locator(".why")).ToHaveTextAsync("Changing the garden needs a connection.");
        await Expect(page.Locator(".map")).ToBeVisibleAsync();
        await page.Context.SetOfflineAsync(false);
        await page.EvaluateAsync("window.dispatchEvent(new Event('online'))");
        await Expect(page.Locator(".why")).ToHaveCountAsync(0);
    }
}
