namespace TimeoutHost;

/// <summary>Real deadlines: long enough for the work under test to begin on a busy machine, since a
/// deadline that passes earlier stops it safely and there is nothing left to terminate.</summary>
internal static class Deadlines
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <summary>Grace for work that will not stop: the test waits for it to run out.</summary>
    public static readonly TimeSpan ShortGrace = TimeSpan.FromMilliseconds(500);

    /// <summary>Grace for work that does stop, also on a busy machine.</summary>
    public static readonly TimeSpan LongGrace = TimeSpan.FromSeconds(2);
}
