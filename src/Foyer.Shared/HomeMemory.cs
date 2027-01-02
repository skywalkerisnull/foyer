using System.Buffers;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Protobuf;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foyer;

/// <summary>One kind of thing that's remembered of homes, declared once by whoever reads it.</summary>
/// <param name="What">What it is, under its part's name, such as <c>mise.week</c>. Never with somebody's words in it.</param>
/// <param name="For">How long it's remembered at most. It may be forgotten sooner at any time.</param>
/// <param name="Weighs">About how many bytes one takes in memory.</param>
public sealed record Remembered<T>(string What, TimeSpan For, Func<T, long> Weighs) where T : class
{
    /// <summary>
    /// Whether every container of this release may have it, from Valkey where there is one. It's then written out, so it's a plain record or a message. Nothing tells a container that what it finds there is out of date, so the
    /// key has to say what it was worked out from. Never for what decides who may do what, or for a secret.
    /// </summary>
    public bool Shared { get; init; }
}

/// <summary>
/// What Foyer remembers of homes (ADR-0028, section 7): a thin layer over <see cref="HybridCache"/> that says whose each thing is. Every key begins with the home that's being asked for and every entry has the home's tag, so no
/// part can read another home's, and without a home it fails. All homes together have one limit in each container.
/// </summary>
/// <remarks>
/// For what can be read or worked out again, and for nothing else. What's under way, open or counted isn't remembered, it's going on: that has the home in its own key. Nobody gets to the cache but by this: it's made
/// here and isn't among the services.
/// </remarks>
public sealed class HomeMemory : IDisposable
{
    private readonly Func<long> most;
    private readonly OneAtATime turns = new();
    private readonly string release;
    private readonly MemoryCacheOptions room;
    private readonly MemoryCache here;
    private readonly ServiceProvider own, withOthers;
    private readonly HybridCache cache, shared;

    /// <param name="most">How many bytes this container's memory holds of all homes together. Asked each time something is kept.</param>
    /// <param name="behind">What every container has behind its own memory, if there is such a thing.</param>
    /// <param name="release">Which release of Foyer this is. What's shared is kept by it, so that none reads what another wrote, or worked out differently.</param>
    public HomeMemory(Func<long> most, IDistributedCache? behind = null, string release = "", Func<ILoggerFactory>? logs = null)
    {
        ArgumentNullException.ThrowIfNull(most);
        (this.most, this.release) = (most, release);
        // At first nothing is asked for: the settings are remembered here too. It never makes room by itself faster than what's put in asks for.
        room = new() { SizeLimit = long.MaxValue };
        here = new(room);
        // What stays in this container has a cache that knows of nothing behind it: the other asks there whether a home was forgotten, and waits for that.
        (own, withOthers) = (Made(null), Made(behind));
        (cache, shared) = (own.GetRequiredService<HybridCache>(), withOthers.GetRequiredService<HybridCache>());

        ServiceProvider Made(IDistributedCache? with)
        {
            var services = new ServiceCollection().AddSingleton<IMemoryCache>(here).AddSingleton<ILoggerFactory>(new Late(logs ?? (() => NullLoggerFactory.Instance))).AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            if (with is not null) services.AddSingleton(with);
            services.AddHybridCache(o =>
            {
                // A forecast over thirty years is some megabytes. One over this is given and not kept.
                o.MaximumPayloadBytes = 32 << 20;
            }).AddSerializerFactory<KeptWriting>();
            return services.BuildServiceProvider();
        }
    }

    public HomeMemory(long most, IDistributedCache? behind = null, string release = "") : this(() => most, behind, release)
    {
    }

    /// <summary>Asked for when there's something to say, as how much is logged is a setting, and the settings are remembered here.</summary>
    private sealed class Late(Func<ILoggerFactory> logs) : ILoggerFactory
    {
        public ILogger CreateLogger(string name) => new One(new(() => logs().CreateLogger(name)));
        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();
        public void Dispose()
        {
        }

        private sealed class One(Lazy<ILogger> log) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => log.Value.BeginScope(state);
            public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning && log.Value.IsEnabled(level);

            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> text)
            {
                if (exception is not IAlreadySaid && IsEnabled(level)) log.Value.Log(level, id, state, exception, text);
            }
        }
    }

    /// <summary>How many things of all homes this container has just now.</summary>
    public int Count => here.Count;

    public void Dispose()
    {
        own.Dispose();
        withOthers.Dispose();
        here.Dispose();
    }

    private HybridCache Of<T>(Remembered<T> kind) where T : class => kind.Shared ? shared : cache;

    /// <summary>What's remembered, or what's now read. Of many in this container that ask at once one reads and the rest wait for that. One that gives up, or fails, ends only its own: the next in line reads.</summary>
    /// <param name="key">What else it goes by, such as which version of the records. Never with somebody's words in it.</param>
    /// <param name="read">With what the asker has of its own, such as its database context. That's why it isn't read for the others too: theirs may be gone.</param>
    public async ValueTask<T> OfAsync<T>(Remembered<T> kind, string key, Func<CancellationToken, Task<T>> read, CancellationToken ct) where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(read);
        if (Find(kind, key) is { } there) return there;
        using (await turns.WaitAsync($"{kind.What}/{key}", ct))
        {
            if (await LookAsync(kind, key) is { } meanwhile) return meanwhile;
            var thing = await read(ct);
            // It's here at once. Nobody waits for Valkey to have it.
            _ = KeepAsync(kind, key, thing).AsTask().ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return thing;
        }
    }

    /// <summary>What's remembered here or, when it's shared, by any container of this release; or null. For what may only be kept if nothing changed while it was worked out.</summary>
    public async ValueTask<T?> LookAsync<T>(Remembered<T> kind, string key) where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (!kind.Shared) return Find(kind, key);
        try
        {
            var options = Options(kind);
            return (await shared.GetOrCreateAsync(Key(kind, key), static _ => default(ValueTask<Kept<T>?>), new() { Expiration = options.Expiration, LocalCacheExpiration = options.Expiration, Flags = HybridCacheEntryFlags.DisableUnderlyingData },
                Tags(kind), CancellationToken.None))?.Thing;
        }
        catch (UnreadableException)
        {
            return null;
        }
    }

    /// <summary>What this container has of it just now, or null. It never waits and reads nothing.</summary>
    public T? Find<T>(Remembered<T> kind, string key = "") where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        var found = Of(kind).GetOrCreateAsync(Key(kind, key), static _ => default(ValueTask<Kept<T>?>), Looking, Tags(kind), CancellationToken.None);
        return found.IsCompletedSuccessfully ? found.Result?.Thing : null;
    }

    private static HybridCacheEntryOptions Looking => new() { Flags = HybridCacheEntryFlags.DisableUnderlyingData | HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCache };

    /// <summary>Puts it in place of what there was.</summary>
    public ValueTask KeepAsync<T>(Remembered<T> kind, string key, T thing) where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(thing);
        var options = Options(kind);
        return Of(kind).SetAsync(Key(kind, key), new Kept<T>(thing), new() { Expiration = options.Expiration, LocalCacheExpiration = options.LocalCacheExpiration, LocalSize = Size(kind, thing) }, Tags(kind), CancellationToken.None);
    }

    /// <summary>The same at once, for what stays in this container.</summary>
    public void Keep<T>(Remembered<T> kind, string key, T thing) where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (kind.Shared) throw new ArgumentException($"{kind.What} is shared, and that takes a while.", nameof(kind));
        var kept = KeepAsync(kind, key, thing);
        if (!kept.IsCompletedSuccessfully) kept.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>In this container, and in Valkey. What another container has of it, it has still.</summary>
    public ValueTask ForgetAsync<T>(Remembered<T> kind, string key = "") where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        return Of(kind).RemoveAsync(Key(kind, key), CancellationToken.None);
    }

    /// <summary>The same at once, for what stays in this container.</summary>
    public void Forget<T>(Remembered<T> kind, string key = "") where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (kind.Shared) throw new ArgumentException($"{kind.What} is shared, and that takes a while.", nameof(kind));
        here.Remove(Key(kind, key));
    }

    /// <summary>All there is of this home, as when its records were put back from a copy or it has gone. Each container has to be told: the cache reads once when a tag was removed, and doesn't look again.</summary>
    public async ValueTask ForgetHomeAsync()
    {
        await cache.RemoveByTagAsync(CurrentHome.Id.ToString("N"), CancellationToken.None);
        await shared.RemoveByTagAsync(CurrentHome.Id.ToString("N"), CancellationToken.None);
    }

    /// <summary>What this container alone has of every home, but for one kind. For when it may have missed that something changed. What's shared says itself what it was worked out from.</summary>
    public void ForgetOwn(string? but = null) => Forget(k => k[1] != but);

    /// <summary>One kind of thing of this home's that this container alone has, since another container says that it changed.</summary>
    public void ForgetOwnOf(string what)
    {
        var home = CurrentHome.Id.ToString("N");
        Forget(k => k[0] == home && k[1] == what);
    }

    private void Forget(Func<string[], bool> which)
    {
        // home/what/release/key
        foreach (var key in here.Keys.OfType<string>())
            if (key.Split('/', 4) is [_, _, "", _] pieces && which(pieces)) here.Remove(key);
    }

    /// <summary>Somebody who tells the other containers, once there is one.</summary>
    public event Action<Guid, string>? Changed;

    /// <summary>Tells the other containers that this home's changed, and nothing of what it is now: each reads it again. After it's saved, and only for what stays in each container.</summary>
    public void TellOthers<T>(Remembered<T> kind) where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        Changed?.Invoke(CurrentHome.Id, kind.What);
    }

    /// <summary>The homes this container has such a thing of.</summary>
    public IReadOnlyList<Guid> HomesWith<T>(Remembered<T> kind) where T : class
    {
        ArgumentNullException.ThrowIfNull(kind);
        return [.. here.Keys.OfType<string>().Select(k => k.Split('/', 4)).Where(k => k.Length == 4 && k[1] == kind.What).Select(k => Guid.ParseExact(k[0], "N")).Distinct()];
    }

    private string Key<T>(Remembered<T> kind, string key) where T : class => $"{CurrentHome.Id:N}/{kind.What}/{(kind.Shared ? "r" + release : "")}/{key}";
    private static string[] Tags<T>(Remembered<T> kind) where T : class => [CurrentHome.Id.ToString("N")];
    private static HybridCacheEntryOptions Options<T>(Remembered<T> kind) where T : class => new() { Expiration = kind.For, LocalCacheExpiration = kind.For };

    /// <summary>What a small thing is taken to weigh, with its key and all that goes round it.</summary>
    private long Size<T>(Remembered<T> kind, T thing) where T : class
    {
        if (most() is var now && room.SizeLimit != now) room.SizeLimit = now;
        return (1 << 10) + Math.Max(0, kind.Weighs(thing));
    }
}

/// <summary>A failure that was logged, in words of ours, where it happened.</summary>
public interface IAlreadySaid;

/// <summary>Says that whoever has it changes nothing in it, so that the cache gives everybody the same one and doesn't make a copy for each.</summary>
[ImmutableObject(true)]
internal sealed record Kept<T>(T Thing) where T : class;

/// <summary>What was written isn't what's read now, as when two kinds have one name.</summary>
internal sealed class UnreadableException(Exception why) : Exception("What was remembered can't be read.", why);

/// <summary>Writes what's shared: a message as itself, and a plain record as JSON.</summary>
internal sealed class KeptWriting : IHybridCacheSerializerFactory
{
    public bool TryCreateSerializer<T>([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IHybridCacheSerializer<T>? serializer)
    {
        serializer = null;
        if (!typeof(T).IsGenericType || typeof(T).GetGenericTypeDefinition() != typeof(Kept<>)) return false;
        var thing = typeof(T).GetGenericArguments()[0];
        var how = typeof(IMessage).IsAssignableFrom(thing) ? typeof(Messages<>) : typeof(Records<>);
        serializer = (IHybridCacheSerializer<T>)Activator.CreateInstance(how.MakeGenericType(thing))!;
        return true;
    }

    private sealed class Messages<T> : IHybridCacheSerializer<Kept<T>> where T : class, IMessage, new()
    {
        public Kept<T> Deserialize(ReadOnlySequence<byte> source)
        {
            try
            {
                var message = new T();
                message.MergeFrom(source);
                return new(message);
            }
            catch (InvalidProtocolBufferException e)
            {
                throw new UnreadableException(e);
            }
        }

        public void Serialize(Kept<T> value, IBufferWriter<byte> target) => value.Thing.WriteTo(target);
    }

    private static readonly JsonSerializerOptions How = new(JsonSerializerOptions.Strict) { Converters = { new MessagesInRecords() } };

    /// <summary>A message in a record is written as itself too: JSON would leave out what it can't set.</summary>
    private sealed class MessagesInRecords : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => typeof(IMessage).IsAssignableFrom(type);
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) => (JsonConverter)Activator.CreateInstance(typeof(Of<>).MakeGenericType(type))!;

        private sealed class Of<T> : JsonConverter<T> where T : IMessage, new()
        {
            public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            {
                var message = new T();
                try
                {
                    message.MergeFrom(reader.GetBytesFromBase64());
                }
                catch (InvalidProtocolBufferException e)
                {
                    throw new JsonException("A message can't be read.", e);
                }

                return message;
            }

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteBase64StringValue(value.ToByteArray());
        }
    }

    private sealed class Records<T> : IHybridCacheSerializer<Kept<T>> where T : class
    {
        public Kept<T> Deserialize(ReadOnlySequence<byte> source)
        {
            try
            {
                var reader = new Utf8JsonReader(source);
                return new(JsonSerializer.Deserialize<T>(ref reader, How) ?? throw new JsonException("There's nothing in it."));
            }
            catch (Exception e) when (e is JsonException or NotSupportedException)
            {
                throw new UnreadableException(e);
            }
        }

        public void Serialize(Kept<T> value, IBufferWriter<byte> target)
        {
            using var writer = new Utf8JsonWriter(target);
            JsonSerializer.Serialize(writer, value.Thing, How);
        }
    }
}
