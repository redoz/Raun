using Raun.Coverage.Coverlet;
using System.Reflection;
using Raun.Coverage.Classification;
using Raun.Coverage.Inventory;
using Raun.Coverage.MicrosoftXml;
using Raun.Coverage.Projects;
using Raun.Reporting.Coverage;

namespace Raun.Coverage;

/// <summary>Analyzes source projects and Microsoft XML or Coverlet JSON without a test-platform dependency.</summary>
public static class ClassifiedCoverageAnalyzer
{
    /// <summary>Registers the solution's SDK before a host can load competing MSBuild assemblies.</summary>
    public static void Prepare(string invocationDirectory)
    {
        if ((SolutionLocator.Resolve(invocationDirectory) ?? SolutionLocator.Resolve(Path.GetDirectoryName(Assembly.GetEntryAssembly()?.Location) ?? invocationDirectory)) is { } solution)
        {
            WorkspaceSdk.EnsureRegistered(Path.GetDirectoryName(solution)!);
        }
    }

    public static async Task<ReportCoverage> AnalyzeAsync(
        string xmlPath, string invocationDirectory, CollectorScope scope,
        IReadOnlyList<Func<IBranchClassificationMiddleware>> middlewareFactories, CancellationToken cancellationToken = default)
        => (await AnalyzeWithWarningsAsync(xmlPath, invocationDirectory, scope, middlewareFactories, [], cancellationToken).ConfigureAwait(false)).Report;

    internal static async Task<CoverageAnalysis> AnalyzeWithWarningsAsync(
        string xmlPath, string invocationDirectory, CollectorScope scope,
        IReadOnlyList<Func<IBranchClassificationMiddleware>> middlewareFactories, IReadOnlyCollection<string> hostedProjectFiles,
        CancellationToken cancellationToken = default)
    {
        using var stream = File.OpenRead(xmlPath);
        var observations = string.Equals(Path.GetExtension(xmlPath), ".json", StringComparison.OrdinalIgnoreCase)
            ? CoverletCoverageJsonReader.Read(stream) : MicrosoftCoverageXmlReader.Read(stream);
        var solution = SolutionLocator.Resolve(invocationDirectory) ?? ResolveSourceHints(observations);
        if (solution is null)
        {
            return new CoverageAnalysis(new ReportCoverage { Status = "unavailable", Diagnostics = ["No source solution was found."] }, []);
        }
        using var loaded = await SourceProjectLoader.LoadAsync(solution, scope, cancellationToken, invocationDirectory: invocationDirectory, hostedProjectFiles: hostedProjectFiles).ConfigureAwait(false);

        bool Observed(SourceProject project) => observations.Modules.Any(module =>
            CoverageEvidence.IsAssembly(module, project.Compilation.AssemblyName));
        var warnings = loaded.Projects
            .Where(project => project.IsHosted && !Observed(project))
            .Select(project => project.Name + ": hosted by the run, but no coverage was collected from its process; every outcome in it is unknown."
                + " The collector has to follow child processes and include this assembly.")
            .ToList();
        var pipeline = BranchClassificationPipeline.Create(middlewareFactories);
        List<string> diagnostics = [.. observations.Diagnostics, .. loaded.Diagnostics];
        var facts = new List<AnalyzedBranch>();
        if (observations.Modules.Any(module => module.IsCoverlet))
        {
            var reportedModules = loaded.Projects.Count(project => Observed(project));
            diagnostics.Add($"Coverlet reported {reportedModules} of {loaded.Projects.Count} eligible source modules; absent modules omitted.");
            diagnostics.Add("Coverlet JSON has no report build identity. Source ranges use the current linked PDB; positive line hits shared by several statements remain partial.");
            observations = new CoverageObservations(observations.Modules.Select(module =>
            {
                var project = loaded.Projects.SingleOrDefault(project => CoverageEvidence.IsAssembly(module, project.Compilation.AssemblyName));
                return project is null ? module : CoverletPdbMapper.Map(module, project.OutputPath) with { HasFrequencyCounts = !scope.CoverletSingleHit };
            }).ToArray());
        }
        foreach (var project in loaded.Projects.Where(project => !observations.Modules.Any(module => module.IsCoverlet)
            || Observed(project)))
        {
            if (!Observed(project))
            {
                if (!project.IsHosted)
                {
                    diagnostics.Add(project.Name + ": no execution evidence; source branches remain in inventory with unknown outcomes");
                }
            }
            var candidates = observations.Modules.Where(module => CoverageEvidence.IsAssembly(module, project.Compilation.AssemblyName)).ToArray();
            var identity = candidates.Length == 0 ? default : ModuleIdentity.Read(project.OutputPath);
            var matchingModules = candidates.Where(module => string.Equals(identity.Id, module.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matchingModules.Length > 0 && !matchingModules[0].IsCoverlet)
            {
                var methods = CoverletPdbMapper.ReadMethods(project.OutputPath);
                matchingModules = [.. matchingModules.Select(module => module with { Methods = methods })];
            }
            var evidence = new CoverageEvidence(matchingModules);
            if (matchingModules.Length < candidates.Length)
            {
                warnings.Add(IdentityWarning(project, identity, candidates, matchingModules.Length));
            }
            foreach (var branch in BranchInventoryBuilder.Build(project.Compilation, scope, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var category = pipeline.Classify(branch.Context);
                diagnostics.AddRange(category.Diagnostics);
                facts.Add(new AnalyzedBranch(branch.Descriptor.Member, category.Category, branch.Measurement,
                    project.IsVerified ? CoverageResolver.Resolve(branch, evidence)
                        : branch.Measurement == MeasurementKind.Helper ? EvidenceStatus.Unmeasurable : EvidenceStatus.Unknown) { Source = branch, Evidence = project.IsVerified ? evidence : null });
            }
        }
        var types = facts.GroupBy(branch => (branch.Member.Assembly, branch.Member.Type))
            .OrderBy(group => group.Key.Assembly, StringComparer.Ordinal).ThenBy(group => group.Key.Type, StringComparer.Ordinal)
            .Select(group => new ReportCoverageType(group.Key.Assembly, group.Key.Type, Summarize(group),
                group.GroupBy(branch => branch.Member.Signature).OrderBy(method => method.Key, StringComparer.Ordinal)
                    .Select(method => new ReportCoverageMethod(method.Key, Summarize(method)) { Sources = CoverageSourceBuilder.Build(method.Where(fact => fact.Source is not null).Select(fact => (fact.Source!, fact.Category, fact.Status)), method.First().Evidence) }).ToArray()) { Namespace = group.First().Member.Namespace }).ToArray();
        return new CoverageAnalysis(
            new ReportCoverage { Status = "available", BranchPaths = SummarizeBranchPaths(observations), Categories = Summarize(facts), Types = types, Projects = loaded.ScopeProjects, Diagnostics = warnings.Concat(diagnostics).Distinct(StringComparer.Ordinal).ToArray() },
            warnings);
    }

    internal sealed record CoverageAnalysis(ReportCoverage Report, IReadOnlyList<string> Warnings);

    private static string IdentityWarning(SourceProject project, (string? Id, string? Problem) identity, CoverageModule[] candidates, int matched)
    {
        if (identity.Problem is { } problem)
        {
            return $"{project.Name}: cannot verify build identity: {problem}. Every outcome in it is unknown.";
        }

        var excluded = candidates.Length - matched;
        var invalid = candidates.Count(module => module.Id.Length != identity.Id!.Length || !module.Id.All(Uri.IsHexDigit));
        var causes = new List<string>();
        if (invalid < excluded) causes.Add($"the tests ran another build than the one in {Path.GetDirectoryName(project.OutputPath)}");
        if (invalid > 0) causes.Add($"missing or invalid collector identity for {project.OutputPath}");
        var reason = string.Join("; ", causes);
        return matched == 0
            ? $"{project.Name}: {reason}. Every outcome in it is unknown."
            : $"{project.Name}: excluded {excluded} of {candidates.Length} observations: {reason}. Only matching observations contribute.";
    }

    internal static ReportCoverageBranchPaths? SummarizeBranchPaths(CoverageObservations observations)
    {
        var modules = observations.Modules.Where(module => module.IsCoverlet).ToArray();
        return modules.Length == 0 ? null : new ReportCoverageBranchPaths(
            modules.Sum(module => module.Paths.Count(path => path.Hits > 0)),
            modules.Sum(module => module.Paths.Count));
    }

    private static string? ResolveSourceHints(CoverageObservations observations)
    {
        var solutions = observations.Modules.SelectMany(module => module.Ranges).Select(range => range.Source).Distinct()
            .Select(source => (Source: source, Path: CoverageEvidence.Unescape(source.Path)))
            .Where(item => File.Exists(item.Path) && CoverageEvidence.VerifyBytes(item.Source, File.ReadAllBytes(item.Path)))
            .Select(item => SolutionLocator.Resolve(Path.GetDirectoryName(Path.GetFullPath(item.Path))!))
            .Where(path => path is not null).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        return solutions.Length switch
        {
            0 => null,
            1 => solutions[0],
            _ => throw new InvalidOperationException("Verified coverage documents point to several source solutions."),
        };
    }

    internal static ReportCoverageCategory[] Summarize(IEnumerable<AnalyzedBranch> facts)
        => facts.GroupBy(branch => branch.Category).OrderBy(group => (int?)group.Key ?? int.MaxValue)
            .Select(group => new ReportCoverageCategory(group.Key, new ReportCoverageCounts
            {
                Inventory = group.Count(),
                Covered = group.Count(branch => CoverageOutcome.Of(branch.Status).Outcome == "covered"),
                Partial = group.Count(branch => CoverageOutcome.Of(branch.Status).Outcome == "partial"),
                Uncovered = group.Count(branch => CoverageOutcome.Of(branch.Status).Outcome == "uncovered"),
                Unknown = group.Count(branch => CoverageOutcome.Of(branch.Status).Outcome == "unknown"),
            })).ToArray();

    internal sealed record AnalyzedBranch(MemberIdentity Member, BranchCategory? Category, MeasurementKind Measurement, EvidenceStatus Status)
    {
        public InventoryBranch? Source { get; init; }
        public CoverageEvidence? Evidence { get; init; }
    }
}
