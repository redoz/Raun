namespace Raun.Reporting.Html;

internal static class HtmlReportWriter
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(100);
    private const int Retries = 10;

    /// <summary>
    /// Runs a file operation again for about a second while it fails. A virus scanner, an indexer or a
    /// browser that reloads the report holds the file for a moment, and a report is written only once.
    /// </summary>
    public static async Task<T> WhenUnlockedAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await operation().ConfigureAwait(false); }
            catch (Exception error) when (attempt < Retries && error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(RetryInterval, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Streams a document to a temporary file, then puts it in place of <paramref name="path"/> in one step.</summary>
    public static async Task WriteAsync(string path, Func<Stream, Task> write)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var stream = File.Create(temporary, 64 * 1024);
            await using (stream.ConfigureAwait(false))
            {
                await write(stream).ConfigureAwait(false);
            }
            await WhenUnlockedAsync(() =>
            {
                if (File.Exists(path))
                {
                    File.Replace(temporary, path, null);
                }
                else
                {
                    File.Move(temporary, path);
                }
                return Task.FromResult(true);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
