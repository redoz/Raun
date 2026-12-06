using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Raun.Generator.Lowering;

/// <summary>
/// Whether a phase or group property is declared the way Raun binds it. Every step call goes through
/// such a property, and judging one binds its body in the file that declares it, so the answer is kept
/// for as long as the compilation lives.
/// </summary>
internal static class StepProperties
{
    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<ISymbol, string>> Answers = new();

    /// <summary>
    /// Null when every declaration of <paramref name="property"/> in source is
    /// <c>=&gt; Steps&lt;T&gt;()</c> (or a getter returning it) with <c>T</c> the property's type;
    /// otherwise the reason. A property from a referenced assembly has no source to read and is taken
    /// at its type.
    /// </summary>
    public static string? WhyNotSteps(IPropertySymbol property, Compilation compilation)
    {
        var why = Answers.GetValue(compilation, static _ => new(SymbolEqualityComparer.Default))
            .GetOrAdd(property, key => Judge((IPropertySymbol)key, compilation));
        return why.Length == 0 ? null : why;
    }

    private static string Judge(IPropertySymbol property, Compilation compilation)
        => property.DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax())
            .OfType<PropertyDeclarationSyntax>()
            .All(declaration => ReturnsSteps(declaration, property, compilation))
                ? ""
                : "'" + property.Name + "' must be declared '=> Steps<" + property.Type.Name + ">()'. Raun binds a step class by its type and never runs the property, so a property that returns anything else would not be what runs";

    private static bool ReturnsSteps(PropertyDeclarationSyntax declaration, IPropertySymbol property, Compilation compilation)
    {
        var returned = declaration.ExpressionBody?.Expression
            ?? declaration.AccessorList?.Accessors
                .Where(a => a.IsKind(SyntaxKind.GetAccessorDeclaration))
                .Select(a => a.ExpressionBody?.Expression
                    ?? (a.Body is { Statements.Count: 1 } body && body.Statements[0] is ReturnStatementSyntax { Expression: { } value }
                        ? value
                        : null))
                .FirstOrDefault();

        return returned is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } call
            && compilation.GetSemanticModel(declaration.SyntaxTree).GetSymbolInfo(call).Symbol is IMethodSymbol accessor
            && SymbolHelpers.IsStepsAccessor(accessor)
            && SymbolEqualityComparer.Default.Equals(accessor.TypeArguments[0], property.Type);
    }
}
