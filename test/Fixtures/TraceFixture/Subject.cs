namespace TraceFixture;

public static class Subject
{
    public static async Task<int> ExerciseAsync(bool first, Task gate)
    {
        await gate.ConfigureAwait(false);
        int value;
        if (first)
            value = 1;
        else
            value = 2;
        return value;
    }
}

public static class MappedSubject
{
    public static int Calculate(int value)
    {
#line 301 "MappedProbe.cs"
        value += 1;
#line default
        return value;
    }
}
