using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Raun.Generator;

namespace Raun.CodeFixes;

/// <summary>Creates an explicitly selected nested resource role from its unresolved usage.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CreateResourceRoleCodeFixProvider)), Shared]
public sealed class CreateResourceRoleCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["CS0426", "CS0246", "CS0234"];
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var state = await GetStateAsync(context.Document, context.Span, context.CancellationToken).ConfigureAwait(false);
        if (state is null)
            return;
        foreach (var action in ResourceActionChoices.Get(state.Compilation, state.Owner, deriving: false))
        {
            var actionId = action.AttributeType.GetDocumentationCommentId()!;
            var proposed = await ApplyAsync(context.Document, context.Span, state.Owner.GetDocumentationCommentId()!,
                state.RoleName, actionId, context.CancellationToken).ConfigureAwait(false);
            if (ReferenceEquals(proposed, context.Document))
                continue;
            var display = TrimSuffix(action.AttributeType.Name);
            context.RegisterCodeFix(CodeAction.Create(
                $"Create {state.Owner.Name}.{state.RoleName} using {display} ({action.Effect})",
                token => ApplyAsync(context.Document, context.Span, state.Owner.GetDocumentationCommentId()!, state.RoleName, actionId, token),
                $"Raun.CreateRole:{state.Owner.GetDocumentationCommentId()}:{state.RoleName}:{actionId}"), context.Diagnostics);
        }
    }

    private static async Task<Document> ApplyAsync(Document original, TextSpan span, string ownerId, string roleName,
        string actionId, CancellationToken cancellationToken)
    {
        var current = original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        if (!(await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ContentEquals(
                await current.GetTextAsync(cancellationToken).ConfigureAwait(false)))
            return current;
        var state = await GetStateAsync(current, span, cancellationToken).ConfigureAwait(false);
        if (state is null || state.Owner.GetDocumentationCommentId() != ownerId || state.RoleName != roleName
            || DocumentationCommentId.GetFirstSymbolForDeclarationId(actionId, state.Compilation) is not INamedTypeSymbol action
            || !ResourceCodeModel.TryGetAction(state.Compilation, action, out _)
            || !state.Compilation.IsSymbolAccessibleWithin(action, state.Owner))
            return current;
        var changed = await ResourceDeclarationEdits.AddRoleAsync(state.OwnerDocument, state.OwnerSpan, state.RoleName,
            state.Resource.CanonicalType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            action.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), cancellationToken).ConfigureAwait(false);
        var compilation = (await changed.Project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        if (DocumentationCommentId.GetFirstSymbolForDeclarationId(ownerId, compilation) is not INamedTypeSymbol owner
            || !ResourceCodeModel.TryGetAction(compilation, owner, out var schema)
            || !schema!.Roles.Any(role => role.Name == roleName)
            || ResourceEditSafety.IntroducesCompilerErrors(state.Compilation, compilation, cancellationToken))
            return current;
        return changed;
    }

    private static async Task<RoleState?> GetStateAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
        var attribute = root.FindNode(span).FirstAncestorOrSelf<AttributeSyntax>();
        if (attribute?.Name is not QualifiedNameSyntax { Right: IdentifierNameSyntax identifier } qualified
            || attribute.ArgumentList is { Arguments.Count: > 0 }
            || attribute.Parent?.Parent is not ParameterSyntax parameter
            || parameter.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method)
            return null;
        var model = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        if (model.GetSymbolInfo(qualified.Left, cancellationToken).Symbol is not INamedTypeSymbol owner
            || model.GetDeclaredSymbol(parameter, cancellationToken) is not IParameterSymbol parameterSymbol
            || model.GetDeclaredSymbol(method, cancellationToken) is not IMethodSymbol methodSymbol
            || !ResourceEditSafety.IsStepMethod(methodSymbol, model.Compilation)
            || !ResourceCodeModel.TryGetAction(model.Compilation, owner, out var action)
            || !ResourceCodeModel.TryGetParameter(model.Compilation, parameterSymbol, out var resource)
            || !model.Compilation.IsSymbolAccessibleWithin(resource!.CanonicalType, owner))
            return null;
        var name = TrimSuffix(identifier.Identifier.ValueText);
        if (action!.Roles.Any(role => role.Name == name)
            || owner.GetMembers(name).Length != 0 || owner.GetMembers(name + "Attribute").Length != 0)
            return null;
        foreach (var reference in owner.DeclaringSyntaxReferences.OrderBy(r => r.SyntaxTree.FilePath, StringComparer.Ordinal).ThenBy(r => r.Span.Start))
        {
            var ownerDocument = document.Project.Solution.GetDocument(reference.SyntaxTree);
            if (ownerDocument is not null && await ResourceEditSafety.IsEditableAsync(ownerDocument, cancellationToken).ConfigureAwait(false)
                && await reference.GetSyntaxAsync(cancellationToken).ConfigureAwait(false) is ClassDeclarationSyntax declaration)
                return new RoleState(model.Compilation, owner, resource, name, ownerDocument, declaration.Span);
        }
        return null;
    }

    private static string TrimSuffix(string name) => name.EndsWith("Attribute", StringComparison.Ordinal) ? name.Substring(0, name.Length - 9) : name;

    private sealed class RoleState(Compilation compilation, INamedTypeSymbol owner, ResourceParameterInfo resource,
        string roleName, Document ownerDocument, TextSpan ownerSpan)
    {
        internal Compilation Compilation { get; } = compilation;
        internal INamedTypeSymbol Owner { get; } = owner;
        internal ResourceParameterInfo Resource { get; } = resource;
        internal string RoleName { get; } = roleName;
        internal Document OwnerDocument { get; } = ownerDocument;
        internal TextSpan OwnerSpan { get; } = ownerSpan;
    }
}
