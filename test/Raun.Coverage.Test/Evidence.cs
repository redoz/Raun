using Raun.Coverage.Coverlet;
using Raun.Coverage.Inventory;
using Raun.Coverage.MicrosoftXml;
using Raun.Reporting.Coverage;

namespace Raun.Coverage.Test;

/// <summary>Runs one lookup against collected modules, with an index of its own.</summary>
internal static class Evidence
{
    public static EvidenceStatus Resolve(InventoryBranch branch, CoverageObservations observations)
        => CoverageResolver.Resolve(branch, new CoverageEvidence(observations.Modules));

    public static ReportCoverageSource[] Sources(
        IEnumerable<(InventoryBranch Branch, BranchCategory? Category, EvidenceStatus Status)> facts, CoverageObservations? observations = null)
        => CoverageSourceBuilder.Build(facts, observations is null ? null : new CoverageEvidence(observations.Modules));

    public static long[] PathHits(InventoryBranch branch, CoverageModule module)
        => CoverletBranchEvidence.PathHits(branch, [module], new CoverageEvidence([module]));

    public static CoverageRange[] Conditionals(IEnumerable<InventoryBranch> branches, CoverageModule module)
        => CoverletConditionalExecution.Build(branches, new CoverageEvidence([module]));
}
