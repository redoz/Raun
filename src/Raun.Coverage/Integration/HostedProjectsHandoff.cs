using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.TestHostControllers;

namespace Raun.Mtp.Coverage;

/// <summary>
/// Carries the run's hosted source projects from the test host to the process that started it.
/// The host is where the run learns them (an AppHost is built in preflight); Coverlet's report is
/// analysed in the controller, after the host has exited.
/// </summary>
internal sealed class HostedProjectsHandoff : ITestHostEnvironmentVariableProvider
{
    internal const string Variable = "RAUN_COVERAGE_SOURCE_PROJECTS_FILE";

    private readonly string _file = Path.Combine(Path.GetTempPath(), "raun-coverage-sources-" + Guid.NewGuid().ToString("N") + ".txt");

    public string Uid => "raun.mtp.coveragesourceprojects";
    public string Version => "1.0.0";
    public string DisplayName => "Raun coverage source projects";
    public string Description => "Tells the test host where to leave the list of source projects the run hosted.";
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public Task UpdateAsync(IEnvironmentVariables environmentVariables)
    {
        environmentVariables.SetVariable(new EnvironmentVariable(Variable, _file, isSecret: false, isLocked: true));
        return Task.CompletedTask;
    }

    public Task<ValidationResult> ValidateTestHostEnvironmentVariablesAsync(IReadOnlyEnvironmentVariables environmentVariables)
        => ValidationResult.ValidTask;

    public static string? FileNamedByController
        => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } file ? file : null;

    /// <summary>Returns why the list could not be left, or null.</summary>
    public static string? Leave(string file, IReadOnlyList<string> projects)
    {
        if (projects.Count == 0)
        {
            return null;
        }

        try
        {
            File.WriteAllLines(file, projects);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return NotHandedOver(error); }
    }

    public IReadOnlyList<string> Take(out string? problem) => Take(_file, out problem);

    internal static IReadOnlyList<string> Take(string file, out string? problem)
    {
        problem = null;
        try
        {
            if (!File.Exists(file))
            {
                return [];
            }

            var projects = File.ReadAllLines(file).Where(line => line.Length > 0).ToArray();
            Delete(file);
            return projects;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problem = NotHandedOver(error);
            return [];
        }
    }

    // A temporary file left behind is no reason to lose the list that was read from it.
    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Raun.Diagnostics.DebugTrace.Write("coverage-handoff-cleanup", error.Message);
        }
    }

    private static string NotHandedOver(Exception error)
    {
        Raun.Diagnostics.DebugTrace.Write("coverage-handoff-failure", error.ToString());
        return "the projects this run hosted could not be passed on, so the report leaves them out: " + error.Message;
    }
}
