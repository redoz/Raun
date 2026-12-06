using Raun.Mtp.Coverage;
using Xunit;

namespace Raun.Coverage.Test;

[Collection(nameof(HostedProjectsHandoffTests))]
[CollectionDefinition(nameof(HostedProjectsHandoffTests), DisableParallelization = true)]
public sealed class HostedProjectsHandoffTests
{
    private static string NewFile() => Path.Combine(Path.GetTempPath(), "raun-handoff-test-" + Guid.NewGuid().ToString("N") + ".txt");

    private static readonly string Api = Path.Combine(Path.GetTempPath(), "Api", "Api.csproj");

    [Fact]
    public void What_the_host_leaves_the_controller_takes_once()
    {
        var file = NewFile();
        var worker = Path.Combine(Path.GetTempPath(), "Worker", "Worker.csproj");

        Assert.Null(HostedProjectsHandoff.Leave(file, [Api, worker]));

        Assert.Equal([Api, worker], HostedProjectsHandoff.Take(file, out var problem));
        Assert.Null(problem);
        Assert.False(File.Exists(file), "the hand-off file outlived its reader");
        Assert.Empty(HostedProjectsHandoff.Take(file, out _));
    }

    [Fact]
    public void A_host_that_hosted_nothing_leaves_nothing()
    {
        var file = NewFile();

        Assert.Null(HostedProjectsHandoff.Leave(file, []));

        Assert.False(File.Exists(file));
        Assert.Empty(HostedProjectsHandoff.Take(file, out _));
    }

    [Fact]
    public void A_file_the_host_cannot_write_does_not_fail_the_run_and_says_what_is_missing()
        => Assert.Contains("the report leaves them out", HostedProjectsHandoff.Leave(
            Path.Combine(Path.GetTempPath(), "raun-no-such-directory-" + Guid.NewGuid().ToString("N"), "list.txt"), [Api]), StringComparison.Ordinal);

    [Fact]
    public void A_file_the_controller_cannot_read_says_what_is_missing()
    {
        var file = NewFile();
        Assert.Null(HostedProjectsHandoff.Leave(file, [Api]));
        try
        {
            using var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Empty(HostedProjectsHandoff.Take(file, out var problem));
            Assert.Contains("the report leaves them out", problem, StringComparison.Ordinal);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_host_learns_the_file_from_the_environment_its_controller_gave_it()
    {
        var before = Environment.GetEnvironmentVariable(HostedProjectsHandoff.Variable);
        try
        {
            Environment.SetEnvironmentVariable(HostedProjectsHandoff.Variable, null);
            Assert.Null(HostedProjectsHandoff.FileNamedByController);

            var file = NewFile();
            Environment.SetEnvironmentVariable(HostedProjectsHandoff.Variable, file);
            Assert.Equal(file, HostedProjectsHandoff.FileNamedByController);
        }
        finally { Environment.SetEnvironmentVariable(HostedProjectsHandoff.Variable, before); }
    }
}
