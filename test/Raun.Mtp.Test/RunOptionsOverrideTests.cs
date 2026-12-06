using Raun.Running;
using Xunit;

namespace Raun.Mtp.Test;

/// <summary>A suite's settings reach the run, and the command line overrides the ones it names.</summary>
public class RunOptionsOverrideTests
{
    private static readonly RunOptions InCode = new RaunTestOptions
    {
        MaxParallelScenarios = 2,
        MaxParallelSteps = 3,
        CancellationGracePeriod = TimeSpan.FromSeconds(4),
        CleanupTimeout = TimeSpan.FromSeconds(5),
        SimulateTime = true,
        TestGranularity = TestGranularity.Scenario,
    };

    [Fact]
    public void Without_command_line_options_every_setting_comes_through()
        => Assert.Equal(InCode, RunOptionsProvider.Override(InCode, new TestPlatformServices()));

    [Fact]
    public void The_command_line_overrides_what_it_names_and_leaves_the_suite_s_own_options_alone()
    {
        var platform = new TestPlatformServices()
            .WithOption("max-parallel-scenarios", "6").WithOption("max-parallel-steps", "7")
            .WithOption("cancellation-grace-ms", "8").WithOption("cleanup-timeout-ms", "9");

        var run = RunOptionsProvider.Override(InCode, platform);

        Assert.Equal(
            InCode with
            {
                MaxParallelScenarios = 6,
                MaxParallelSteps = 7,
                CancellationGracePeriod = TimeSpan.FromMilliseconds(8),
                CleanupTimeout = TimeSpan.FromMilliseconds(9),
            },
            run);
        Assert.Equal(2, InCode.MaxParallelScenarios);
    }

    [Fact]
    public void Defaults_are_sixty_seconds_and_no_limit_below_the_processor_count()
        => Assert.Equal(
            new RunOptions { CancellationGracePeriod = TimeSpan.FromSeconds(60), CleanupTimeout = TimeSpan.FromSeconds(60), MaxParallelScenarios = 0, MaxParallelSteps = 0 },
            new RunOptions());
}
