using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Raun.Test;

/// <summary>Runs one mode of the TimeoutHost fixture in a process of its own.</summary>
internal static class TimeoutHostProcess
{
    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(string mode, params string[] more)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Raun.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var configuration = typeof(TimeoutHostProcess).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(root.FullName, "test", "Fixtures", "TimeoutHost", "bin", configuration, "net10.0", "TimeoutHost.dll"));
        start.ArgumentList.Add(mode);
        foreach (var argument in more) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            return (process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}
