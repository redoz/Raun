using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;

namespace Raun.CodeFixes;

/// <summary>Syntax edits after the core metadata model has selected valid role identities.</summary>
internal static class ResourceDeclarationEdits
{
    internal static async Task<Document> AddRoleAsync(Document document, TextSpan ownerSpan, string roleName,
        string resourceType, string actionType, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return document;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root?.FindNode(ownerSpan) is not ClassDeclarationSyntax owner
            || !SyntaxFacts.IsValidIdentifier(roleName))
            return document;
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model?.GetDeclaredSymbol(owner, cancellationToken) is not INamedTypeSymbol symbol
            || symbol.GetMembers(roleName).Length != 0 || symbol.GetMembers(roleName + "Attribute").Length != 0)
            return document;
        var marker = SyntaxFactory.ClassDeclaration(roleName + "Attribute")
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.PublicKeyword), SyntaxFactory.Token(SyntaxKind.SealedKeyword))
            .AddBaseListTypes(SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName(
                $"global::Raun.ResourceLinkAttribute<{resourceType}, {actionType}>")))
            .WithAdditionalAnnotations(Formatter.Annotation);
        var expanded = owner.WithSemicolonToken(default)
            .WithOpenBraceToken(owner.OpenBraceToken.RawKind == 0
                ? SyntaxFactory.Token(SyntaxKind.OpenBraceToken) : owner.OpenBraceToken)
            .WithCloseBraceToken(owner.CloseBraceToken.RawKind == 0
                ? SyntaxFactory.Token(SyntaxKind.CloseBraceToken) : owner.CloseBraceToken)
            .AddMembers(marker).WithAdditionalAnnotations(Formatter.Annotation);
        return document.WithSyntaxRoot(root.ReplaceNode(owner, expanded));
    }
}

