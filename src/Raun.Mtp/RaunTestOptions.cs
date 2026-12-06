using Raun.Running;

namespace Raun.Mtp;

/// <summary>The settings of a Raun test application: how its runs behave, and what it reports as one
/// test. The command line overrides each setting it has an option for.</summary>
public sealed record RaunTestOptions : RunOptions
{
    /// <summary>
    /// What the suite reports as one test: every step or every scenario. <see langword="null"/> (the
    /// default) decides automatically: one test per step, except under Stryker.NET, which runs every
    /// test on its own. There a scenario is one test, so its steps run once instead of once per later
    /// step. The environment variable <c>RAUN_TEST_GRANULARITY</c>, set to <c>step</c> or
    /// <c>scenario</c>, overrides this for a single run.
    /// </summary>
    public TestGranularity? TestGranularity { get; set; }
}
