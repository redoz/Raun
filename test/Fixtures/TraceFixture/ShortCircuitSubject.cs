namespace TraceFixture;

public static class ShortCircuitSubject
{
    public static bool And(Func<bool> left, Func<bool> right) => left() && right();
    public static bool Or(Func<bool> left, Func<bool> right) => left() || right();
    public static bool Nested(bool a, bool b, bool c) => (a && b) || c;
    public static int Pattern(object? value) => value is string s && s.Length > 0 ? s.Length : 0;
}
