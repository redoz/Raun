namespace TraceFixture;

public static class NullGuardSubject
{
    public static void Check(Func<object?> read)
    {
        ArgumentNullException.ThrowIfNull(read());
    }

    public static void CheckText(Func<string?> read)
    {
        ArgumentException.ThrowIfNullOrEmpty(read());
    }

    public static void CheckNumber(Func<int> read)
    {
        ArgumentOutOfRangeException.ThrowIfNegative<long>(value: read(), paramName: "count");
    }
}
