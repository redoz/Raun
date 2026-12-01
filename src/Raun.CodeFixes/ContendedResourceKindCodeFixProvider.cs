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

namespace Raun.CodeFixes;

/// <summary>Gives a contended resource exactly one kind with a usable capacity (RAUN015).</summary>
/// <remarks>
/// With no kind, each kind is its own choice. With several, each one that would be valid on its own can
/// be kept. A single pool that is too small can be set to 1. Kinds declared in another file of a
/// partial type are left alone.
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ContendedResourceKindCodeFixProvider)), Shared]
public sealed class ContendedResourceKindCodeFixProvider : CodeFixProvider
{
    private static readonly string[] Kinds = ["ExclusiveResource", "SharedResource", "PooledResource"];
    private const string Pooled = "PooledResource";
    private const int SuggestedCapacity = 2;

    // Roslyn keeps NavigationAnnotation internal; the IDE puts the caret on a token carrying this kind.
    private const string NavigationKind = "CodeAction_Navigation";

    public override ImmutableArray<string> FixableDiagnosticIds => ["RAUN015"];

    // A kind is a decision about the resource; one choice never applies to another type.
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var state = await GetStateAsync(context.Document, context.Span, context.CancellationToken).ConfigureAwait(false);
        if (state is null)
            return;
        foreach (var (choice, title) in Choices(state))
        {
            context.RegisterCodeFix(CodeAction.Create(title,
                cancellationToken => ApplyAsync(context.Document, context.Span, choice, cancellationToken),
                $"Raun.ContendedKind:{state.Type.GetDocumentationCommentId()}:{choice}"), context.Diagnostics);
        }
    }

    private static IEnumerable<(string Choice, string Title)> Choices(KindState state)
    {
        var name = state.Type.Name;
        if (state.Declared.Length == 0)
        {
            foreach (var kind in Kinds)
                yield return ("add:" + kind, kind == Pooled
                    ? $"Add [{kind}({SuggestedCapacity})] to '{name}'" : $"Add [{kind}] to '{name}'");
            yield break;
        }
        var present = Kinds.Where(kind => state.Declared.Any(declared => declared.Kind == kind)).ToArray();
        if (present.Length > 1 || state.Declared.Length > 1)
        {
            foreach (var kind in present)
                if (kind != Pooled || state.Declared.Where(declared => declared.Kind == Pooled).All(declared => declared.CapacityValid))
                    yield return ("keep:" + kind, $"Keep only [{kind}] on '{name}'");
            yield break;
        }
        if (state.Declared[0] is { Kind: Pooled, CapacityValid: false, Syntax.ArgumentList.Arguments.Count: 1 })
            yield return ("capacity", $"Set the pool capacity of '{name}' to 1");
    }

    private static async Task<Document> ApplyAsync(Document original, TextSpan span, string choice, CancellationToken cancellationToken)
    {
        var document = original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        // A saved action must not act on a different declaration after intervening edits.
        if (!(await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ContentEquals(
                await document.GetTextAsync(cancellationToken).ConfigureAwait(false)))
            return document;
        var state = await GetStateAsync(document, span, cancellationToken).ConfigureAwait(false);
        if (state is null || !Choices(state).Any(candidate => candidate.Choice == choice))
            return document;
        var declaration = state.Declaration;
        MemberDeclarationSyntax edited;
        if (choice.StartsWith("add:", StringComparison.Ordinal))
        {
            var kind = choice.Substring("add:".Length);
            var attribute = SyntaxFactory.Attribute(SyntaxFactory.ParseName($"global::Raun.{kind}Attribute"))
                .WithAdditionalAnnotations(Simplifier.Annotation);
            if (kind == Pooled)
                attribute = attribute.WithArgumentList(SyntaxFactory.AttributeArgumentList(SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.AttributeArgument(SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression,
                        SyntaxFactory.Literal(SuggestedCapacity).WithAdditionalAnnotations(new SyntaxAnnotation(NavigationKind)))))));
            edited = AttributeListEdits.Add(declaration, SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(attribute)))
                .WithAdditionalAnnotations(Formatter.Annotation);
        }
        else if (choice.StartsWith("keep:", StringComparison.Ordinal))
        {
            var kind = choice.Substring("keep:".Length);
            var keep = state.Declared.First(declared => declared.Kind == kind).Syntax;
            var remove = state.Declared.Select(declared => declared.Syntax).Where(syntax => syntax != keep).ToImmutableHashSet();
            edited = WithoutAttributes(declaration, remove);
        }
        else
        {
            var argument = state.Declared[0].Syntax.ArgumentList!.Arguments[0];
            edited = declaration.ReplaceNode(argument.Expression, SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(1)).WithTriviaFrom(argument.Expression));
        }
        var changed = document.WithSyntaxRoot(state.Root.ReplaceNode(declaration, edited));
        var model = await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        return ResourceEditSafety.IntroducesCompilerErrors(state.Model.Compilation, model!.Compilation, cancellationToken)
            ? document : changed;
    }

    // Drops the attributes, and any list they leave empty, moving that list's comments to what follows.
    private static MemberDeclarationSyntax WithoutAttributes(MemberDeclarationSyntax declaration, ImmutableHashSet<AttributeSyntax> remove)
    {
        var lists = new List<AttributeListSyntax>();
        var carried = SyntaxFactory.TriviaList();
        foreach (var list in declaration.AttributeLists)
        {
            var attributes = list.Attributes;
            foreach (var attribute in list.Attributes.Reverse().Where(remove.Contains))
                attributes = attributes.Remove(attribute);
            if (attributes.Count == 0)
            {
                // What follows already has its own indentation; carry the comments, not the list's.
                carried = carried.AddRange(WithoutIndentation(list.GetLeadingTrivia()));
                continue;
            }
            var kept = list.WithAttributes(attributes);
            lists.Add(kept.WithLeadingTrivia(carried.AddRange(kept.GetLeadingTrivia())));
            carried = SyntaxFactory.TriviaList();
        }
        var result = declaration.WithAttributeLists(SyntaxFactory.List(lists));
        if (carried.Count == 0)
            return result;
        var first = result.GetFirstToken();
        return result.ReplaceToken(first, first.WithLeadingTrivia(carried.AddRange(first.LeadingTrivia)));
    }

    private static IEnumerable<SyntaxTrivia> WithoutIndentation(SyntaxTriviaList trivia)
    {
        var count = trivia.Count;
        while (count > 0 && trivia[count - 1].IsKind(SyntaxKind.WhitespaceTrivia))
            count--;
        return trivia.Take(count);
    }

    private static async Task<KindState?> GetStateAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root?.FindNode(span).FirstAncestorOrSelf<BaseTypeDeclarationSyntax>() is not { } declaration
            || !declaration.Identifier.Span.IntersectsWith(span)
            || model?.GetDeclaredSymbol(declaration, cancellationToken) is not INamedTypeSymbol type
            || !type.AllInterfaces.Any(i => i.Name == "IContendedResource" && i.ContainingNamespace.ToDisplayString() == "Raun"))
            return null;
        var declared = ImmutableArray.CreateBuilder<DeclaredKind>();
        foreach (var attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass is not { } cls || cls.ContainingNamespace.ToDisplayString() != "Raun"
                || !cls.Name.EndsWith("Attribute", StringComparison.Ordinal)
                || Array.IndexOf(Kinds, cls.Name.Substring(0, cls.Name.Length - "Attribute".Length)) < 0)
                continue;
            // A kind in another part of a partial type is not ours to edit from here.
            if (attribute.ApplicationSyntaxReference is not { } reference || reference.SyntaxTree != root.SyntaxTree
                || root.FindNode(reference.Span) is not AttributeSyntax syntax || !declaration.Span.Contains(syntax.Span))
                return null;
            var kind = cls.Name.Substring(0, cls.Name.Length - "Attribute".Length);
            var capacityValid = kind != Pooled
                || attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is int capacity && capacity >= 1;
            declared.Add(new DeclaredKind(kind, syntax, capacityValid));
        }
        return new KindState(root, model, declaration, type, declared.ToImmutable());
    }

    private sealed class DeclaredKind(string kind, AttributeSyntax syntax, bool capacityValid)
    {
        internal string Kind { get; } = kind;
        internal AttributeSyntax Syntax { get; } = syntax;
        internal bool CapacityValid { get; } = capacityValid;
    }

    private sealed class KindState(SyntaxNode root, SemanticModel model, BaseTypeDeclarationSyntax declaration,
        INamedTypeSymbol type, ImmutableArray<DeclaredKind> declared)
    {
        internal SyntaxNode Root { get; } = root;
        internal SemanticModel Model { get; } = model;
        internal BaseTypeDeclarationSyntax Declaration { get; } = declaration;
        internal INamedTypeSymbol Type { get; } = type;
        internal ImmutableArray<DeclaredKind> Declared { get; } = declared;
    }
}
