using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Raun.CodeFixes;

/// <summary>
/// RAUN014: a cleanup handed to <c>ScenarioContext.OnTeardown</c> takes the teardown context and uses
/// it wherever it reached for a <c>ScenarioContext</c> captured from the registering step. A cleanup
/// without a parameter gains one (<c>teardown</c>, or the first free <c>teardownN</c>), which moves the
/// call to the <c>Func&lt;ScenarioContext, Task&gt;</c> overload; one that has a parameter already uses
/// it. Refused where the result would not mean that: an anonymous method, a captured name inside
/// <c>nameof</c> or written to, or a use the parameter would not reach (shadowed by an inner one).
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(UseTeardownContextCodeFixProvider)), Shared]
public sealed class UseTeardownContextCodeFixProvider : CodeFixProvider
{
    private static readonly SyntaxAnnotation Replaced = new("Raun.TeardownContext.Use");
    private static readonly SyntaxAnnotation Cleanup = new("Raun.TeardownContext.Cleanup");

    public override ImmutableArray<string> FixableDiagnosticIds => ["RAUN014"];

    // Every flagged use in one cleanup is one rewrite, shared by that cleanup's diagnostics.
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var rewrite = await RewriteAsync(context.Document, context.Span, context.CancellationToken).ConfigureAwait(false);
        if (rewrite is null)
            return;
        var name = rewrite.Value.Parameter;
        context.RegisterCodeFix(CodeAction.Create($"Use the teardown context '{name}'",
            cancellationToken => ApplyAsync(context.Document, context.Span, name, cancellationToken),
            $"Raun.TeardownContext:{name}"), context.Diagnostics);
    }

    private static async Task<Document> ApplyAsync(Document original, TextSpan span, string name, CancellationToken cancellationToken)
    {
        var document = await SavedActionDocument.CurrentAsync(original, cancellationToken).ConfigureAwait(false);
        if (document is null)
            return original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        var rewrite = await RewriteAsync(document, span, cancellationToken).ConfigureAwait(false);
        if (rewrite is not { } result || result.Parameter != name)
            return document;
        var before = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!.Compilation;
        var after = (await result.Changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!.Compilation;
        return ResourceEditSafety.IntroducesCompilerErrors(before, after, cancellationToken) ? document : result.Changed;
    }

    private static async Task<(Document Changed, string Parameter)?> RewriteAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null
            || root.FindNode(span, getInnermostNodeForTie: true) is not IdentifierNameSyntax flagged)
            return null;
        var cleanup = flagged.Ancestors().OfType<AnonymousFunctionExpressionSyntax>()
            .FirstOrDefault(candidate => IsCleanup(candidate, model, cancellationToken));
        if (cleanup is not LambdaExpressionSyntax lambda)
            return null;

        // The uses the analyzer flags: a ScenarioContext parameter or local declared outside the cleanup.
        var uses = lambda.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(identifier => IsCapturedContext(identifier, lambda, model, cancellationToken)).ToArray();
        if (!uses.Contains(flagged) || uses.Any(IsNotARead))
            return null;

        string name;
        IParameterSymbol? renamed = null;
        switch (lambda)
        {
            case SimpleLambdaExpressionSyntax { Parameter.Identifier.ValueText: var existing } when existing != "_":
                name = existing;
                break;
            case ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } single
                when single.ParameterList.Parameters[0].Identifier.ValueText != "_":
                name = single.ParameterList.Parameters[0].Identifier.ValueText;
                break;
            case SimpleLambdaExpressionSyntax simple:
                name = FreeName(lambda, model);
                renamed = model.GetDeclaredSymbol(simple.Parameter, cancellationToken);
                break;
            case ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } discard:
                name = FreeName(lambda, model);
                renamed = model.GetDeclaredSymbol(discard.ParameterList.Parameters[0], cancellationToken);
                break;
            case ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 0 }:
                name = FreeName(lambda, model);
                break;
            default:
                return null;
        }

        var references = renamed is null ? [] : lambda.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(identifier => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier, cancellationToken).Symbol, renamed));
        var rewritten = lambda.ReplaceNodes(uses.Concat(references), (node, _) =>
            SyntaxFactory.IdentifierName(SyntaxFactory.Identifier(name)).WithTriviaFrom(node).WithAdditionalAnnotations(Replaced));
        var changedLambda = WithParameter(rewritten, name).WithAdditionalAnnotations(Cleanup);
        var changed = document.WithSyntaxRoot(root.ReplaceNode(lambda, changedLambda));
        return await UsesReachTheParameterAsync(changed, cancellationToken).ConfigureAwait(false)
            ? (changed, name) : null;
    }

    private static LambdaExpressionSyntax WithParameter(LambdaExpressionSyntax lambda, string name)
    {
        var identifier = SyntaxFactory.Identifier(name);
        switch (lambda)
        {
            case SimpleLambdaExpressionSyntax simple:
                return simple.WithParameter(simple.Parameter.WithIdentifier(identifier.WithTriviaFrom(simple.Parameter.Identifier)));
            case ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } parenthesized:
                {
                    var parameter = parenthesized.ParameterList.Parameters[0];
                    return parenthesized.ReplaceNode(parameter, parameter.WithIdentifier(identifier.WithTriviaFrom(parameter.Identifier)));
                }
            case ParenthesizedLambdaExpressionSyntax { AttributeLists.Count: 0, ReturnType: null } parenthesized
                when parenthesized.Modifiers.All(modifier => modifier.IsKind(SyntaxKind.AsyncKeyword)):
                {
                    // () => … becomes teardown => …, the name taking the parentheses' trivia.
                    var list = parenthesized.ParameterList;
                    var parameter = SyntaxFactory.Parameter(identifier)
                        .WithLeadingTrivia(list.OpenParenToken.LeadingTrivia)
                        .WithTrailingTrivia(list.CloseParenToken.TrailingTrivia);
                    return SyntaxFactory.SimpleLambdaExpression(parameter)
                        .WithModifiers(parenthesized.Modifiers)
                        .WithArrowToken(parenthesized.ArrowToken)
                        .WithBlock(parenthesized.Block)
                        .WithExpressionBody(parenthesized.ExpressionBody);
                }
            case ParenthesizedLambdaExpressionSyntax parenthesized:
                return parenthesized.WithParameterList(parenthesized.ParameterList.WithParameters(
                    SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Parameter(identifier))));
            default:
                return lambda;
        }
    }

    /// <summary>After the edit, every rewritten use binds to the cleanup's own ScenarioContext parameter.</summary>
    private static async Task<bool> UsesReachTheParameterAsync(Document changed, CancellationToken cancellationToken)
    {
        var root = await changed.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root?.GetAnnotatedNodes(Cleanup).SingleOrDefault() is not LambdaExpressionSyntax lambda || model is null
            || model.GetSymbolInfo(lambda, cancellationToken).Symbol is not IMethodSymbol { Parameters.Length: 1 } function
            || !IsScenarioContext(function.Parameters[0].Type) || !IsCleanup(lambda, model, cancellationToken))
            return false;
        var parameter = function.Parameters[0];
        return root.GetAnnotatedNodes(Replaced).All(use =>
            SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(use, cancellationToken).Symbol, parameter));
    }

    private static bool IsCleanup(AnonymousFunctionExpressionSyntax function, SemanticModel model, CancellationToken cancellationToken)
        => function.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } }
            && invocation.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
                _ => null,
            } == "OnTeardown"
            && model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method
            && IsScenarioContext(method.ContainingType);

    private static bool IsCapturedContext(IdentifierNameSyntax identifier, SyntaxNode cleanup, SemanticModel model, CancellationToken cancellationToken)
    {
        if ((identifier.Parent is MemberAccessExpressionSyntax access && access.Name == identifier)
            || identifier.Parent is NameColonSyntax or NameEqualsSyntax)
            return false;
        var symbol = model.GetSymbolInfo(identifier, cancellationToken).Symbol;
        var type = symbol switch
        {
            IParameterSymbol parameter => parameter.Type,
            ILocalSymbol local => local.Type,
            _ => null,
        };
        return symbol is not null && type is not null && IsScenarioContext(type)
            && !symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == cleanup.SyntaxTree && cleanup.Span.Contains(r.Span));
    }

    /// <summary>A use that names or writes the variable rather than reading the context it holds.</summary>
    private static bool IsNotARead(IdentifierNameSyntax identifier)
        => identifier.Ancestors().OfType<InvocationExpressionSyntax>().Any(invocation =>
                invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" })
            || (identifier.Parent is AssignmentExpressionSyntax assignment && assignment.Left == identifier)
            || identifier.Parent is ArgumentSyntax { RefKindKeyword.RawKind: not (int)SyntaxKind.None };

    /// <summary><c>teardown</c>, or the first <c>teardownN</c> neither in scope at the cleanup nor spelled inside it.</summary>
    private static string FreeName(LambdaExpressionSyntax lambda, SemanticModel model)
    {
        for (var suffix = 1; ; suffix++)
        {
            var name = suffix == 1 ? "teardown" : "teardown" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (model.LookupSymbols(lambda.SpanStart, name: name).IsEmpty
                && !lambda.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == name))
                return name;
        }
    }

    private static bool IsScenarioContext(ITypeSymbol type)
        => type.Name == "ScenarioContext" && type.ContainingNamespace?.ToDisplayString() == "Raun";
}
