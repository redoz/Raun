using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Raun.Generator.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Raun.Generator.Lowering;

/// <summary>How a call's written arguments bind to its method's parameters.</summary>
internal static class CallArguments
{
    /// <summary>
    /// The index of the argument bound to the parameter at <paramref name="position"/>: a named
    /// argument (<c>name: value</c>) matching <paramref name="parameterName"/> if present, else the
    /// positional argument at that index. -1 when neither exists (e.g. an omitted optional parameter).
    /// </summary>
    public static int IndexOf(SeparatedSyntaxList<ArgumentSyntax> arguments, string parameterName, int position)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i].NameColon?.Name.Identifier.ValueText == parameterName)
            {
                return i;
            }
        }

        return position < arguments.Count && arguments[position].NameColon is null ? position : -1;
    }

    /// <summary>Every argument bound to <paramref name="parameter"/>: one, or none when it was left out,
    /// and for a <c>params</c> parameter each value the call lists.</summary>
    public static IEnumerable<int> IndicesOf(SeparatedSyntaxList<ArgumentSyntax> arguments, IParameterSymbol parameter)
    {
        var first = IndexOf(arguments, parameter.Name, parameter.Ordinal);
        if (first < 0)
        {
            return [];
        }

        return parameter.IsParams && arguments[first].NameColon is null
            ? Enumerable.Range(first, arguments.Count - first)
            : [first];
    }

    /// <summary>Whether the call lists the values of its <c>params</c> parameter instead of passing
    /// the collection.</summary>
    public static bool ListsParams(SemanticModel model, IMethodSymbol method, InvocationExpressionSyntax call)
        => method.Parameters.LastOrDefault() is { IsParams: true }
            && model.GetOperation(call) is IInvocationOperation operation
            && operation.Arguments.Any(argument => argument.ArgumentKind is ArgumentKind.ParamArray or ArgumentKind.ParamCollection);

    /// <summary>
    /// What the parameter receives, for a title or a resource claim: <paramref name="values"/> are the
    /// call's arguments, index for index, as that reader sees them. Values listed for a <c>params</c>
    /// parameter are collected again from those same values, so nothing is evaluated twice and the call
    /// itself stays as the author wrote it. Null when the call left the parameter out.
    /// </summary>
    public static ExpressionSyntax? ValueOf(
        IParameterSymbol parameter, SeparatedSyntaxList<ArgumentSyntax> written, IReadOnlyList<ArgumentSyntax> values, bool listsParams)
    {
        var supplied = IndicesOf(written, parameter).Select(i => values[i].Expression.WithoutTrivia()).ToList();
        return supplied.Count == 0 ? null
            : parameter.IsParams && listsParams ? Collect(parameter.Type, supplied)
            : supplied[0];
    }

    private static ExpressionSyntax Collect(ITypeSymbol collection, List<ExpressionSyntax> values)
    {
        // A span cannot be kept or formatted, and an array says the same thing.
        var element = collection switch
        {
            IArrayTypeSymbol array => array.ElementType,
            INamedTypeSymbol { IsRefLikeType: true, TypeArguments.Length: 1 } span => span.TypeArguments[0],
            _ => null,
        };
        if (element is null)
        {
            return CastExpression(
                TypeSyntaxFactory.FromAnnotated(collection),
                CollectionExpression(SeparatedList<CollectionElementSyntax>(values.Select(ExpressionElement))));
        }

        var initializer = InitializerExpression(SyntaxKind.ArrayInitializerExpression, SeparatedList(values));
        return SymbolHelpers.ContainsAnonymousType(element)
            ? ImplicitArrayCreationExpression(initializer)
            : ArrayCreationExpression(
                ArrayType(TypeSyntaxFactory.FromAnnotated(element)).WithRankSpecifiers(SingletonList(
                    ArrayRankSpecifier(SingletonSeparatedList<ExpressionSyntax>(OmittedArraySizeExpression())))),
                initializer);
    }
}
