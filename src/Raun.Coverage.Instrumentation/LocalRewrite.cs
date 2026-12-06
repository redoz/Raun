using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Raun.Coverage.Instrumentation;

/// <summary>
/// Selects the value of <c>var x = c ? a : b</c> and <c>var x = value ?? throw ...</c> in statements before the
/// declaration. The declaration keeps its place, so a <c>using</c> keeps its lifetime.
/// </summary>
internal sealed class LocalRewrite : IBranchRewrite
{
    public IEnumerable<SourceEdit> Edits(SourceFile file)
    {
        foreach (var local in file.Editable<LocalDeclarationStatementSyntax>())
        {
            if (!local.Declaration.Type.IsVar || local.Modifiers.Count != 0
                || local.Declaration.Variables is not [{ Initializer.Value: { } value } variable]) { continue; }
            var edit = value switch
            {
                ConditionalExpressionSyntax conditional => Conditional(file, local, variable, conditional),
                BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression, Right: ThrowExpressionSyntax } binary
                    when local.UsingKeyword.RawKind == 0 => CoalesceThrow(file, local, variable, binary),
                _ => null,
            };
            if (edit is not null) { yield return edit; }
        }
    }

    private static SourceEdit? Conditional(SourceFile file, LocalDeclarationStatementSyntax local, VariableDeclaratorSyntax variable, ConditionalExpressionSyntax value)
    {
        if (file.Model.GetTypeInfo(value).Type is not INamedTypeSymbol { IsReferenceType: true, IsAnonymousType: false, IsGenericType: false, TypeKind: not TypeKind.Error } type
            || !ArmDistribution.IsPossible(value, type, file.Model)) { return null; }
        var selected = "__raunSelected" + local.SpanStart.ToString(CultureInfo.InvariantCulture);
        // The nullable state follows from the two assignments, where annotations are on at all.
        var annotation = file.Model.GetNullableContext(local.SpanStart).AnnotationsEnabled() ? "? " : " ";
        var declaration = $"{local.AwaitKeyword.Text} {local.UsingKeyword.Text} var {variable.Identifier.Text} = {selected};";
        return new ProbeWriter(file)
            .Scaffold(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + annotation + selected + ";")
            .Expression(value.Condition, "if (", ")")
            .Scaffold("{").Arm(value.WhenTrue, selected + " = ")
            .Scaffold("} else {").Arm(value.WhenFalse, selected + " = ")
            .Scaffold("}")
            .Mapped(variable.Identifier.GetLocation().GetLineSpan().Span, declaration, declaration.Length)
            .Replace(EditKind.Restructure, local.Span);
    }

    private static SourceEdit? CoalesceThrow(SourceFile file, LocalDeclarationStatementSyntax local, VariableDeclaratorSyntax variable, BinaryExpressionSyntax value)
    {
        if (file.Model.GetTypeInfo(value.Left).Type is not { IsReferenceType: true, TypeKind: not (TypeKind.Dynamic or TypeKind.Error) } type
            || !SymbolEqualityComparer.Default.Equals(type, file.Model.GetTypeInfo(value).Type)
            || Eligibility.LeaksVariables(value.Right, file.Model)) { return null; }
        var captured = "__raunNonNull" + local.SpanStart.ToString(CultureInfo.InvariantCulture);
        return new ProbeWriter(file)
            .Expression(value.Left, "if ((", ") is not { } " + captured + ")")
            .Scaffold("{").Arm(value.Right, "").Scaffold("}")
            .Mapped(value.OperatorToken.GetLocation().GetLineSpan().Span, "var " + variable.Identifier.Text + " = " + captured + ";")
            .Replace(EditKind.Restructure, local.Span);
    }
}
