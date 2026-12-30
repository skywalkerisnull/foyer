namespace Prospera.Server.Infrastructure;

/// <summary>Which places of a list are still free. Finding the next one passes over those that are taken at once, however many there are.</summary>
internal sealed class Untaken(int count)
{
    /// <summary>For a free place itself, and for a taken one a place after it with none free between.</summary>
    private readonly int[] next = [.. Enumerable.Range(0, count + 1)];

    /// <summary>The first free place from this one on; the list's length when there is none.</summary>
    public int From(int place)
    {
        var found = place;
        while (next[found] != found) found = next[found];
        // The next one to ask goes straight there.
        while (next[place] != found) (place, next[place]) = (next[place], found);
        return found;
    }

    public void Take(int place) => next[place] = place + 1;
}
