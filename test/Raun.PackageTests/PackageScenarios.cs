using Raun;
using Xunit;

namespace Raun.PackageTests;

// Limit simultaneous SDK/coverage processes on smaller CI runners.
[PooledResource(2)]
public sealed class SdkSlots : IContendedResource;

public sealed class PackageScenarios : Scenarios
{
    public PackageGiven Given => Steps<PackageGiven>();
    public PackageWhen When => Steps<PackageWhen>();
    public PackageThen Then => Steps<PackageThen>();

    [Scenario("built packages work for consumers", Timeout = 900000)]
    [ScenarioCase("generated entry point, oldest SDK", "GeneratedEntryPoint", SupportedSdk.Oldest)]
    [ScenarioCase("Appointment sample, oldest SDK", "AppointmentTests", SupportedSdk.Oldest)]
    [ScenarioCase("Aspire sample, oldest SDK", "AspireAppointments", SupportedSdk.Oldest)]
    [ScenarioCase("generated entry point, newest SDK", "GeneratedEntryPoint", SupportedSdk.Newest)]
    [ScenarioCase("Appointment sample, newest SDK", "AppointmentTests", SupportedSdk.Newest)]
    [ScenarioCase("Aspire sample, newest SDK", "AspireAppointments", SupportedSdk.Newest)]
    [Uses<SdkSlots>]
    [Teardown(Run.OnSuccess)]
    public async Task ConsumePackages(string sample, SupportedSdk sdk)
    {
        var feed = await Given.BuiltPackages().Note("All packages must exist at the same version.");
        var consumer = await Given.IsolatedConsumer(feed, sample, sdk)
            .Note($"Only {feed} supplies Raun packages; a fresh cache prevents an older build masking a broken package.");
        await When.Restoring(consumer);
        await When.Building(consumer);
        ConsumerReport report;
        if (await Given.SupportsCoverage(consumer))
        {
            report = await When.RunningWithCoverage(consumer)
                .Note("Exercise Raun.Coverage and its packaged build host, not just the runtime assemblies.");
            await Then.ContainsClassifiedCoverage(report);
        }
        else
        {
            report = await When.Running(consumer);
        }
        await (Then.ResolvesBuiltPackages(consumer), Then.ReportContainsPassingScenarios(report));
    }

    // CI also runs the newest-SDK case where no other SDK or runtime is installed, and selects it by name.
    [Scenario("an instrumented build shows which branch a step took", Timeout = 900000)]
    [ScenarioCase("oldest SDK", SupportedSdk.Oldest)]
    [ScenarioCase("newest SDK", SupportedSdk.Newest)]
    [Uses<SdkSlots>]
    [Teardown(Run.OnSuccess)]
    public async Task InstrumentConsumer(SupportedSdk sdk)
    {
        var feed = await Given.BuiltPackages();
        var consumer = await Given.IsolatedConsumer(feed, "InstrumentedApp", sdk)
            .Note("The other consumers build without Instrument, so only this one runs the packaged instrumentation tool.");
        await When.Restoring(consumer);
        await When.Building(consumer);
        var report = await When.Running(consumer);
        await (Then.ResolvesBuiltPackages(consumer), Then.ReportContainsPassingScenarios(report), Then.OnlyTheTakenBranchIsCovered(report));
    }

    [Scenario("built packages suit the oldest supported consumer")]
    public async Task PackagesSuitTheBaseline()
    {
        var feed = await Given.BuiltPackages();
        await (Then.AnalyzersLoadOnTheirRoslynBaseline(feed), Then.Net10DependenciesStayOn10(feed), Then.PackagesDependOnEachOtherExactly(feed),
            Then.EditorFixesShipBesideTheGenerator(feed));
    }
}

public sealed class PackageGiven : Given
{
    [StepName("Given the locally built {$return}")]
    [return: Read]
    public Task<PackageFeed> BuiltPackages() => Task.FromResult(PackageConsumer.FindFeed());

    [StepName("Given {sample} consumes {feed} in isolation, built with the {sdk} supported SDK")]
    [return: Isolated]
    public Task<PackageConsumer> IsolatedConsumer([Isolated.Feed] PackageFeed feed, string sample, SupportedSdk sdk)
    {
        var consumer = PackageConsumer.Prepare(feed, sample, PackageConsumer.BaselineFor(sdk), Context);
        Context.Log($"Created {consumer} from {feed} in {consumer.Root}, built with the .NET SDK {consumer.Baseline.Sdk} for {consumer.Baseline.Framework}");
        return Task.FromResult(consumer);
    }

    [StepName("Given {consumer} supports coverage collection")]
    public Task<bool> SupportsCoverage([Read] PackageConsumer consumer)
        => Task.FromResult(Path.GetFileNameWithoutExtension(consumer.Project) == "AspireAppointments.Tests");
}

public sealed class PackageWhen : When
{
    [StepName("When restoring {consumer}", TimeoutMs = 600000)]
    public Task Restoring([Restored] PackageConsumer consumer)
        => consumer.DotnetAsync(Context, "restore", consumer.Project, "--configfile", Path.Combine(consumer.Root, "nuget.config"));

    [StepName("When building {consumer}", TimeoutMs = 600000)]
    public Task Building([Built] PackageConsumer consumer)
        => consumer.DotnetAsync(Context, "build", consumer.Project, "-c", "Release", "--no-restore", "-p:UseSharedCompilation=false", "-nr:false");

    [StepName("When running {consumer}", TimeoutMs = 600000)]
    [return: Reported]
    public Task<ConsumerReport> Running([Reported.Consumer] PackageConsumer consumer)
        => consumer.RunWithReportAsync(Context, collectCoverage: false);

    [StepName("When running {consumer} with code coverage", TimeoutMs = 600000)]
    [return: Reported]
    public Task<ConsumerReport> RunningWithCoverage([Reported.Consumer] PackageConsumer consumer)
        => consumer.RunWithReportAsync(Context, collectCoverage: true);
}

public sealed class PackageThen : Then
{
    [StepName("Then {consumer} resolved the exact built packages")]
    public Task ResolvesBuiltPackages([Read] PackageConsumer consumer)
    {
        consumer.VerifyAssets();
        Context.Log($"{consumer} resolved Raun {consumer.Version} from the local feed.");
        return Task.CompletedTask;
    }

    [StepName("Then {report} contains passing scenarios")]
    public Task ReportContainsPassingScenarios([Read] ConsumerReport report)
    {
        var html = File.ReadAllText(report.File);
        Context.AddAttachment("consumer-report.html", html);
        var count = PackageConsumer.VerifyReport(html);
        if (report.ExpectedScenarios is { } expected)
            Assert.Equal(expected, count);
        Context.Log($"{report} contains {count} passing scenarios.");
        return Task.CompletedTask;
    }

    [StepName("Then {report} covers the branch the step took and not the other one")]
    public Task OnlyTheTakenBranchIsCovered([Read] ConsumerReport report)
    {
        var spans = PackageConsumer.ReadParcelCoverage(File.ReadAllText(report.File));
        Context.Log(string.Join(Environment.NewLine, spans.Select(span => $"{span.Key}: {(span.Value ? "covered" : "not covered")}")));
        Assert.True(Assert.Contains("\"large\"", spans));
        Assert.False(Assert.Contains("\"small\"", spans));
        return Task.CompletedTask;
    }

    [StepName("Then every analyzer in {feed} loads on the Roslyn its folder names")]
    public Task AnalyzersLoadOnTheirRoslynBaseline([Read] PackageFeed feed)
    {
        foreach (var line in PackageContents.VerifyAnalyzersMatchTheirRoslynFolder(feed.Directory))
        {
            Context.Log(line);
        }

        return Task.CompletedTask;
    }

    [StepName("Then the packages of {feed} depend on each other at exactly their own version")]
    public Task PackagesDependOnEachOtherExactly([Read] PackageFeed feed)
    {
        foreach (var line in PackageContents.VerifyRaunDependenciesAreExact(feed.Directory))
        {
            Context.Log(line);
        }

        return Task.CompletedTask;
    }

    [StepName("Then {feed} ships the editor code fixes beside the generator, and nothing the IDE supplies")]
    public Task EditorFixesShipBesideTheGenerator([Read] PackageFeed feed)
    {
        foreach (var line in PackageContents.VerifyEditorFixesShipBesideTheGenerator(feed.Directory))
        {
            Context.Log(line);
        }

        return Task.CompletedTask;
    }

    [StepName("Then the net10.0 dependencies of {feed} stay on 10.x")]
    public Task Net10DependenciesStayOn10([Read] PackageFeed feed)
    {
        foreach (var line in PackageContents.VerifyNet10DependenciesStayOn10(feed.Directory))
        {
            Context.Log(line);
        }

        return Task.CompletedTask;
    }

    [StepName("Then {report} contains classified code coverage")]
    public Task ContainsClassifiedCoverage([Read] ConsumerReport report)
    {
        var html = File.ReadAllText(report.File);
        Context.AddAttachment("consumer-report.html", html);
        PackageConsumer.VerifyCoverage(html);
        Context.Log($"{report} includes classified code coverage.");
        return Task.CompletedTask;
    }
}
