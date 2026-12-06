namespace TraceFixture;

public static class ImplicitSubject
{
    public static async Task<string> ReadAsync(Task<string?> input, Action record)
    {
        if (input.IsCompleted) record();
        return await input.ConfigureAwait(false) ?? "empty";
    }
}
