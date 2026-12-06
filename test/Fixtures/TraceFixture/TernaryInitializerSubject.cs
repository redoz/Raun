namespace TraceFixture;

public static class TernaryInitializerSubject
{
    public static void Check(bool enabled, Func<Func<int>, IDisposable> create)
    {
        using var resource = enabled
            ? create(() => 42)
            : null;
    }
}
