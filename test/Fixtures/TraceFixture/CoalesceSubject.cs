namespace TraceFixture;

public static class CoalesceSubject
{
    public static async Task<string> RequireAsync(Func<Task<string?>> read)
    {
        var value = await read().ConfigureAwait(false)
            ?? throw new InvalidOperationException("missing");
        return value;
    }
}
