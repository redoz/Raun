namespace TraceFixture;

public static class TernarySubject
{
    public static int Choose(Func<bool> condition) => condition()
        ? 11
        : 22;
}
