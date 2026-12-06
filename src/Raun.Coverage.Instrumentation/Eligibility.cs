using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>
/// The one check every rewrite goes through before it changes text. It lists the regions of a file where changed
/// text would change what the program means, or would not compile.
/// </summary>
internal sealed class Eligibility
{
    private readonly List<TextSpan> _untouchable = [];

    public Eligibility(SyntaxNode root, SemanticModel model, IEnumerable<TextSpan> errors)
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                // Attribute arguments are constants. A query can become an expression tree. The holes of an
                // interpolated string cannot hold the directives a rewrite emits.
                case AttributeSyntax or QueryExpressionSyntax or InterpolationSyntax:
                    _untouchable.Add(node.Span);
                    break;
                case AnonymousFunctionExpressionSyntax lambda when IsExpressionTree(model.GetTypeInfo(lambda).ConvertedType):
                    _untouchable.Add(node.Span);
                    break;
                case InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax
                    or ElementBindingExpressionSyntax or ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax
                    or InitializerExpressionSyntax { RawKind: (int)SyntaxKind.CollectionInitializerExpression }:
                    _untouchable.AddRange(CapturedText(model.GetOperation(node)));
                    break;
            }
        }
        // The compiler skips flow analysis in a member that does not bind, so the check on the rewritten file
        // could not vouch for it. Calls to source-generated code look like this: the generators have not run.
        foreach (var error in errors)
        {
            var member = root.FindNode(error, getInnermostNodeForTie: true).FirstAncestorOrSelf<MemberDeclarationSyntax>();
            if (member is GlobalStatementSyntax) { _untouchable.AddRange(root.ChildNodes().OfType<GlobalStatementSyntax>().Select(s => s.Span)); }
            else if (member is not (null or BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax)) { _untouchable.Add(member.Span); }
        }
    }

    public bool CanEdit(SyntaxNode node) => !node.ContainsDirectives && !_untouchable.Any(span => span.Contains(node.Span));

    /// <summary>
    /// Whether a variable declared in the expression is used outside it. Such an expression cannot move into a
    /// block of its own.
    /// </summary>
    public static bool LeaksVariables(ExpressionSyntax expression, SemanticModel model)
    {
        var declared = expression.DescendantNodes().OfType<SingleVariableDesignationSyntax>()
            .Select(d => model.GetDeclaredSymbol(d)).OfType<ISymbol>().ToHashSet(SymbolEqualityComparer.Default);
        if (declared.Count == 0) { return false; }
        var names = declared.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var member = expression.FirstAncestorOrSelf<MemberDeclarationSyntax>();
        var scope = member is null or GlobalStatementSyntax ? expression.SyntaxTree.GetRoot() : member;
        return scope.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => !expression.Span.Contains(name.Span)
            && names.Contains(name.Identifier.ValueText) && model.GetSymbolInfo(name).Symbol is { } used && declared.Contains(used));
    }

    private static bool IsExpressionTree(ITypeSymbol? type)
    {
        // `Expression e = () => a && b` converts to the non-generic base.
        for (; type is not null; type = type.BaseType)
        {
            if (type.Name == "Expression" && type.ContainingNamespace?.ToDisplayString() == "System.Linq.Expressions") { return true; }
        }
        return false;
    }

    /// <summary>The source text the compiler passes to an omitted [CallerArgumentExpression] parameter.</summary>
    private static IEnumerable<TextSpan> CapturedText(IOperation? operation) => operation switch
    {
        IInvocationOperation call => CapturedText(call.TargetMethod, call.Arguments, call.Instance),
        IObjectCreationOperation creation => CapturedText(creation.Constructor, creation.Arguments, null),
        IPropertyReferenceOperation indexer => CapturedText(indexer.Property, indexer.Arguments, indexer.Instance),
        IObjectOrCollectionInitializerOperation initializer => initializer.Initializers.OfType<IInvocationOperation>().SelectMany(CapturedText),
        _ => [],
    };

    private static IEnumerable<TextSpan> CapturedText(ISymbol? target, IReadOnlyCollection<IArgumentOperation> arguments, IOperation? receiver)
    {
        foreach (var omitted in arguments.Where(a => a.ArgumentKind == ArgumentKind.DefaultValue))
        {
            var captured = omitted.Parameter?.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CallerArgumentExpressionAttribute");
            if (captured?.ConstructorArguments is not [{ Value: string name }]) { continue; }
            if (arguments.FirstOrDefault(a => a.Parameter?.Name == name) is { } argument) { yield return argument.Value.Syntax.Span; }
            // The receiver of a C# 14 extension member is not among the arguments.
            else if (target?.ContainingType is { IsExtension: true } && receiver is not null) { yield return receiver.Syntax.Span; }
        }
    }
}
