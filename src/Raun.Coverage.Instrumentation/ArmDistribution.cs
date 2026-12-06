using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Raun.Coverage.Instrumentation;

/// <summary>Whether each arm of a selection can become a statement of its own with the same meaning.</summary>
internal static class ArmDistribution
{
    public static bool IsPossible(ExpressionSyntax expression, ITypeSymbol type, SemanticModel model)
    {
        switch (expression)
        {
            case SwitchExpressionSyntax selection:
                return CanBecomeStatement(selection, model) && selection.Arms.All(arm => IsPossibleArm(arm.Expression, type, model));
            case ConditionalExpressionSyntax conditional:
                return !model.GetConstantValue(conditional.Condition).HasValue
                    && IsPossibleArm(conditional.WhenTrue, type, model) && IsPossibleArm(conditional.WhenFalse, type, model);
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression):
                return type.IsReferenceType && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(binary.Left).Type, type)
                    && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(binary).Type, type)
                    && !Eligibility.LeaksVariables(binary.Right, model);
            case ThrowExpressionSyntax:
                return true;
            case RefExpressionSyntax:
                return false;
            case LiteralExpressionSyntax when expression.IsKind(SyntaxKind.NullLiteralExpression):
                return type.IsReferenceType;
            default:
                // Distributing a conversion over the arms of a target-typed selection could change its meaning.
                return SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(expression).Type, type) && model.GetConversion(expression).IsIdentity;
        }
    }

    private static bool IsPossibleArm(ExpressionSyntax arm, ITypeSymbol type, SemanticModel model)
        => IsPossible(arm, type, model) && !Eligibility.LeaksVariables(arm, model);

    private static bool CanBecomeStatement(SwitchExpressionSyntax selection, SemanticModel model)
    {
        // Without a final discard, an unmatched value throws an exception that a switch statement would not.
        if (selection.Arms.LastOrDefault() is not { Pattern: DiscardPatternSyntax, WhenClause: null }
            || model.GetTypeInfo(selection.GoverningExpression).Type is not { } type
            || type.TypeKind is TypeKind.Dynamic or TypeKind.Error || model.GetConstantValue(selection.GoverningExpression).HasValue) { return false; }
        // A switch statement can apply a legacy implicit conversion that a switch expression would not.
        for (var t = type as INamedTypeSymbol; t is not null; t = t.BaseType)
        {
            if (t.GetMembers("op_Implicit").Length != 0 && t.SpecialType == SpecialType.None) { return false; }
        }
        return true;
    }
}
