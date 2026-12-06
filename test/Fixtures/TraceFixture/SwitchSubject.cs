namespace TraceFixture;

public static class SwitchSubject
{
    public static int Choose(Func<int> input, Func<bool> enabled)
    {
        return input() switch
        {
            > 0 when enabled() => 11,
            > 0 => 22,
            0 => 33,
            _ => throw new ArgumentOutOfRangeException(nameof(input)),
        };
    }
}
