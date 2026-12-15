namespace RetroAmp.Core;

/// <summary>Result of <see cref="PlaylistOps.Next"/> — mirrors the Kotlin sealed interface.</summary>
public abstract record Next;
/// <summary>Play the track at <see cref="Index"/>; <see cref="Queue"/> is the queue remaining after it.</summary>
public sealed record Play(int Index, IReadOnlyList<long> Queue) : Next;
/// <summary>Stop at the end of the list (auto-advance with repeat off).</summary>
public sealed record Stop : Next;
/// <summary>Nothing to play (empty playlist).</summary>
public sealed record None : Next;

/// <summary>Outcome of a track-move operation: the new order and where the moved block landed.</summary>
public readonly record struct Moved<T>(IReadOnlyList<T> Items, int FirstIndex);

/// <summary>
/// Pure playlist logic ported from the original MainForm (Next / MoveTracks), with no platform dependency.
/// Queue takes priority; then shuffle; then sequential with the 3-second-style auto/repeat rules.
/// </summary>
public static class PlaylistOps
{
    /// <summary>
    /// Chooses the next track: queue first, then shuffle, then next-in-order (Next(bool auto) in the original).
    /// </summary>
    /// <param name="random">Supplied RNG (index -&gt; index) so the logic stays deterministic and testable.</param>
    public static Next Next(
        IReadOnlyList<Track> tracks,
        IReadOnlyList<long> queue,
        int current,
        bool shuffle,
        bool repeat,
        bool auto,
        Func<int, int> random)
    {
        if (tracks.Count == 0) return new None();

        var remaining = queue.ToList();
        while (remaining.Count > 0)
        {
            long id = remaining[0];
            remaining.RemoveAt(0);
            int index = -1;
            for (int i = 0; i < tracks.Count; i++)
            {
                if (tracks[i].Id == id) { index = i; break; }
            }
            if (index >= 0) return new Play(index, remaining);
        }

        if (shuffle && tracks.Count > 1)
        {
            int i;
            do { i = random(tracks.Count); } while (i == current);
            return new Play(i, remaining);
        }

        int next = current + 1;
        if (next >= tracks.Count)
        {
            if (auto && !repeat) return new Stop();
            next = 0;
        }
        return new Play(next, remaining);
    }

    /// <summary>Previous index with wrap-around (current &lt;= 0 wraps to the end).</summary>
    public static int PreviousIndex(int size, int current) => current <= 0 ? size - 1 : current - 1;

    /// <summary>
    /// Moves the items at <paramref name="indices"/> so they land in front of position <paramref name="insertAt"/>
    /// (MoveTracks in the original). Out-of-range indices are ignored.
    /// </summary>
    public static Moved<T> Move<T>(IReadOnlyList<T> items, IEnumerable<int> indices, int insertAt)
    {
        var sorted = indices.Where(i => i >= 0 && i < items.Count).Distinct().OrderBy(i => i).ToList();
        if (sorted.Count == 0) return new Moved<T>(items, -1);

        var moving = sorted.Select(i => items[i]).ToList();
        int target = insertAt - sorted.Count(x => x < insertAt);
        var skip = new HashSet<int>(sorted);
        var result = items.Where((it, i) => !skip.Contains(i)).ToList();
        int at = Math.Clamp(target, 0, result.Count);
        result.InsertRange(at, moving);
        return new Moved<T>(result, at);
    }
}