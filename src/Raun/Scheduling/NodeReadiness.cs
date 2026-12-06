using System.Diagnostics;
using Raun.Model;

namespace Raun.Scheduling;

/// <summary>What the nodes before a node allow it to do.</summary>
internal enum Readiness
{
    /// <summary>Something it needs has not ended yet.</summary>
    Wait,

    /// <summary>It can run.</summary>
    Ready,

    /// <summary>A merge whose value is known: it passes without running.</summary>
    Merged,

    /// <summary>Something it needs failed or was skipped, so it is skipped.</summary>
    Skip,

    /// <summary>The branch it belongs to was not chosen.</summary>
    NotTaken,
}

/// <summary>The one place that decides whether a node may run, so that resolving a node without
/// running it and launching it cannot disagree.</summary>
/// <param name="Verdict">What to do with the node.</param>
/// <param name="Reason">Why, for <see cref="Readiness.Skip"/> and <see cref="Readiness.NotTaken"/>.</param>
/// <param name="Source">For <see cref="Readiness.Merged"/>, the node whose value the merge takes.</param>
internal readonly record struct NodeReadiness(Readiness Verdict, string? Reason = null, int Source = -1)
{
    /// <summary>Judges <paramref name="node"/> by the status of the nodes before it.</summary>
    /// <param name="node">A node that has not started.</param>
    /// <param name="nodes">Every node of its scenario.</param>
    /// <param name="status">The status of each of them.</param>
    /// <param name="selectedArm">The arm each passed condition selected; -1 for none.</param>
    public static NodeReadiness Of(ScenarioNode node, IReadOnlyList<ScenarioNode> nodes, StepStatus[] status, int[] selectedArm)
    {
        var unresolved = false;
        List<string>? failed = null;
        List<string>? skipped = null;
        List<string>? notTaken = null;

        foreach (var dep in node.DependsOn)
        {
            switch (status[dep])
            {
                case StepStatus.Pending:
                case StepStatus.Running:
                    unresolved = true;
                    break;
                case StepStatus.Failed:
                    (failed ??= []).Add(nodes[dep].OperationName);
                    break;
                case StepStatus.Skipped:
                    (skipped ??= []).Add(nodes[dep].OperationName);
                    break;
                case StepStatus.NotTaken:
                    (notTaken ??= []).Add(nodes[dep].OperationName);
                    break;
                case StepStatus.Passed:
                    break;
                default:
                    throw new UnreachableException($"Unhandled step status {status[dep]}.");
            }
        }

        // Waits-for: ordering only (see ScenarioNode.WaitsFor).
        foreach (var wait in node.WaitsFor)
        {
            switch (status[wait])
            {
                case StepStatus.Pending:
                case StepStatus.Running:
                    unresolved = true;
                    break;
                case StepStatus.Failed:
                    (failed ??= []).Add(nodes[wait].OperationName);
                    break;
                case StepStatus.Skipped:
                    (skipped ??= []).Add(nodes[wait].OperationName);
                    break;
                case StepStatus.Passed:
                case StepStatus.NotTaken:
                    break;
                default:
                    throw new UnreachableException($"Unhandled step status {status[wait]}.");
            }
        }

        // Guards. These apply to EVERY node, merge and pass-through nodes included: a pass-through is
        // guarded on the arm it stands in for, so resolving its sources without first checking its
        // guard would let the parent value through on both sides. A guard on another arm is a decision
        // (NotTaken); a guard whose condition failed or was skipped is a cascade (Skip), because no
        // branch was chosen.
        string? otherArm = null;
        foreach (var guard in node.Guards)
        {
            switch (status[guard.ConditionIndex])
            {
                case StepStatus.Pending:
                case StepStatus.Running:
                    unresolved = true;
                    break;
                case StepStatus.Passed:
                    if (selectedArm[guard.ConditionIndex] != guard.Arm)
                    {
                        otherArm ??= OtherArmReason(nodes[guard.ConditionIndex], selectedArm[guard.ConditionIndex]);
                    }

                    break;
                case StepStatus.NotTaken:
                    // The condition itself sat in a branch that was not chosen, so it never ran. Still a
                    // decision, not a failure: cascading to Skip here would report an untaken nested
                    // branch as though something had gone wrong.
                    (notTaken ??= []).Add(nodes[guard.ConditionIndex].OperationName);
                    break;
                case StepStatus.Failed:
                case StepStatus.Skipped:
                    (skipped ??= []).Add(nodes[guard.ConditionIndex].OperationName);
                    break;
                default:
                    throw new UnreachableException($"Unhandled step status {status[guard.ConditionIndex]}.");
            }
        }

        if (unresolved)
        {
            return new(Readiness.Wait);
        }

        if (failed is not null || skipped is not null)
        {
            return new(Readiness.Skip, SkipReason(failed, skipped));
        }

        if (otherArm is not null)
        {
            return new(Readiness.NotTaken, otherArm);
        }

        if (notTaken is not null)
        {
            return new(Readiness.NotTaken, $"not taken: {string.Join(", ", notTaken)}");
        }

        return node.MergeSources.Count > 0 ? OfMerge(node, nodes, status) : new(Readiness.Ready);
    }

    // A merge resolves once ALL its sources are terminal: exactly one Passed => that source's value;
    // every source NotTaken => NotTaken; any Failed or Skipped => Skip, cascading.
    private static NodeReadiness OfMerge(ScenarioNode node, IReadOnlyList<ScenarioNode> nodes, StepStatus[] status)
    {
        var passed = -1;
        List<string>? bad = null;
        foreach (var source in node.MergeSources)
        {
            switch (status[source])
            {
                case StepStatus.Pending:
                case StepStatus.Running:
                    return new(Readiness.Wait);
                case StepStatus.Passed:
                    passed = source;
                    break;
                case StepStatus.NotTaken:
                    break;
                case StepStatus.Failed:
                case StepStatus.Skipped:
                    (bad ??= []).Add(nodes[source].OperationName);
                    break;
                default:
                    throw new UnreachableException($"Unhandled step status {status[source]}.");
            }
        }

        if (bad is not null)
        {
            return new(Readiness.Skip, $"dependency failed: {string.Join(", ", bad)}");
        }

        return passed < 0
            ? new(Readiness.NotTaken, "not taken: no branch produced a value")
            : new(Readiness.Merged, Source: passed);
    }

    /// <summary>Why a guarded step did not run: the arm its condition took instead, or that none
    /// matched.</summary>
    private static string OtherArmReason(ScenarioNode condition, int arm)
        => arm < 0
            ? $"not taken: {condition.OperationName} matched no arm"
            : $"not taken: {condition.OperationName} took {condition.Arms[arm]}";

    private static string SkipReason(List<string>? failed, List<string>? skipped)
    {
        if (failed is not null && skipped is not null)
        {
            return $"dependency failed: {string.Join(", ", failed)}; "
                + $"dependency skipped: {string.Join(", ", skipped)}";
        }

        return failed is not null
            ? $"dependency failed: {string.Join(", ", failed)}"
            : $"dependency skipped: {string.Join(", ", skipped!)}";
    }
}
