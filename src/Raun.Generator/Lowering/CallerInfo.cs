using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Raun.Generator.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Raun.Generator.Lowering;

/// <summary>
/// The caller-info arguments the C# compiler fills in at the authored call, spelled out. The
/// generated file makes the call from another method and with lowered arguments, so left to the
/// compiler a <c>[CallerMemberName]</c> would name the generated method and a
/// <c>[CallerArgumentExpression]</c> would quote <c>__inputs.Get&lt;T&gt;(1)</c>. Line and file
/// are not here: the <c>#line</c> span around the call already gives the authored ones.
/// </summary>
internal static class CallerInfo
{
    /// <summary>The arguments to add to <paramref name="call"/>, an invocation or an object creation
    /// in <paramref name="model"/>'s tree.</summary>
    public static List<ArgumentSyntax> Arguments(SemanticModel model, ExpressionSyntax call)
    {
        var supplied = new List<ArgumentSyntax>();
        if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol { Parameters: var parameters }
            || !parameters.Any(parameter => parameter.IsOptional))
        {
            return supplied;
        }

        var arguments = model.GetOperation(call) switch
        {
            IInvocationOperation invocation => invocation.Arguments,
            IObjectCreationOperation creation => creation.Arguments,
            _ => ImmutableArray<IArgumentOperation>.Empty,
        };
        foreach (var argument in arguments)
        {
            if (argument is { ArgumentKind: ArgumentKind.DefaultValue, Parameter: { } parameter }
                && Value(model, call, parameter, arguments) is { } value)
            {
                supplied.Add(Argument(LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(value)))
                    .WithNameColon(NameColon(IdentifierName(Names.Escaped(parameter.Name)))));
            }
        }

        return supplied;
    }

    /// <summary>What the compiler passes for a parameter the call leaves out, in its own precedence:
    /// line, then file, then member, then argument expression.</summary>
    private static string? Value(
        SemanticModel model, ExpressionSyntax call, IParameterSymbol parameter, ImmutableArray<IArgumentOperation> arguments)
    {
        var attributes = parameter.GetAttributes()
            .Where(a => a.AttributeClass?.ContainingNamespace?.ToDisplayString() == "System.Runtime.CompilerServices")
            .ToList();
        bool Has(string name) => attributes.Any(a => a.AttributeClass!.Name == name);
        if (Has("CallerLineNumberAttribute") || Has("CallerFilePathAttribute"))
        {
            return null;
        }

        if (Has("CallerMemberNameAttribute"))
        {
            return ScenarioName(model, call);
        }

        return attributes.FirstOrDefault(a => a.AttributeClass!.Name == "CallerArgumentExpressionAttribute") is { } quoting
            && quoting.ConstructorArguments.Length == 1
            && quoting.ConstructorArguments[0].Value is string target
            && arguments.FirstOrDefault(a => a.Parameter?.Name == target) is { ArgumentKind: ArgumentKind.Explicit } quoted
                ? (quoted.Syntax is ArgumentSyntax written ? written.Expression : quoted.Syntax).ToString()
                : null;
    }

    /// <summary>The scenario method's name; a lambda or local function around the call does not count.</summary>
    private static string? ScenarioName(SemanticModel model, SyntaxNode call)
    {
        var member = model.GetEnclosingSymbol(call.SpanStart);
        while (member is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            member = member.ContainingSymbol;
        }

        return member?.Name;
    }
}
