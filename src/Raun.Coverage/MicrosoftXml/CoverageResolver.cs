using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Raun.Coverage.Inventory;

namespace Raun.Coverage.MicrosoftXml;

internal static class CoverageResolver
{
    public static EvidenceStatus Resolve(InventoryBranch branch, CoverageObservations observations, CoverageSourceVerification? verification = null)
    {
        var unavailable = branch.Measurement == MeasurementKind.Helper ? EvidenceStatus.Unmeasurable : EvidenceStatus.Unknown;
        var source = Normalize(branch.Descriptor.Location.Path);
        var modules = observations.Modules.Where(module =>
            string.Equals(Path.GetFileNameWithoutExtension(module.Name), branch.Descriptor.Member.Assembly, StringComparison.Ordinal)
            && RangesIn(module, source).Length > 0).ToArray();
        if (modules.Length == 0 || modules.Select(module => module.Id).Distinct(StringComparer.Ordinal).Count() != 1)
        {
            return unavailable;
        }
        var ranges = modules.SelectMany(module => RangesIn(module, source)).ToArray();
        if (ranges.Select(range => range.Source).Distinct().Any(source => !(verification?.Verify(branch, source) ?? VerifySource(branch, source))))
        {
            return unavailable;
        }
        var pathHits = Raun.Coverage.Coverlet.CoverletBranchEvidence.PathHits(branch, modules);
        if (pathHits.Length > 1 && branch.Measurement is MeasurementKind.Decision or MeasurementKind.Expression or MeasurementKind.Guard)
        {
            return pathHits.All(hit => hit == 0) ? EvidenceStatus.NotReached
                : pathHits.All(hit => hit > 0) ? EvidenceStatus.Complete : EvidenceStatus.Incomplete;
        }
        if (branch.Syntax is SwitchExpressionSyntax selection && !modules.Any(module => module.IsCoverlet))
        {
            // A containing statement (or a line count) does not identify a selected arm.
            // Require distinct, exact, checksum-verified sequence points for every arm.
            var measured = selection.Arms.Select(arm => ExactArmHit(arm.Expression, ranges)).ToArray();
            if (measured.Length > 0 && measured.All(hit => hit.HasValue))
            {
                return measured.All(hit => hit == true) ? EvidenceStatus.Complete
                    : measured.Any(hit => hit == true) ? EvidenceStatus.Incomplete : EvidenceStatus.NotReached;
            }
        }
        if (!modules.Any(module => module.IsCoverlet))
        {
            CoverageRange[] edges = [];
            if (branch.Descriptor.Form is BranchForm.If or BranchForm.ShortCircuit or BranchForm.Helper)
            {
                edges = modules.SelectMany(module => RangesIn(module, source + ".raun-edges")).ToArray();
                if (!edges.Select(r => r.Source).Distinct().All(doc => verification?.Verify(branch, doc) ?? VerifySource(branch, doc)))
                {
                    edges = [];
                }
            }
            if (branch.Syntax is not IfStatementSyntax { Else: not null } && MeasuredPaths(branch, ranges, edges) is { } pair)
            {
                if (branch.Measurement == MeasurementKind.Guard)
                {
                    return pair.First ? EvidenceStatus.Exercised : pair.Second ? EvidenceStatus.Untriggered : EvidenceStatus.NotReached;
                }
                return PairStatus(pair.First, pair.Second);
            }
        }
        if (branch.Measurement == MeasurementKind.Helper) { return EvidenceStatus.Unmeasurable; }
        if (!modules.Any(module => module.IsCoverlet) && TernaryOperands(branch, ranges) is { BypassExcluded: true })
        {
            return EvidenceStatus.Incomplete;
        }
        var hits = branch.Outcomes.Select(outcome => Match(outcome, branch, ranges)).ToArray();
        if (branch.Measurement == MeasurementKind.Decision && branch.Syntax is IfStatementSyntax conditional
            && !hits.Any(hit => hit is CoverageHit.Yes or CoverageHit.Partial)
            && Match(conditional.Condition.GetLocation().GetLineSpan(), branch, ranges) == CoverageHit.No)
        {
            return EvidenceStatus.NotReached;
        }
        if (branch.Measurement == MeasurementKind.Guard && branch.Syntax is IfStatementSyntax guard && hits.Length == 1 && hits[0] == CoverageHit.No)
        {
            return Match(guard.Condition.GetLocation().GetLineSpan(), branch, ranges) switch
            {
                CoverageHit.Yes => EvidenceStatus.Untriggered,
                CoverageHit.No => EvidenceStatus.NotReached,
                _ => EvidenceStatus.Unknown,
            };
        }
        if (hits.Length == 0 || hits.Any(hit => hit is null))
        {
            return EvidenceStatus.Unknown;
        }
        if (branch.Measurement is MeasurementKind.Expression or MeasurementKind.Filter)
        {
            return hits[0] switch
            {
                CoverageHit.Yes => branch.Measurement == MeasurementKind.Filter ? EvidenceStatus.Evaluated : EvidenceStatus.Reached,
                // Coverlet marks every sequence point of an executed multi-point line partial: the line ran, but not
                // necessarily this range, so nothing about this branch's paths is known.
                CoverageHit.Partial when modules.Any(module => module.IsCoverlet) => EvidenceStatus.Unknown,
                CoverageHit.Partial when branch.Syntax is ConditionalExpressionSyntax => EvidenceStatus.Unknown,
                CoverageHit.Partial => SharesRange(branch, ranges) ? EvidenceStatus.SharedRange : EvidenceStatus.Partial,
                _ => EvidenceStatus.NotReached,
            };
        }
        if (hits.Any(hit => hit == CoverageHit.Partial))
        {
            return EvidenceStatus.Unknown;
        }
        if (branch.Measurement is MeasurementKind.Guard or MeasurementKind.Handler)
        {
            return hits[0] == CoverageHit.Yes ? EvidenceStatus.Exercised : EvidenceStatus.NotReached;
        }
        return hits.All(hit => hit == CoverageHit.Yes) ? EvidenceStatus.Complete
            : hits.All(hit => hit == CoverageHit.No) ? EvidenceStatus.NotReached : EvidenceStatus.Incomplete;
    }

    // Taking the true arm of A && B (or the false arm of A || B) requires evaluating B.
    // Taking the opposite arm alone says nothing about B. Only an explicit miss on that
    // opposite arm rules out bypassing B; absence of a sequence point is not a miss.
    internal static (ExpressionSyntax Left, ExpressionSyntax? Right, bool BypassExcluded)? TernaryOperands(InventoryBranch branch, CoverageRange[] ranges)
    {
        if (branch.Syntax is not BinaryExpressionSyntax binary ||
            !(binary.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.LogicalAndExpression) || binary.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.LogicalOrExpression))) { return null; }
        SyntaxNode condition = binary;
        while (condition.Parent is ParenthesizedExpressionSyntax parent) { condition = parent; }
        if (condition.Parent is not ConditionalExpressionSyntax ternary || ternary.Condition != condition ||
            branch.SemanticModel.GetOperation(binary) is not Microsoft.CodeAnalysis.Operations.IBinaryOperation
                { OperatorMethod: null, LeftOperand.Type.SpecialType: SpecialType.System_Boolean, RightOperand.Type.SpecialType: SpecialType.System_Boolean }) { return null; }
        var yes = ExactArmHit(ternary.WhenTrue, ranges);
        var no = ExactArmHit(ternary.WhenFalse, ranges);
        if (yes != true && no != true) { return null; }
        var (required, other) = binary.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.LogicalAndExpression) ? (yes, no) : (no, yes);
        return (binary.Left, required == true ? binary.Right : null, required == true && other == false);
    }

    internal static bool? ExactArmHit(ExpressionSyntax arm, CoverageRange[] ranges)
    {
        // Entering a nested conditional starts by evaluating its condition.
        var span = (arm switch { ConditionalExpressionSyntax nested => nested.Condition, SwitchExpressionSyntax selection => selection.GoverningExpression, _ => arm }).GetLocation().GetLineSpan();
        return ExactHit(span, ranges);
    }

    internal readonly record struct PathPair(bool First, bool Second, string FirstOnly, string SecondOnly)
    {
        public string? Reason => First == Second ? null : First ? FirstOnly : SecondOnly;
    }

    internal static PathPair? MeasuredPaths(InventoryBranch branch, CoverageRange[] ranges, CoverageRange[] edges)
    {
        return branch.Syntax switch
        {
            IfStatementSyntax { Else: null } decision => Edge(decision.IfKeyword, "condition-true", "condition-false"),
            IfStatementSyntax when branch.Measurement == MeasurementKind.Decision && branch.Outcomes is [{ } yes, { } no] =>
                Pair(ExactHit(yes, ranges), ExactHit(no, ranges), "condition-true", "condition-false"),
            ConditionalExpressionSyntax ternary => Pair(ExactArmHit(ternary.WhenTrue, ranges), ExactArmHit(ternary.WhenFalse, ranges), "condition-true", "condition-false"),
            BinaryExpressionSyntax binary when binary.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.CoalesceExpression) =>
                Pair(ExactHit(binary.OperatorToken.GetLocation().GetLineSpan(), ranges), ExactArmHit(binary.Right, ranges), "value-present", "fallback-used"),
            BinaryExpressionSyntax binary when branch.Descriptor.Form == BranchForm.ShortCircuit => Edge(binary.OperatorToken, "rhs-entered", "rhs-bypassed"),
            InvocationExpressionSyntax call when branch.Measurement == MeasurementKind.Helper => Edge(HelperToken(call), "helper-threw", "helper-returned"),
            _ => null,
        };

        PathPair? Edge(SyntaxToken token, string firstOnly, string secondOnly) => EdgePair(token, edges) is { } pair
            ? new(pair.Entered, pair.Bypassed, firstOnly, secondOnly) : null;
        static PathPair? Pair(bool? first, bool? second, string firstOnly, string secondOnly) =>
            first.HasValue && second.HasValue ? new(first.Value, second.Value, firstOnly, secondOnly) : null;
    }

    private static SyntaxToken HelperToken(InvocationExpressionSyntax call) =>
        (call.Expression is MemberAccessExpressionSyntax access ? access.Name : call.Expression) is SimpleNameSyntax name ? name.Identifier : default;

    private static (bool Entered, bool Bypassed)? EdgePair(SyntaxToken token, CoverageRange[] edges)
    {
        var span = token.GetLocation().GetLineSpan();
        var middle = new Microsoft.CodeAnalysis.Text.LinePosition(span.StartLinePosition.Line, span.StartLinePosition.Character + 1);
        var entered = ExactHit(new(span.Path, span.StartLinePosition, middle), edges);
        var end = new Microsoft.CodeAnalysis.Text.LinePosition(middle.Line, middle.Character + 1);
        var bypassed = ExactHit(new(span.Path, middle, end), edges);
        return entered.HasValue && bypassed.HasValue ? (entered.Value, bypassed.Value) : null;
    }

    private static EvidenceStatus PairStatus(bool left, bool right) => left && right ? EvidenceStatus.Complete
        : left || right ? EvidenceStatus.Incomplete : EvidenceStatus.NotReached;

    internal static bool? ExactHit(FileLinePositionSpan span, CoverageRange[] ranges)
    {
        var hits = ranges.Where(r => r.Start == span.StartLinePosition && r.End == span.EndLinePosition).Select(r => r.Hit).ToArray();
        if (hits.Contains(CoverageHit.Yes)) { return true; }
        return hits.Length > 0 && hits.All(h => h == CoverageHit.No) ? false : null;
    }

    private static CoverageHit? Match(FileLinePositionSpan? outcome, InventoryBranch branch, CoverageRange[] ranges)
        => Match(outcome, branch, ranges, out _);

    private static CoverageHit? Match(FileLinePositionSpan? outcome, InventoryBranch branch, CoverageRange[] ranges, out CoverageRange? matched)
    {
        matched = null;
        if (outcome is not { } span)
        {
            return null;
        }

        // A range that holds the whole lambda or local function the branch is written in belongs to
        // the code around it: the statement that creates the lambda runs without its body running.
        var function = branch.Syntax.Ancestors().FirstOrDefault(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            ?.GetLocation().GetLineSpan();
        var candidates = ranges.Where(range => Contains(range, span) && !(function is { } body && Contains(range, body))).ToArray();
        if (candidates.Length == 0)
        {
            return null;
        }
        var minimum = candidates.Min(Size);
        var matches = candidates.Where(range => Size(range) == minimum).ToArray();
        if (branch.Measurement == MeasurementKind.Decision && branch.Outcomes.Any(other =>
            other is { } sibling && sibling != span && matches.Any(range => Contains(range, sibling))))
        {
            return null;
        }
        if (matches.Select(range => (range.Start, range.End)).Distinct().Count() != 1)
        {
            return null;
        }
        matched = matches[0];
        return matches.Any(range => range.Hit == CoverageHit.Yes) ? CoverageHit.Yes
            : matches.Any(range => range.Hit == CoverageHit.Partial) ? CoverageHit.Partial : CoverageHit.No;
    }

    /// <summary>
    /// A partly executed range that also holds the test of another branch the inventory scores cannot say which of
    /// them missed. Membership comes from <see cref="BranchInventoryBuilder.Describe"/>, so loops and switch expression
    /// arms, which are never inventoried, do not count; handlers and library helpers have no test inside a range.
    /// </summary>
    private static bool SharesRange(InventoryBranch branch, CoverageRange[] ranges)
    {
        if (Match(branch.Outcomes[0], branch, ranges, out var range) is null || range is null)
        {
            return false;
        }
        return branch.Syntax.SyntaxTree.GetRoot().DescendantNodesAndSelf().Any(node =>
            node != branch.Syntax && Overlaps(range, TestOf(node))
            && BranchInventoryBuilder.Describe(node, branch.SemanticModel) is { Measurement: not (MeasurementKind.Handler or MeasurementKind.Helper) });
    }

    // The part of an inventoried branch node that executes as its test; an if body is not the test.
    private static FileLinePositionSpan TestOf(SyntaxNode node) => (node switch
    {
        IfStatementSyntax statement => statement.Condition,
        SwitchStatementSyntax statement => statement.Expression,
        SwitchExpressionSyntax expression => expression.GoverningExpression,
        ConditionalExpressionSyntax expression => expression.Condition,
        CatchFilterClauseSyntax filter => filter.FilterExpression,
        _ => node,
    }).GetLocation().GetLineSpan();

    private static bool Overlaps(CoverageRange range, FileLinePositionSpan span)
        => range.Start.CompareTo(span.EndLinePosition) < 0 && range.End.CompareTo(span.StartLinePosition) > 0;

    private static bool Contains(CoverageRange range, FileLinePositionSpan span)
        => range.Start.CompareTo(span.StartLinePosition) <= 0 && range.End.CompareTo(span.EndLinePosition) >= 0;

    private static long Size(CoverageRange range)
        => ((long)range.End.Line - range.Start.Line) * 1_000_000 + range.End.Character - range.Start.Character;

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // A module's ranges by the source file they are in, built once per module. Resolving a branch
    // used to walk every range of the module, normalizing two paths for each: quadratic in the size
    // of the code under test.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<CoverageRange>, Dictionary<string, CoverageRange[]>> RangesByPath = new();

    private static CoverageRange[] RangesIn(CoverageModule module, string normalizedSourcePath)
        => RangesByPath.GetValue(module.Ranges, static ranges => ranges
                .GroupBy(range => Normalize(range.Source.Path), PathComparer)
                .ToDictionary(group => group.Key, group => group.ToArray(), PathComparer))
            .TryGetValue(normalizedSourcePath, out var found) ? found : [];

    private static string Normalize(string path)
        => Path.GetFullPath(path.Replace(@"\\", @"\", StringComparison.Ordinal));

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "SHA1 is a compiler document checksum, not a security primitive.")]
    internal static bool VerifySource(InventoryBranch branch, CoverageSource source)
    {
        var text = branch.Syntax.SyntaxTree.GetText();
        byte[] bytes;
        if (File.Exists(branch.Descriptor.Location.Path))
        {
            if (!string.Equals(File.ReadAllText(branch.Descriptor.Location.Path), text.ToString(), StringComparison.Ordinal))
            {
                return false;
            }
            bytes = File.ReadAllBytes(branch.Descriptor.Location.Path);
        }
        else
        {
            bytes = (text.Encoding ?? Encoding.UTF8).GetBytes(text.ToString());
        }
        return VerifyBytes(source, bytes);
    }

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "SHA1 is a compiler document checksum, not a security primitive.")]
    internal static bool VerifyBytes(CoverageSource source, byte[] bytes)
    {
        var hash = source.ChecksumType.ToUpperInvariant() switch
        {
            "SHA256" => SHA256.HashData(bytes),
            "SHA1" => SHA1.HashData(bytes),
            _ => [],
        };
        return hash.Length > 0 && string.Equals(Convert.ToHexString(hash), source.Checksum, StringComparison.OrdinalIgnoreCase);
    }
}
