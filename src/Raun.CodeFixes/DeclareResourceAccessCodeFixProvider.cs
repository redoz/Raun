using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;
using Microsoft.CodeAnalysis.Text;
using Raun.Generator;

namespace Raun.CodeFixes;

/// <summary>Declares a resource-typed step value's access through one explicitly chosen action (RAUN009).</summary>
/// <remarks>The access is never guessed from names: every action valid at the position is its own choice.</remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(DeclareResourceAccessCodeFixProvider)), Shared]
public sealed class DeclareResourceAccessCodeFixProvider : CodeFixProvider
{
    // The effects RAUN009 names for each position; the other effects are not an access of that value.
    private static readonly string[] ParameterEffects = ["Read", "Update", "Delete"];
    private static readonly string[] ReturnEffects = ["Create", "Read", "Update"];
    private const int ParameterTarget = 0x800; // AttributeTargets.Parameter
    private const int ReturnTarget = 0x2000; // AttributeTargets.ReturnValue

    public override ImmutableArray<string> FixableDiagnosticIds => ["RAUN009"];

    // Each value needs its own explicit choice; there is no access to apply to all of them.
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var state = await GetStateAsync(context.Document, context.Span, context.CancellationToken).ConfigureAwait(false);
        if (state is null)
            return;
        foreach (var action in Choices(state))
        {
            var type = action.AttributeType;
            var id = type.GetDocumentationCommentId()!;
            var name = type.Name.EndsWith("Attribute", StringComparison.Ordinal) ? type.Name.Substring(0, type.Name.Length - "Attribute".Length) : type.Name;
            var builtin = IsBuiltin(type);
            var effect = builtin ? "" : $" ({action.Effect})";
            var title = state.Parameter is not null
                ? $"Add [{name}]{effect} to parameter '{state.Parameter.Name}'"
                : $"Add [return: {name}]{effect} to '{state.Method.Name}'";
            context.RegisterCodeFix(CodeAction.Create(title,
                cancellationToken => ApplyAsync(context.Document, context.Span, id, cancellationToken),
                $"Raun.DeclareAccess:{state.Method.GetDocumentationCommentId()}:{state.Parameter?.Name ?? "$return"}:{id}"), context.Diagnostics);
        }
    }

    private static IEnumerable<ResourceActionInfo> Choices(AccessState state)
    {
        var effects = state.Parameter is not null ? ParameterEffects : ReturnEffects;
        var target = state.Parameter is not null ? ParameterTarget : ReturnTarget;
        return ResourceActionChoices.Get(state.Model.Compilation, state.Method.ContainingType, deriving: false)
            .Where(action => effects.Contains(action.Effect) && (ValidOn(action.AttributeType) & target) != 0)
            .OrderBy(action => IsBuiltin(action.AttributeType) ? 0 : 1)
            .ThenBy(action => IsBuiltin(action.AttributeType) ? Array.IndexOf(effects, action.Effect) : 0)
            .ThenBy(action => action.AttributeType.ToDisplayString(), StringComparer.Ordinal);
    }

    private static async Task<Document> ApplyAsync(Document original, TextSpan span, string actionId, CancellationToken cancellationToken)
    {
        var document = original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        // A saved action must not act on a different value after intervening edits.
        if (!(await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ContentEquals(
                await document.GetTextAsync(cancellationToken).ConfigureAwait(false)))
            return document;
        var state = await GetStateAsync(document, span, cancellationToken).ConfigureAwait(false);
        var action = state is null ? null : Choices(state).FirstOrDefault(choice => choice.AttributeType.GetDocumentationCommentId() == actionId);
        if (state is null || action is null)
            return document;
        var attribute = SyntaxFactory.Attribute(SyntaxFactory.ParseName(
                action.AttributeType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))
            .WithAdditionalAnnotations(Simplifier.Annotation);
        SyntaxNode root = state.Root;
        if (state.ParameterSyntax is { } parameter)
        {
            var list = SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(attribute));
            var edited = parameter.AttributeLists.Count == 0
                ? parameter.WithoutLeadingTrivia().AddAttributeLists(list.WithLeadingTrivia(parameter.GetLeadingTrivia())
                    .WithTrailingTrivia(SyntaxFactory.Space))
                : parameter.AddAttributeLists(list.WithTrailingTrivia(SyntaxFactory.Space));
            root = root.ReplaceNode(parameter, edited);
        }
        else
        {
            var method = state.MethodSyntax;
            var list = SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(attribute))
                .WithTarget(SyntaxFactory.AttributeTargetSpecifier(SyntaxFactory.Token(SyntaxKind.ReturnKeyword)));
            var edited = method.AttributeLists.Count == 0
                ? method.WithoutLeadingTrivia().AddAttributeLists(list.WithLeadingTrivia(method.GetLeadingTrivia())
                    .WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed))
                : method.AddAttributeLists(list
                    .WithLeadingTrivia(method.AttributeLists.Last().GetLeadingTrivia().Reverse()
                        .TakeWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia)).Reverse())
                    .WithTrailingTrivia(method.AttributeLists.Last().GetTrailingTrivia()));
            root = root.ReplaceNode(method, edited.WithAdditionalAnnotations(Formatter.Annotation));
        }
        var changed = document.WithSyntaxRoot(root);
        var model = await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        return ResourceEditSafety.IntroducesCompilerErrors(state.Model.Compilation, model!.Compilation, cancellationToken)
            ? document : changed;
    }

    private static async Task<AccessState?> GetStateAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
            return null;
        var node = root.FindNode(span);
        if (node.FirstAncestorOrSelf<ParameterSyntax>() is { Parent: ParameterListSyntax { Parent: MethodDeclarationSyntax owner } } parameterSyntax)
        {
            if (model.GetDeclaredSymbol(parameterSyntax, cancellationToken) is not { } parameter
                || model.GetDeclaredSymbol(owner, cancellationToken) is not { } method
                || !ResourceCodeModel.TryGetParameter(model.Compilation, parameter, out _)
                || ResourceCodeModel.GetParameterAction(model.Compilation, parameter, out _) != ResourceActionBindingStatus.None)
                return null;
            return new AccessState(root, model, owner, method, parameterSyntax, parameter);
        }
        if (node is MethodDeclarationSyntax methodSyntax && methodSyntax.Identifier.Span.IntersectsWith(span)
            && model.GetDeclaredSymbol(methodSyntax, cancellationToken) is { } returning
            && ResourceCodeModel.TryGetReturn(model.Compilation, returning, out _)
            && !returning.GetReturnTypeAttributes().Concat(returning.GetAttributes()).Any(a => IsResourceDeclaration(a.AttributeClass)))
            return new AccessState(root, model, methodSyntax, returning, null, null);
        return null;
    }

    private static bool IsBuiltin(INamedTypeSymbol type)
        => type.ContainingAssembly.Name == "Raun" && type.ContainingNamespace.ToDisplayString() == "Raun";

    // Any action or link, valid or not, is a declaration RAUN009 does not flag; never add a second one.
    private static bool IsResourceDeclaration(INamedTypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.ContainingNamespace?.ToDisplayString() == "Raun"
                && (current.Name == "ResourceAttribute" || current is { Name: "ResourceLinkAttribute", Arity: 2 }))
                return true;
        return false;
    }

    private static int ValidOn(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var usage = current.GetAttributes().FirstOrDefault(attribute =>
                attribute.AttributeClass?.ToDisplayString() == "System.AttributeUsageAttribute");
            if (usage is { ConstructorArguments.Length: 1 } && usage.ConstructorArguments[0].Value is int targets)
                return targets;
        }
        return -1;
    }

    private sealed class AccessState(SyntaxNode root, SemanticModel model, MethodDeclarationSyntax methodSyntax,
        IMethodSymbol method, ParameterSyntax? parameterSyntax, IParameterSymbol? parameter)
    {
        internal SyntaxNode Root { get; } = root;
        internal SemanticModel Model { get; } = model;
        internal MethodDeclarationSyntax MethodSyntax { get; } = methodSyntax;
        internal IMethodSymbol Method { get; } = method;
        internal ParameterSyntax? ParameterSyntax { get; } = parameterSyntax;
        internal IParameterSymbol? Parameter { get; } = parameter;
    }
}
