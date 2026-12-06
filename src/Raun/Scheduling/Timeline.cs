namespace Raun.Scheduling;

/// <summary>
/// When each node of one scenario run starts. In real time that is the clock. In simulated time the
/// base instant is sampled once, and a node starts at the latest end of the nodes before it: parallel
/// siblings overlap, and a join starts when its last dependency ended, never at their sum.
/// </summary>
internal sealed class Timeline(TimeProvider clock, bool simulated, int count)
{
    private readonly TimeSpan[] _start = simulated ? new TimeSpan[count] : [];
    private readonly TimeSpan[] _end = simulated ? new TimeSpan[count] : [];

    public bool Simulated => simulated;

    /// <summary>The instant simulated offsets are measured from.</summary>
    public DateTimeOffset Base { get; } = simulated ? clock.GetUtcNow() : default;

    /// <summary>Places a node that takes no time, and returns when it was.</summary>
    public DateTimeOffset Instant(int node, IEnumerable<int> after)
    {
        var now = clock.GetUtcNow();
        if (!simulated)
        {
            return now;
        }

        _start[node] = _end[node] = LatestEnd(after);
        return StartOf(node);
    }

    /// <summary>Places a node that is about to run. Its end comes with <see cref="End"/>.</summary>
    public void Start(int node, IEnumerable<int> after)
    {
        if (simulated)
        {
            _start[node] = LatestEnd(after);
        }
    }

    /// <summary>The simulated start of a node that was placed.</summary>
    public DateTimeOffset StartOf(int node) => Base + _start[node];

    public void End(int node, TimeSpan duration)
    {
        if (simulated)
        {
            _end[node] = _start[node] + duration;
        }
    }

    private TimeSpan LatestEnd(IEnumerable<int> nodes)
    {
        var latest = TimeSpan.Zero;
        foreach (var node in nodes)
        {
            if (_end[node] > latest)
            {
                latest = _end[node];
            }
        }

        return latest;
    }
}
