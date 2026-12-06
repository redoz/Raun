using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>Turns a method's returned <c>?:</c>, <c>switch</c> or <c>??</c> into statements with a return per arm.</summary>
internal sealed class ReturnRewrite : IBranchRewrite
{
    public IEnumerable<SourceEdit> Edits(SourceFile file)
    {
        foreach (var arrow in file.Editable<ArrowExpressionClauseSyntax>())
        {
            if (arrow.Parent is MethodDeclarationSyntax { SemicolonToken.ContainsDirectives: false } method && CanRewrite(arrow.Expression, method, file.Model))
            {
                yield return Edit(file, arrow.Expression, TextSpan.FromBounds(arrow.SpanStart, method.SemicolonToken.Span.End));
            }
        }
        foreach (var statement in file.Editable<ReturnStatementSyntax>())
        {
            if (statement.Expression is { } value && statement.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method
                && CanRewrite(value, method, file.Model))
            {
                yield return Edit(file, value, statement.Span);
            }
        }
    }

    private static bool CanRewrite(ExpressionSyntax value, MethodDeclarationSyntax method, SemanticModel model)
    {
        if (value is not (ConditionalExpressionSyntax or SwitchExpressionSyntax) && !value.IsKind(SyntaxKind.CoalesceExpression)) { return false; }
        // The enclosing symbol differs when the return belongs to a lambda or local function.
        if (model.GetDeclaredSymbol(method) is not { ReturnsByRef: false, ReturnsByRefReadonly: false } symbol
            || !SymbolEqualityComparer.Default.Equals(symbol, model.GetEnclosingSymbol(value.SpanStart))) { return false; }
        var type = symbol.ReturnType;
        if (symbol.IsAsync)
        {
            if (type is not INamedTypeSymbol { TypeArguments: [var result] } task
                || task.OriginalDefinition.ToDisplayString() is not ("System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>")) { return false; }
            type = result;
        }
        return type.TypeKind is not (TypeKind.Error or TypeKind.Dynamic) && ArmDistribution.IsPossible(value, type, model);
    }

    private static SourceEdit Edit(SourceFile file, ExpressionSyntax value, TextSpan span)
    {
        var writer = new ProbeWriter(file).Scaffold("{");
        EmitReturn(value, writer);
        return writer.Scaffold("}").Replace(EditKind.Restructure, span);
    }

    private static void EmitReturn(ExpressionSyntax value, ProbeWriter writer)
    {
        if (value is ConditionalExpressionSyntax conditional)
        {
            writer.Expression(conditional.Condition, "if (", ")").Scaffold("{");
            EmitReturn(conditional.WhenTrue, writer);
            writer.Scaffold("} else {");
            EmitReturn(conditional.WhenFalse, writer);
            writer.Scaffold("}");
        }
        else if (value is SwitchExpressionSyntax selection) { EmitSwitch(selection, writer); }
        else if (value is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.CoalesceExpression))
        {
            var captured = "__raunNonNull" + binary.SpanStart.ToString(CultureInfo.InvariantCulture);
            writer.Expression(binary.Left, "if ((", ") is { } " + captured + ")").Scaffold("{")
                .Mapped(binary.OperatorToken.GetLocation().GetLineSpan().Span, "return " + captured + ";")
                .Scaffold("} else {").Arm(binary.Right, "return ").Scaffold("}");
        }
        else { writer.Arm(value, "return "); }
    }

    private static void EmitSwitch(SwitchExpressionSyntax selection, ProbeWriter writer)
    {
        writer.Expression(selection.GoverningExpression, "switch (", ")").Scaffold("{");
        foreach (var arm in selection.Arms)
        {
            if (arm is { Pattern: DiscardPatternSyntax, WhenClause: null }) { writer.Scaffold("default:"); }
            else
            {
                var label = "case " + (arm.Pattern is DiscardPatternSyntax ? "var _" : arm.Pattern.ToString());
                if (arm.WhenClause is { } guard) { writer.Scaffold(label).Expression(guard.Condition, "when ", ":"); }
                else { writer.Scaffold(label + ":"); }
            }
            // The sections of a switch statement share one scope. The arms of a switch expression do not.
            writer.Scaffold("{");
            EmitReturn(arm.Expression, writer);
            writer.Scaffold("}");
        }
        writer.Scaffold("}");
    }
}
