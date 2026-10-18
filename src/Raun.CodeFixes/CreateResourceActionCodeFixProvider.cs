using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;

namespace Raun.CodeFixes;

/// <summary>Creates an explicitly chosen resource action from an unresolved step return attribute.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CreateResourceActionCodeFixProvider)), Shared]
public sealed class CreateResourceActionCodeFixProvider : CodeFixProvider
{
    private static readonly (string Effect, string Base)[] Effects =
    [
        ("Create", "CreatedAttribute"), ("Read", "ReadAttribute"),
        ("Update", "UpdatedAttribute"), ("Delete", "DeletedAttribute"),
    ];

    public override ImmutableArray<string> FixableDiagnosticIds => ["CS0246", "CS0234"];

    // Creating declarations needs collision checks across usages; BatchFixer can duplicate types.
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var state = await GetStateAsync(context.Document, context.Span, context.CancellationToken).ConfigureAwait(false);
        if (state is null)
            return;
        foreach (var (effect, baseName) in Effects)
        {
            var baseType = state.Model.Compilation.GetTypeByMetadataName("Raun." + baseName);
            if (baseType is null || baseType.IsSealed || baseType.IsAbstract)
                continue;
            context.RegisterCodeFix(CodeAction.Create(
                $"Create {state.Name} as a {effect} action",
                cancellationToken => CreateAsync(context.Document, context.Span, state.Name, baseName, cancellationToken),
                $"Raun.CreateAction:{state.Name}:{effect}"), context.Diagnostics);
        }
    }

    private static async Task<Document> CreateAsync(Document original, TextSpan span, string name,
        string baseName, CancellationToken cancellationToken)
    {
        var document = original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        // A saved action must not act on a different token after intervening edits.
        if (!(await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ContentEquals(
                await document.GetTextAsync(cancellationToken).ConfigureAwait(false)))
            return document;
        var state = await GetStateAsync(document, span, cancellationToken).ConfigureAwait(false);
        if (state is null || state.Name != name)
            return document;
        var declaration = SyntaxFactory.ClassDeclaration(name)
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.PublicKeyword), SyntaxFactory.Token(SyntaxKind.SealedKeyword))
            .AddBaseListTypes(SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName("global::Raun." + baseName)))
            .WithAdditionalAnnotations(Formatter.Annotation);
        SyntaxNode root = state.Root;
        var ns = state.Attribute.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
        root = ns is null
            ? ((CompilationUnitSyntax)root).AddMembers(declaration)
            : root.ReplaceNode(ns, ns.AddMembers(declaration));
        var changed = document.WithSyntaxRoot(root);
        var model = await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        var oldErrors = state.Model.Compilation.GetDiagnostics(cancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .GroupBy(d => (d.Id, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))
            .ToDictionary(g => g.Key, g => g.Count());
        var introducesErrors = model!.Compilation.GetDiagnostics(cancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .GroupBy(d => (d.Id, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))
            .Any(g => !oldErrors.TryGetValue(g.Key, out var count) || g.Count() > count);
        return introducesErrors ? document : changed;
    }

    private static async Task<ActionState?> GetStateAsync(Document document, TextSpan span,
        CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return null;
        var attribute = root.FindNode(span).FirstAncestorOrSelf<AttributeSyntax>();
        if (attribute?.Name is not IdentifierNameSyntax identifier
            || attribute.ArgumentList is { Arguments.Count: > 0 }
            || attribute.Parent is not AttributeListSyntax { Target.Identifier.RawKind: (int)SyntaxKind.ReturnKeyword }
            || attribute.Parent.Parent is not MethodDeclarationSyntax method)
            return null;
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model is null || model.GetSymbolInfo(attribute, cancellationToken).Symbol is not null
            || model.GetDeclaredSymbol(method, cancellationToken) is not IMethodSymbol
                { ReturnsVoid: false, IsStatic: false, DeclaredAccessibility: Accessibility.Public } methodSymbol)
            return null;
        var phase = model.Compilation.GetTypeByMetadataName("Raun.Phase");
        if (phase is null || !IsDerivedFrom(methodSymbol.ContainingType, phase))
            return null;
        var name = identifier.Identifier.ValueText;
        // An explicitly suffixed usage needs an actual suffixed type; never create a peer container.
        if (name.EndsWith("Attribute", StringComparison.Ordinal) || !SyntaxFacts.IsValidIdentifier(name))
            return null;
        if (model.LookupNamespacesAndTypes(attribute.SpanStart, name: name).Length != 0
            || model.LookupNamespacesAndTypes(attribute.SpanStart, name: name + "Attribute").Length != 0
            || methodSymbol.ContainingNamespace.GetMembers(name).Any())
            return null;
        return new ActionState(root, attribute, model, name);
    }

    private static bool IsDerivedFrom(INamedTypeSymbol type, INamedTypeSymbol expected)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current, expected))
                return true;
        return false;
    }

    private sealed class ActionState(SyntaxNode root, AttributeSyntax attribute, SemanticModel model, string name)
    {
        internal SyntaxNode Root { get; } = root;
        internal AttributeSyntax Attribute { get; } = attribute;
        internal SemanticModel Model { get; } = model;
        internal string Name { get; } = name;
    }
}


