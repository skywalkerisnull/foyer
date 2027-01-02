namespace Foyer;

/// <summary>
/// Everything a container remembers of homes (ADR-0028, section 7), each thing once for each home. It has one limit for all of them together: over it, the home longest unused is forgotten first. One nobody has used for a while is
/// forgotten too. Never the one that's asking, so where there's one home nothing is.
/// </summary>
/// <remarks>
/// For what can be read or worked out again, and for nothing else: what's kept here may be gone the next time it's asked for, and is then begun anew. A turn or work that's going on is no memory. It goes by the home in its name.
/// What limits one home's share, such as how many forecasts are kept, is for whoever keeps it.
/// </remarks>
/// <param name="most">How many bytes all of it may take.</param>
/// <param name="unused">How long a home is remembered that nobody uses.</param>
public sealed class HomeMemory(TimeProvider clock, Func<long> most, Func<TimeSpan> unused)
{
    /// <summary>What a thing is taken to weigh until it says otherwise, so that many small ones count as well.</summary>
    public const long Little = 1 << 10;

    /// <summary>How often it looks for homes left alone. Only when one is used: with nobody here nothing grows, and nothing wakes.</summary>
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(1);

    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Remembered> homes = [];
    private long bytes, looked = clock.GetTimestamp();

    /// <summary>How many homes are remembered, and about how many bytes that takes.</summary>
    public (int Homes, long Bytes) Holds
    {
        get { lock (gate) return (homes.Count, bytes); }
    }

    /// <summary>The home's own of something: the one there is, or one begun now.</summary>
    /// <param name="what">What it is, under its part's name, such as <c>mise.week</c>. Never with somebody's words in it.</param>
    /// <param name="begin">Makes an empty one. Everybody waits meanwhile, so it reads nothing and works nothing out.</param>
    public T Of<T>(string what, Func<T> begin) where T : class
    {
        ArgumentNullException.ThrowIfNull(begin);
        var id = CurrentHome.Id;
        T thing;
        bool look;
        lock (gate)
        {
            if (!homes.TryGetValue(id, out var home)) homes.Add(id, home = new());
            home.Used = clock.GetTimestamp();
            look = clock.GetElapsedTime(looked) >= Look;
            if (home.Things.TryGetValue(what, out var there))
            {
                thing = (T)there.Thing;
            }
            else
            {
                thing = begin();
                home.Things.Add(what, (thing, Little));
                (home.Bytes, bytes, look) = (home.Bytes + Little, bytes + Little, true);
            }
        }

        if (look) MakeRoom(id);
        return thing;
    }

    /// <summary>About how many bytes one takes now. One that's forgotten already counts for nothing, though whoever had it may still be using it.</summary>
    public void Weighs(string what, object thing, long now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(now);
        var id = CurrentHome.Id;
        var grew = false;
        lock (gate)
        {
            if (!homes.TryGetValue(id, out var home) || !home.Things.TryGetValue(what, out var there) || !ReferenceEquals(there.Thing, thing)) return;
            var more = Math.Max(now, Little) - there.Bytes;
            home.Things[what] = (thing, there.Bytes + more);
            (home.Bytes, bytes, grew) = (home.Bytes + more, bytes + more, more > 0);
        }

        if (grew) MakeRoom(id);
    }

    private void MakeRoom(Guid asking)
    {
        // Asked before, as they may be worked out by way of something that waits for this.
        var (limit, left) = (most(), unused());
        lock (gate)
        {
            looked = clock.GetTimestamp();
            foreach (var (id, _) in homes.Where(h => h.Key != asking && clock.GetElapsedTime(h.Value.Used) >= left).ToList()) Forget(id);
            if (bytes <= limit) return;
            foreach (var (id, _) in homes.Where(h => h.Key != asking).OrderBy(h => h.Value.Used).ToList())
            {
                Forget(id);
                if (bytes <= limit) return;
            }
        }
    }

    private void Forget(Guid id)
    {
        if (homes.Remove(id, out var home)) bytes -= home.Bytes;
    }

    private sealed class Remembered
    {
        public Dictionary<string, (object Thing, long Bytes)> Things { get; } = new(StringComparer.Ordinal);
        public long Used { get; set; }
        public long Bytes { get; set; }
    }
}
