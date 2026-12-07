using System.Reflection.Emit;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Raun.Coverage.Coverlet;
using Raun.Coverage.Inventory;

namespace Raun.Coverage.MicrosoftXml;

/// <summary>
/// What a measured range says about the one expression in it that chooses a path. Microsoft's collector measures
/// blocks of IL, not jumps: a range is "yes" when all its blocks ran and "partial" when one did not. That tells
/// both paths of <c>a ? b : c</c> apart, but only where each has a block of its own, which depends on how the
/// expression was compiled. So the compiled method is read, and whatever it does not prove stays unknown.
/// </summary>
internal static class SingleDecision
{
    /// <summary>Whether a range that ran completely proves that both paths ran.</summary>
    public static bool ProvesBothPaths(InventoryBranch branch, CoverageRange range, CoverageEvidence evidence)
    {
        // The collector leaves out the blocks of an await and can count an arm that never ran. See AwaitArm in the shapes fixture.
        if (!IsOnlyDecision(branch, range, allowDelegates: false) || IsResumable(branch.Syntax)) { return false; }
        var compiled = evidence.ModulesFor(branch).Take(1).SelectMany(module => evidence.MethodsIn(module, branch.Syntax.SyntaxTree.FilePath))
            .SelectMany(method => method.Points.Where(point => point.Start == range.Start && point.End == range.End
                && evidence.SamePath(point.Source.Path, branch.Syntax.SyntaxTree.FilePath)), (method, point) => (Method: method, Point: point)).ToArray();
        // A field initializer is compiled into every constructor. Its range then describes several copies.
        return compiled is [var only] && HasOnePrivateBlockPerPath(only.Method, only.Point);
    }

    /// <summary>
    /// Whether a block that did not run can only belong to this expression. Creating a cached delegate also compiles to
    /// a jump, but the code behind it runs the first time it is reached.
    /// </summary>
    public static bool OwnsMissedBlock(InventoryBranch branch, CoverageRange range, CoverageEvidence evidence)
        // Two processes can each have taken another path. Their ranges are both partial.
        => evidence.ModulesFor(branch).Length == 1 && IsOnlyDecision(branch, range, allowDelegates: true);

    private static bool HasOnePrivateBlockPerPath(CoverageMethod method, CoverageRange point)
    {
        // The targets of a switch instruction are not read.
        if (method.Instructions.Any(instruction => instruction.IsConditional && instruction.Target < 0)) { return false; }
        var jumps = method.Instructions.Where(instruction => instruction.IsConditional && InRange(instruction.Offset)).ToArray();
        return jumps is [var jump] && jump.Target != jump.NextOffset && IsPrivate(jump.Target) && IsPrivate(jump.NextOffset);

        bool InRange(int offset) => offset >= point.ILStart && offset < point.ILEnd;
        bool IsPrivate(int offset) => InRange(offset) && method.Instructions.Count(instruction => instruction.Target == offset
            || instruction.NextOffset == offset && instruction.Code.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw)) == 1;
    }

    private static bool IsResumable(SyntaxNode node)
        => node.Ancestors().FirstOrDefault(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax) switch
        {
            AnonymousFunctionExpressionSyntax function => function.Modifiers.Any(SyntaxKind.AsyncKeyword),
            LocalFunctionStatementSyntax function => function.Modifiers.Any(SyntaxKind.AsyncKeyword) || Yields(function),
            MethodDeclarationSyntax method => method.Modifiers.Any(SyntaxKind.AsyncKeyword) || Yields(method),
            // Top-level code has no modifier that says it is async.
            GlobalStatementSyntax statement => statement.Parent!.DescendantNodes().Any(child => child is AwaitExpressionSyntax),
            { } member => Yields(member),
            null => true,
        };

    private static bool Yields(SyntaxNode member) => member.DescendantNodes().Any(node => node is YieldStatementSyntax);

    private static bool IsOnlyDecision(InventoryBranch branch, CoverageRange range, bool allowDelegates)
    {
        if (branch.Syntax is not (ConditionalExpressionSyntax or ConditionalAccessExpressionSyntax or BinaryExpressionSyntax)
            || branch.Syntax.Ancestors().OfType<StatementSyntax>().FirstOrDefault() is FixedStatementSyntax) { return false; }
        var lines = branch.Syntax.SyntaxTree.GetText().Lines;
        if (range.End.Line >= lines.Count) { return false; }
        var span = lines.GetTextSpan(new LinePositionSpan(range.Start, range.End));
        return branch.Syntax.SyntaxTree.GetRoot()
            .DescendantNodes(node => node.FullSpan.IntersectsWith(span) && !(node is AnonymousFunctionExpressionSyntax && span.Contains(node.Span)))
            .Where(node => span.Contains(node.Span) && node != branch.Syntax)
            .All(node => !CanJump(node, branch.SemanticModel, allowDelegates));
    }

    // Constructs that compile to a jump, or may in some version of the compiler.
    private static bool CanJump(SyntaxNode node, SemanticModel model, bool allowDelegates) => node switch
    {
        AnonymousFunctionExpressionSyntax => !allowDelegates,
        ConditionalExpressionSyntax or ConditionalAccessExpressionSyntax or SwitchExpressionSyntax or AwaitExpressionSyntax or QueryExpressionSyntax
            or CollectionExpressionSyntax or TupleExpressionSyntax or RangeExpressionSyntax or StackAllocArrayCreationExpressionSyntax
            or ImplicitStackAllocArrayCreationExpressionSyntax => true,
        _ when node.RawKind is (int)SyntaxKind.LogicalAndExpression or (int)SyntaxKind.LogicalOrExpression or (int)SyntaxKind.CoalesceExpression
            or (int)SyntaxKind.CoalesceAssignmentExpression or (int)SyntaxKind.IndexExpression => true,
        IsPatternExpressionSyntax { Pattern: var pattern } => !IsNullTest(pattern),
        InterpolatedStringExpressionSyntax text => model.GetTypeInfo(text).ConvertedType?.SpecialType != SpecialType.System_String,
        ExpressionSyntax expression => HasHiddenJump(model.GetTypeInfo(expression)) || !allowDelegates && IsMethodGroup(expression, model),
        _ => false,
    };

    private static bool IsNullTest(PatternSyntax pattern)
        => (pattern is UnaryPatternSyntax not ? not.Pattern : pattern) is ConstantPatternSyntax { Expression.RawKind: (int)SyntaxKind.NullLiteralExpression };

    // Operators and conversions on a nullable value test it first. Dynamic operations test their call site.
    private static bool HasHiddenJump(TypeInfo info) => Hidden(info.Type) || Hidden(info.ConvertedType);

    private static bool Hidden(ITypeSymbol? type) => type is { TypeKind: TypeKind.Dynamic } or { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };

    private static bool IsMethodGroup(ExpressionSyntax expression, SemanticModel model)
        => model.GetTypeInfo(expression).ConvertedType?.TypeKind == TypeKind.Delegate && model.GetSymbolInfo(expression).Symbol is IMethodSymbol
            && expression is NameSyntax or MemberAccessExpressionSyntax;
}
