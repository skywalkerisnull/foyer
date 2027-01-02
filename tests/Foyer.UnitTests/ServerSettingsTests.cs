using System.Diagnostics;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Foyer.Host.Calendar;
using Foyer.Host.Connections;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.Host.Weather;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foyer.UnitTests;

/// <summary>What only whoever runs Foyer sets: as it was until somebody says otherwise, in force at once, and never so that something stops working (ADR-0019).</summary>
public class ServerSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static TimeSpan Seconds(double n) => TimeSpan.FromSeconds(n);

    /// <summary>What was fixed in the code before any of these could be set. How often parts say they're running was 5 seconds, and 15 until one was taken to have stopped, until nobody being there was to cost less.</summary>
    [Fact]
    public void Until_somebody_says_otherwise_everything_is_as_it_was()
    {
        Assert.Equal(
        [
            "part_answer 1000", "part_connect 2000", "parts_beat 30s", "parts_silence 75s", "rate_home 0", "requests_at_once 0", "question_longest 0", "models_a_day 0", "fetches_a_day 0", "parts_kept 1000", "parts_make_do 30s", "memory_most 128 MB", "settings_look 2s", "unused_look 30s", "log_level Information", "signed_in_idle 30", "signed_in_most 180",
            "calendar_refresh 15m", "calendar_late 40m", "web_calendar_refresh 60m", "web_calendar_late 210m", "calendar_wait 4s", "web_calendars_each 10", "web_calendar_size 5 MB", "web_calendar_events 4200",
            "weather_refresh 240m", "house_weather_refresh 60m", "weather_kept 40",
            "house_wait 8s", "house_size 1 MB", "house_list_size 16 MB", "web_calendar_wait 15s", "weather_wait 10s", "weather_size 1 MB", "microsoft_wait 15s", "microsoft_size 8 MB", "push_wait 15s", "files_wait 20s",
            "lumen_quiet 90s", "lumen_answer 5m", "model_answer 3m", "models_listed 1m", "lumen_names_wait 10s", "model_letters 100000", "model_tokens 16000", "lumen_history 20", "lumen_history_letters 30000",
            "lumen_found 24000", "lumen_tools 100", "lumen_at_once 8", "lumen_drafts 10", "lumen_question 2000",
            "ask_lasts 60m", "yes_lasts 15m", "asks_waiting 10", "noes_until_pause 3", "no_lasts 60m", "between_asks 5m",
            "fetch_ahead 2s", "fetched_fresh 30s", "new_build_look 5m", "offline_form 8s", "offline_send 20s", "offline_again 15s", "offline_save 5m", "saved_page_after 5s",
            "form_too_big 200 MB", "search_longest 100", "devices_each 20",
            "push_life 60m", "notices_sent_kept 30", "files_kept 30", "heard_back 1440m", "sent_changes_kept 60", "assistant_acts_kept 90",
        ], ServerSettings.All.Select(s => s.Id["home.".Length..] + " " + s switch
        {
            Setting<TimeSpan> t => t.Of(t.Usual) is var time && time.TotalSeconds % 60 == 0 ? $"{time.TotalMinutes}m" : $"{t.Of(t.Usual).TotalSeconds}s",
            Setting<int> { Kind: SettingKind.Size } n => $"{n.Of(n.Usual) / (double)(1 << 20)} MB",
            _ => s.Usual,
        }));
        Assert.All(ServerSettings.All, s => Assert.Equal((SettingLevel.Platform, SettingLevel.Platform), (s.Highest, s.Lowest)));
    }

    [Fact]
    [Setting("home.parts_silence")]
    public void A_part_that_misses_one_beat_hasnt_stopped()
    {
        Assert.Equal(Seconds(75), PartSettings.SilenceOf(new Chosen()));
        Assert.Equal(Seconds(6), PartSettings.SilenceOf(new Chosen().With(PartSettings.Silence, Seconds(6)).With(PartSettings.Beat, Seconds(2))));
        // Silent for less than twice a beat would have every part come and go.
        Assert.Equal(Seconds(60), PartSettings.SilenceOf(new Chosen().With(PartSettings.Silence, Seconds(5)).With(PartSettings.Beat, Seconds(30))));
    }

    /// <summary>The time, when a test says so.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    /// <summary>Second by second: a part's container and the front, each hearing of a change up to a minute after it's made, which is the longest it may be with nobody there.</summary>
    [Theory]
    [InlineData(30, 5, 0, 10)] [InlineData(30, 5, 10, 0)] [InlineData(30, 2, 10, 10)] [InlineData(30, 5, 0, 60)] [InlineData(30, 2, 60, 0)] // more often
    [InlineData(5, 30, 0, 10)] [InlineData(5, 30, 10, 0)] [InlineData(2, 30, 0, 10)] [InlineData(5, 30, 0, 60)] [InlineData(2, 30, 60, 0)] // less often
    [Setting("home.parts_beat")]
    public void A_part_thats_running_is_never_taken_to_have_stopped_while_how_often_it_says_so_changes(int from, int to, int partHears, int frontHears)
    {
        for (var changed = 60; changed < 90; changed++)
        {
            Chosen Every(int beat) => new Chosen().With(PartSettings.Beat, Seconds(beat)).With(PartSettings.Silence, Seconds(5));
            var (clock, part, front) = (new Clock(), Every(from), Every(from));
            var (beats, silence, said, times) = (new Beats(part, clock), new Settles(clock, longerIsSafe: true), clock.Now, new List<int>());
            for (var second = 0; second < 400; second++, clock.Now += Seconds(1))
            {
                if (second == changed + partHears) part.With(PartSettings.Beat, Seconds(to));
                if (second == changed + frontHears) front.With(PartSettings.Beat, Seconds(to));
                if (beats.IsDue())
                {
                    said = clock.Now;
                    times.Add(second);
                }

                Assert.True(clock.Now - said <= silence.Now(PartSettings.SilenceOf(front)), $"Changed at {changed}, it was refused at {second}");
            }

            // What was said is in force in the end, and more often is from when it's heard.
            Assert.Equal(to, times[^1] - times[^2]);
            Assert.Equal(PartSettings.SilenceOf(front), silence.Now(PartSettings.SilenceOf(front)));
            if (to < from) Assert.InRange(times.First(t => t >= changed + partHears), changed + partHears, changed + partHears + to);
        }
    }

    /// <summary>A part is taken to be stopped until it has said that it's running, so one whose first word is lost doesn't keep it to itself until the next is due.</summary>
    [Fact]
    public void One_that_couldnt_say_its_running_tries_again_soon()
    {
        var clock = new Clock();
        var beats = new Beats(new Chosen(), clock);
        List<int> said = [];
        for (var second = 0; second < 100; second++, clock.Now += Seconds(1))
        {
            if (!beats.IsDue()) continue;
            said.Add(second);
            if (said.Count < 3) beats.Missed();
        }

        Assert.Equal([0, 5, 10, 40, 70], said);
    }

    [Fact]
    public void What_deletes_says_so_before_its_saved()
    {
        foreach (var setting in new Setting[] { ServerSettings.WeatherKept, ServerSettings.ActsKept, ServerSettings.HeardBack }) Assert.Contains("can't be undone", setting.Description, StringComparison.Ordinal);
        // What a phone sent after longer than it was remembered would be done twice.
        Assert.Equal(60, ServerSettings.SentChangesKept.Least);
        Assert.Contains("libraries", ServerSettings.LogLevel.Description, StringComparison.Ordinal);
        Assert.Contains("warnings", ServerSettings.LogLevel.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void A_time_is_never_said_in_thousandths_of_a_second()
    {
        Assert.All(ServerSettings.All, s => Assert.DoesNotContain("thousandth", s.Description + s.Measure, StringComparison.OrdinalIgnoreCase));
        Assert.All(ServerSettings.All, s => Assert.DoesNotContain("millisecond", s.Description + s.Measure, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(("0.3 seconds", "1 second", "1.5 seconds"), (SettingWords.Of(PartSettings.AnswerWait, "300"), SettingWords.Of(PartSettings.AnswerWait, "1000"), SettingWords.Of(PartSettings.AnswerWait, "1500")));
        Assert.Equal(1.5, new Chosen().With(PartSettings.AnswerWait, "1500").AnswerWithin().TotalSeconds);
    }

    [Fact]
    [Setting("home.calendar_late")]
    public void A_calendar_isnt_behind_before_its_had_two_chances()
    {
        var settings = new Chosen();
        Assert.Equal((40, 210), (ServerSettings.LateOf(settings).TotalMinutes, ServerSettings.WebLateOf(settings).TotalMinutes));
        settings.With(ServerSettings.CalendarRefresh, TimeSpan.FromHours(2)).With(ServerSettings.WebCalendarRefresh, TimeSpan.FromHours(6));
        Assert.Equal((250, 730), (ServerSettings.LateOf(settings).TotalMinutes, ServerSettings.WebLateOf(settings).TotalMinutes));
        Setting<TimeSpan> late = Assert.IsType<Setting<TimeSpan>>(ServerSettings.All.Single(s => s.Id == "home.calendar_late"));
        Assert.Equal(6, ServerSettings.LateOf(settings.With(late, TimeSpan.FromHours(6))).TotalHours);
    }

    [Fact]
    [Setting("home.fetch_ahead"), Setting("home.fetched_fresh"), Setting("home.new_build_look"), Setting("home.offline_form"), Setting("home.offline_send"), Setting("home.offline_again"), Setting("home.offline_save")]
    public void A_page_says_only_what_isnt_as_usual_and_every_script_reads_it()
    {
        var settings = new Chosen();
        Assert.Null(ServerSettings.ForScripts(settings));
        Setting<TimeSpan> Of(string id) => (Setting<TimeSpan>)ServerSettings.All.Single(s => s.Id == id);
        settings.With(Of("home.offline_form"), Seconds(12)).With(Of("home.new_build_look"), Seconds(60));
        Assert.Equal("""{"look":60000,"form":12000}""", ServerSettings.ForScripts(settings));

        var scripts = string.Concat(new[] { "foyer.js", "offline.js" }.Select(f => File.ReadAllText(Path.Combine(Root(), "src/Foyer.Host/assets/js", f))));
        foreach (var (name, id) in new[] { ("ahead", "fetch_ahead"), ("fresh", "fetched_fresh"), ("look", "new_build_look"), ("form", "offline_form"), ("send", "offline_send"), ("again", "offline_again"), ("save", "offline_save") })
        {
            var usual = Of("home." + id);
            Assert.StartsWith($$"""{"{{name}}":""", ServerSettings.ForScripts(new Chosen().With(usual, Seconds(usual.Least))));
            // What they do when they aren't told is what's usual.
            var there = Regex.Matches(scripts, $@"\bwaits\.{name} \?\? (\d+)");
            Assert.NotEmpty(there);
            Assert.All(there, t => Assert.Equal(usual.Of(usual.Usual).TotalMilliseconds, double.Parse(t.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "Foyer.slnx"))) at = at.Parent!;
        return at.FullName;
    }

    private static Microsoft.AspNetCore.Builder.WebApplication App(params string[] with) =>
        Host.FoyerApp.Create(["--environment=Testing", "--Auth:Authority=http://localhost:1/foyer", "--ConnectionStrings:foyer=Host=unused", "--Logging:LogLevel:Default=None", .. with], [new Alpha()]);

    /// <summary>Everything somebody has said on the page of whoever runs Foyer, as it is once this container has taken it up.</summary>
    private static void Say(SettingsReader reader, params (string Id, string Value)[] said) =>
        reader.TakeUp(new([.. said.Select(s => new KeptSetting(s.Id, From.Platform, null, "", new(s.Value)))], new Dictionary<string, Guid>()));

    [Fact]
    [Setting("home.house_wait"), Setting("home.house_size"), Setting("home.web_calendar_wait"), Setting("home.weather_wait"), Setting("home.weather_size"), Setting("home.microsoft_wait"), Setting("home.microsoft_size"), Setting("home.push_wait")]
    public async Task How_long_and_how_much_is_taken_from_outside_is_what_was_said_last()
    {
        await using var app = App();
        (double, long) Of(string client)
        {
            using var http = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient(client);
            return (http.Timeout.TotalSeconds, http.MaxResponseContentBufferSize >> 20);
        }

        Assert.Equal((8, 1), Of(HomeAssistantLink.Client));
        Assert.Equal((15, 5), Of(WebCalendars.Client));
        Assert.Equal((10, 1), Of(OpenMeteo.Client));
        Assert.Equal((15, 8), Of(Microsoft365Link.Client));
        Assert.Equal(15, Of("IPushTransport").Item1);
        var reader = app.Services.GetRequiredService<SettingsReader>();
        static string Time(int s) => $"{s}";
        static string Size(int mb) => $"{mb << 20}";
        Say(reader, ("home.house_wait", Time(21)), ("home.house_size", Size(2)), ("home.web_calendar_wait", Time(22)), ("home.web_calendar_size", Size(6)), ("home.weather_wait", Time(23)), ("home.weather_size", Size(3)),
            ("home.microsoft_wait", Time(24)), ("home.microsoft_size", Size(9)), ("home.push_wait", Time(25)));
        Assert.Equal((21, 2), Of(HomeAssistantLink.Client));
        Assert.Equal((22, 6), Of(WebCalendars.Client));
        Assert.Equal((23, 3), Of(OpenMeteo.Client));
        Assert.Equal((24, 9), Of(Microsoft365Link.Client));
        Assert.Equal(25, Of("IPushTransport").Item1);
    }

    [Fact]
    [Setting("home.memory_most")]
    public async Task How_much_is_remembered_of_homes_is_what_was_said_last()
    {
        await using var app = App();
        // The one Foyer has.
        var (reader, memory) = (app.Services.GetRequiredService<SettingsReader>(), app.Services.GetRequiredService<HomeMemory>());
        var heavy = new Remembered<string>("a.heavy", TimeSpan.FromHours(1), _ => 20 << 20);
        int Hold()
        {
            var homes = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToList();
            foreach (var home in homes) using (CurrentHome.Be(home)) memory.Keep(heavy, "", "much");
            return homes.Count(home => { using var _ = CurrentHome.Be(home); return memory.Find(heavy) is not null; });
        }

        Assert.InRange(Hold(), 1, 6);
        Say(reader, ("home.memory_most", $"{1 << 30}"));
        Assert.Equal(20, Hold());
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public List<string> All { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Add(formatter(state, exception));
        public void Dispose() { }
    }

    /// <summary>A line of each level, of Foyer's own and of a library whose level the files give.</summary>
    [Theory]
    [InlineData("Information", null, "Foyer 2, 3, 4; library 3, 4")]
    [InlineData("Information", "Warning", "Foyer 3, 4; library 3, 4")]
    [InlineData("Information", "Error", "Foyer 4; library 3, 4")]
    [InlineData("Debug", null, "Foyer 2, 3, 4; library 3, 4")]
    [InlineData("Error", "Information", "Foyer 4; library 3, 4")]
    [Setting("home.log_level")]
    public void The_log_has_less_when_thats_said_and_never_more_than_the_files_let(string files, string? said, string there)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Logging:LogLevel:Default"] = files, ["Logging:LogLevel:Library"] = "Warning" }).Build();
        var (settings, lines) = (new Chosen(), new Lines());
        var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration).AddSingleton<ISettings>(settings).AddLogging(l => l.AddConfiguration(configuration.GetSection("Logging")).AddProvider(lines));
        LogLevels.Use(services);
        using var all = services.BuildServiceProvider();
        var (ours, theirs) = (all.GetRequiredService<ILoggerFactory>().CreateLogger("Foyer.Host"), all.GetRequiredService<ILoggerFactory>().CreateLogger("Library.Thing"));
        // Said once they're in use: there's no restart.
        if (said is not null) settings.With(ServerSettings.LogLevel, said);
        string Of(ILogger log)
        {
            lines.All.Clear();
            for (var level = LogLevel.Debug; level <= LogLevel.Error; level++) log.Log(level, "{Level}", (int)level);
            return string.Join(", ", lines.All);
        }

        Assert.Equal(there, $"Foyer {Of(ours)}; library {Of(theirs)}");
    }

    /// <summary>A form of so many megabytes, and how much of it was taken.</summary>
    private sealed class Form(int megabytes) : Stream
    {
        private const int Block = 4096;
        public long Taken { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = (int)Math.Min(Math.Min(buffer.Length, Block), ((long)megabytes << 20) - Taken);
            Taken += n;
            return ValueTask.FromResult(n);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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

    [Theory, InlineData(null, 40, 40), InlineData(null, 220, 200), InlineData(30, 40, 30)]
    [Setting("home.form_too_big")]
    public async Task A_form_thats_too_big_is_read_to_its_end_or_as_far_as_was_said(int? said, int megabytes, int read)
    {
        var settings = new Chosen();
        if (said is { } most) settings.With(ServerSettings.FormTooBig, most << 20);
        var form = new Form(megabytes);
        await Pipeline.ReadAwayAsync(System.IO.Pipelines.PipeReader.Create(form), settings.Get(ServerSettings.FormTooBig), Ct);
        Assert.InRange(form.Taken, (long)read << 20, ((long)read << 20) + (1 << 16));
    }

    /// <summary>Keeps how long each wait was asked for. None ever ends.</summary>
    private sealed class Waits : TimeProvider
    {
        public List<TimeSpan> All { get; } = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (All) All.Add(dueTime);
            return new Never(this);
        }

        private sealed class Never(Waits of) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (of.All) of.All.Add(dueTime);
                return true;
            }

            public void Dispose() { }
            public ValueTask DisposeAsync() => default;
        }
    }

    [Fact]
    [Setting("home.settings_look")]
    public async Task Changed_settings_are_looked_for_as_often_as_was_said()
    {
        await using var app = App("--Home:SettingsLook=00:00:07");
        var waits = new Waits();
        using var watch = new SettingsWatch(null!, app.Services.GetRequiredService<SettingsReader>(), new Presence(new Chosen(), waits), waits, NullLogger<SettingsWatch>.Instance);
        await watch.StartAsync(Ct);
        for (var i = 0; i < 100 && waits.All.Count == 0; i++) await Task.Delay(20, Ct);
        Assert.Equal([Seconds(7)], waits.All);
        await watch.StopAsync(Ct);
    }

    /// <summary>With nobody there, what's known is used for longer. Whoever comes next has it asked for first, and so does whoever comes while it's asked.</summary>
    [Fact]
    [Setting("home.unused_look")]
    public async Task With_nobody_there_changes_are_looked_for_seldom_and_first_thing_for_whoever_comes()
    {
        var clock = new Clock();
        var presence = new Presence(new Chosen().With(ServerSettings.UnusedLook, Seconds(45)), clock);
        var (woken, answered) = (0, 0);
        var (asking, asked) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        Task Wake(CancellationToken ct)
        {
            woken++;
            asking.TrySetResult();
            return asked.Task.WaitAsync(ct);
        }

        Task Answer()
        {
            // Two are answered at once below.
            Interlocked.Increment(ref answered);
            Assert.Equal(Seconds(2), presence.Keep(Seconds(2)));
            return Task.CompletedTask;
        }

        // Started a moment ago, or in use until then.
        await presence.WhileAsync(Wake, Answer);
        clock.Now += Seconds(59);
        Assert.Equal((Seconds(2), 0, 1), (presence.Keep(Seconds(2)), woken, answered));
        clock.Now += Seconds(1);
        Assert.Equal((Seconds(45), Seconds(50)), (presence.Keep(Seconds(2)), presence.Keep(Seconds(50))));

        Task[] two = [presence.WhileAsync(Wake, Answer), presence.WhileAsync(Wake, Answer)];
        await asking.Task.WaitAsync(Ct);
        Assert.Equal((1, 1), (woken, answered));
        asked.SetResult();
        await Task.WhenAll(two);
        Assert.Equal((1, 3), (woken, answered));

        // A live connection that's open is somebody there, however long nothing is said on it.
        var open = new TaskCompletionSource();
        var connection = presence.WhileAsync(Wake, () => open.Task);
        clock.Now += Seconds(600);
        Assert.False(presence.IsAway);
        open.SetResult();
        await connection;
        Assert.False(presence.IsAway);
        clock.Now += Seconds(60);
        // A database that doesn't answer isn't a reason to say nothing.
        await presence.WhileAsync(_ => throw new InvalidOperationException(), Answer);
        Assert.Equal(4, answered);
    }

    [Fact]
    [Setting("home.part_connect")]
    public async Task A_container_that_doesnt_take_a_call_is_given_up_on()
    {
        var settings = new Chosen().With(PartSettings.ConnectWait, "500");
        var began = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => PartRoutes.InTimeAsync(settings, async ct => await Task.Delay(Timeout.Infinite, ct), Ct));
        // Two seconds usually.
        Assert.InRange(began.Elapsed.TotalSeconds, 0.4, 1.8);
        await PartRoutes.InTimeAsync(settings, _ => ValueTask.CompletedTask, Ct);
        // Whoever asked having gone is no fault of the container's.
        using var gone = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PartRoutes.InTimeAsync(settings, async ct => await Task.Delay(Timeout.Infinite, ct), gone.Token));
    }
}
