using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Simplification;
using Microsoft.CodeAnalysis.Text;

namespace Raun.CodeFixes;

/// <summary>
/// RAUN001: declares a <c>[Scenario]</c> method <c>async Task</c> (or <c>async ValueTask</c>). A
/// <c>void</c> result becomes <c>Task</c>; a non-async <c>Task</c> or <c>ValueTask</c> only gains
/// <c>async</c>. Offered only where that is all it takes: a block body with no <c>return</c> of a
/// value, which async would turn into an error, and, for <c>void</c>, a method whose signature no
/// override or interface fixes. Any other result type is the author's to change.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MakeScenarioAsyncCodeFixProvider)), Shared]
public sealed class MakeScenarioAsyncCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["RAUN001"];

    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var state = await GetStateAsync(context.Document, context.Span, context.CancellationToken).ConfigureAwait(false);
        if (state is null)
            return;
        var name = state.Method.Identifier.ValueText;
        context.RegisterCodeFix(CodeAction.Create($"Make '{name}' async",
            cancellationToken => MakeAsync(context.Document, context.Span, name, cancellationToken),
            $"Raun.MakeScenarioAsync:{name}"), context.Diagnostics);
    }

    private static async Task<Document> MakeAsync(Document original, TextSpan span, string name, CancellationToken cancellationToken)
    {
        var document = await SavedActionDocument.CurrentAsync(original, cancellationToken).ConfigureAwait(false);
        if (document is null)
            return original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        var state = await GetStateAsync(document, span, cancellationToken).ConfigureAwait(false);
        if (state is null || state.Method.Identifier.ValueText != name)
            return document;

        var method = state.Method;
        var returnType = method.ReturnType;
        if (state.ReturnsVoid)
        {
            returnType = SyntaxFactory.ParseTypeName("global::System.Threading.Tasks.Task")
                .WithTriviaFrom(method.ReturnType)
                .WithAdditionalAnnotations(Simplifier.Annotation);
        }
        var modifiers = method.Modifiers;
        if (!modifiers.Any(SyntaxKind.AsyncKeyword))
        {
            var asyncKeyword = SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.AsyncKeyword,
                SyntaxFactory.TriviaList(SyntaxFactory.Space));
            if (modifiers.Count == 0)
            {
                // The return type led the declaration; its indentation and comments now lead async.
                asyncKeyword = asyncKeyword.WithLeadingTrivia(returnType.GetLeadingTrivia());
                returnType = returnType.WithLeadingTrivia();
            }
            modifiers = modifiers.Add(asyncKeyword);
        }
        var changed = document.WithSyntaxRoot(state.Root.ReplaceNode(method,
            method.WithModifiers(modifiers).WithReturnType(returnType)));
        var model = await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        return ResourceEditSafety.IntroducesCompilerErrors(state.Model.Compilation, model!.Compilation, cancellationToken)
            ? document : changed;
    }

    private static async Task<ScenarioState?> GetStateAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root?.FindNode(span).FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { Body: { } body, ExpressionBody: null } method
            || !method.Identifier.Span.Contains(span))
            return null;
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model?.GetDeclaredSymbol(method, cancellationToken) is not IMethodSymbol symbol
            || !symbol.GetAttributes().Any(a => a.AttributeClass is { Name: "ScenarioAttribute" } type
                && type.ContainingNamespace.ToDisplayString() == "Raun"))
            return null;
        var returnsVoid = symbol.ReturnsVoid;
        if (!returnsVoid && !IsVoidTaskLike(symbol.ReturnType))
            return null;
        if (symbol.IsAsync && !returnsVoid)
            return null;
        // void -> Task changes a signature another declaration also fixes: an overridden or interface member.
        if (returnsVoid && (symbol.IsOverride || symbol.ExplicitInterfaceImplementations.Length > 0 || ImplementsAnInterface(symbol)))
            return null;
        // A value returned from the body is an error once the method is async.
        if (ReturnsAValue(body))
            return null;
        return new ScenarioState(root, method, model, returnsVoid);
    }

    private static bool ImplementsAnInterface(IMethodSymbol method)
        => method.ContainingType.AllInterfaces
            .SelectMany(contract => contract.GetMembers(method.Name).OfType<IMethodSymbol>())
            .Any(member => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method));

    private static bool ReturnsAValue(BlockSyntax body)
        => body.DescendantNodes(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<ReturnStatementSyntax>().Any(statement => statement.Expression is not null);

    private static bool IsVoidTaskLike(ITypeSymbol type)
        => type is INamedTypeSymbol { Arity: 0, Name: "Task" or "ValueTask" } named
            && named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";

    private sealed class ScenarioState(SyntaxNode root, MethodDeclarationSyntax method, SemanticModel model, bool returnsVoid)
    {
        internal SyntaxNode Root { get; } = root;
        internal MethodDeclarationSyntax Method { get; } = method;
        internal SemanticModel Model { get; } = model;
        internal bool ReturnsVoid { get; } = returnsVoid;
    }
}
