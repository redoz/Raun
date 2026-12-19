using Microsoft.CodeAnalysis.MSBuild;
using Raun.Coverage.Projects;
using Xunit;

namespace Raun.Coverage.Test;

public sealed class CoverageEnvironmentProbeTests
{
    [Fact]
    public async Task Loads_solution_with_pinned_sdk_and_evaluated_source_items()
    {
        var root = FindRoot();
        var sdk = WorkspaceSdk.EnsureRegistered(root);
        // global.json pins the .NET 11 SDK; a net10.0 process can only load a .NET 10 SDK's MSBuild,
        // so the locator falls back to the newest SDK the running runtime can host.
        Assert.Equal(Environment.Version.Major, sdk.Major);
        using var workspace = MSBuildWorkspace.Create();
        var solution = await workspace.OpenSolutionAsync(Path.Combine(root, "Raun.slnx"), cancellationToken: TestContext.Current.CancellationToken);
        // A project this one references, so restoring this test project alone restores it too. Its net10.0
        // build loads on every SDK the two test runtimes can host.
        var project = Assert.Single(solution.Projects, p => p.Name == "Raun.Coverage(net10.0)");
        var compilation = await project.GetCompilationAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(compilation);
        Assert.Contains(project.Documents, d => d.Name == "SolutionLocator.cs");
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        Assert.Equal(sdk, WorkspaceSdk.EnsureRegistered(root));
    }

    internal static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Raun.slnx")))
        {
            directory = directory.Parent;
        }
        if (directory is null)
        {
            throw new InvalidOperationException("Repository not found.");
        }
        return directory.FullName;
    }
}
