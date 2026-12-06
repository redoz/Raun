using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Raun.Coverage.Instrumentation;

/// <summary>
/// Sends a call to a framework argument check through a wrapper that records whether the check threw or returned.
/// The arguments are still evaluated at the call site.
/// </summary>
internal sealed class GuardCallRewrite : IBranchRewrite
{
    public IEnumerable<SourceEdit> Edits(SourceFile file)
    {
        foreach (var statement in file.Editable<ExpressionStatementSyntax>())
        {
            if (statement.Expression is not InvocationExpressionSyntax call
                || (call.Expression is MemberAccessExpressionSyntax access ? access.Name : call.Expression) is not SimpleNameSyntax called
                || called.Identifier.ValueText is not ("ThrowIfNull" or "ThrowIfNullOrEmpty" or "ThrowIfNegative")
                || file.Model.GetSymbolInfo(call).Symbol is not IMethodSymbol { IsStatic: true, Parameters.Length: 2 } method
                || method.Locations.Any(l => l.IsInSource) || Parameter(method) is not { } parameter) { continue; }
            var name = "Check" + call.SpanStart.ToString(CultureInfo.InvariantCulture);
            var types = called is GenericNameSyntax generic ? generic.TypeArgumentList.ToString() : "";
            yield return new ProbeWriter(file)
                .Mapped(statement.GetLocation().GetLineSpan().Span, $"global::{file.ProbeType}.{name}{types}{call.ArgumentList};")
                .Uses(new(name, Wrapper(file, name, method, parameter, called.Identifier)))
                .Replace(EditKind.Restructure, statement.Span);
        }
    }

    private static string? Parameter(IMethodSymbol method) => (method.ContainingType.ToDisplayString(), method.Name) switch
    {
        ("System.ArgumentNullException", "ThrowIfNull") when method.Parameters[0].Type.SpecialType == SpecialType.System_Object
            => "[global::System.Diagnostics.CodeAnalysis.NotNull] object? argument",
        ("System.ArgumentException", "ThrowIfNullOrEmpty") when method.Parameters[0].Type.SpecialType == SpecialType.System_String
            => "[global::System.Diagnostics.CodeAnalysis.NotNull] string? argument",
        ("System.ArgumentOutOfRangeException", "ThrowIfNegative") when method.IsGenericMethod => "T value",
        _ => null,
    };

    private static string Wrapper(SourceFile file, string name, IMethodSymbol method, string parameter, SyntaxToken token)
    {
        var argument = method.Parameters[0].Name;
        var (types, constraint) = method.IsGenericMethod ? ("<T>", " where T : global::System.Numerics.INumberBase<T>") : ("", "");
        return new ProbeWriter(file, inProbeClass: true)
            .Scaffold($"internal static void {name}{types}({parameter}, [global::System.Runtime.CompilerServices.CallerArgumentExpression(\"{argument}\")] string? paramName = null){constraint} {{")
            .Scaffold($"try {{ global::{method.ContainingType.ToDisplayString()}.{method.Name}({argument}, paramName); }} catch (global::System.Exception) {{")
            .Edge(token, 0)
            .Scaffold("throw; }")
            .Edge(token, 1)
            .Scaffold("}")
            .ToString();
    }
}
