using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using Raun.Generator;

namespace Raun.CodeFixes;

/// <summary>Binds required roles through explicit, previewable parameter choices.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(BindResourceRolesCodeFixProvider)), Shared]
public sealed class BindResourceRolesCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["RAUN036"];
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];
        if (!diagnostic.Properties.TryGetValue("Raun.OwnerId", out var ownerId) || ownerId is null
            || !diagnostic.Properties.TryGetValue("Raun.Source", out var source) || source is null)
            return;
        var state = await ResourceBindingState.ReadAsync(context.Document, context.Span, ownerId, source, context.CancellationToken).ConfigureAwait(false);
        if (state is null)
            return;
        var unique = Unique(state);
        if (unique.Count > 0)
            Register($"Bind {state.Owner.AttributeType.Name} relationships to parameters", "unique", null, null, false);
        foreach (var missing in state.Missing)
        {
            if (missing.Candidates.Count > 0 && !unique.Any(pair => pair.Role.Name == missing.Role.Name))
                foreach (var parameter in missing.Candidates)
                    Register($"Bind {state.Owner.AttributeType.Name}.{missing.Role.Name} to {parameter.Name}",
                        missing.Role.Name + ":" + parameter.Name, missing.Role.Name, parameter.Name, false);
            else if (missing.Candidates.Count == 0)
            {
                var proposed = await AddAsync(state, missing.Role, context.CancellationToken).ConfigureAwait(false);
                if (ReferenceEquals(proposed, state.Document))
                    continue;
                var references = await SymbolFinder.FindReferencesAsync(state.Method, state.Document.Project.Solution, context.CancellationToken).ConfigureAwait(false);
                var count = references.Sum(reference => reference.Locations.Count());
                var label = KeyOnly(missing.Role) ? $"typed {missing.Role.CanonicalType.Name} key" : missing.Role.ResourceType.Name;
                Register($"Add {label} {ParameterName(missing.Role.Name)} parameter for {state.Owner.AttributeType.Name}.{missing.Role.Name} ({count} references)",
                    missing.Role.Name + ":add", missing.Role.Name, null, true);
            }
        }
        void Register(string title, string key, string? role, string? parameter, bool add)
            => context.RegisterCodeFix(CodeAction.Create(title,
                token => ApplyAsync(context.Document, context.Span, ownerId, source, role, parameter, add, token),
                $"Raun.Bind:{ownerId}:{source}:{key}"), context.Diagnostics);
    }

    private static async Task<Document> ApplyAsync(Document original, TextSpan span, string ownerId, string source,
        string? roleName, string? parameterName, bool add, CancellationToken cancellationToken)
    {
        var document = original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        if (!(await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ContentEquals(
                await document.GetTextAsync(cancellationToken).ConfigureAwait(false)))
            return document;
        var state = await ResourceBindingState.ReadAsync(document, span, ownerId, source, cancellationToken).ConfigureAwait(false);
        if (state is null)
            return document;
        if (add)
        {
            var missing = state.Missing.SingleOrDefault(item => item.Role.Name == roleName);
            return missing is { Candidates.Count: 0 }
                ? await AddAsync(state, missing.Role, cancellationToken).ConfigureAwait(false) : document;
        }
        var selected = Unique(state);
        if (roleName is not null)
        {
            var missing = state.Missing.SingleOrDefault(item => item.Role.Name == roleName);
            var parameter = missing?.Candidates.SingleOrDefault(candidate => candidate.Name == parameterName);
            if (parameter is null)
                return document;
            selected.RemoveAll(pair => pair.Role.Name == roleName);
            selected.Add((missing!.Role, parameter));
        }
        var root = (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
        var edits = selected.ToDictionary(pair => pair.Parameter.DeclaringSyntaxReferences.Single().Span,
            pair => BindingAttributes(state, pair.Role, pair.Parameter));
        var parameters = state.Syntax.ParameterList.Parameters.Where(parameter => edits.ContainsKey(parameter.Span));
        return document.WithSyntaxRoot(root.ReplaceNodes(parameters, (originalParameter, rewritten) =>
            rewritten.AddAttributeLists(edits[originalParameter.Span]).WithAdditionalAnnotations(Formatter.Annotation)));
    }

    private static List<(ResourceRoleInfo Role, IParameterSymbol Parameter)> Unique(ResourceBindingState state)
    {
        var singles = state.Missing.Where(item => item.Candidates.Count == 1).ToArray();
        return singles.Where(item => singles.Count(other => SymbolEqualityComparer.Default.Equals(other.Candidates[0], item.Candidates[0])) == 1)
            .Select(item => (item.Role, item.Candidates[0])).ToList();
    }

    private static AttributeListSyntax[] BindingAttributes(ResourceBindingState state, ResourceRoleInfo role, IParameterSymbol parameter)
    {
        var status = ResourceCodeModel.GetParameterAction(state.Compilation, parameter, out _);
        if (status == ResourceActionBindingStatus.None && !state.RawSource)
            return [AttributeList(TypeName(role.MarkerType))];
        return status == ResourceActionBindingStatus.None
            ? [AttributeList(TypeName(role.ActionType)), RawLink(state, role)] : [RawLink(state, role)];
    }

    private static async Task<Document> AddAsync(ResourceBindingState state, ResourceRoleInfo role, CancellationToken cancellationToken)
    {
        if (state.Method.IsVirtual || state.Method.IsOverride || state.Method.IsAbstract
            || state.Method.PartialDefinitionPart is not null || state.Method.PartialImplementationPart is not null)
            return state.Document;
        var key = KeyOnly(role);
        var document = await ResourceParameterEdits.AddAsync(state.Document, state.Syntax.Span, ParameterName(role.Name),
            key ? "string" : TypeName(role.ResourceType), TypeName(state.RawSource ? role.ActionType : role.MarkerType),
            key ? TypeName(role.CanonicalType) : null, cancellationToken).ConfigureAwait(false);
        if (!state.RawSource || ReferenceEquals(document, state.Document))
            return document;
        var root = (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
        var oldNames = state.Method.Parameters.Select(parameter => parameter.Name).ToArray();
        var method = root.GetAnnotatedNodes(ResourceParameterEdits.ChangedMethodAnnotation).OfType<MethodDeclarationSyntax>()
            .Single(candidate => candidate.GetAnnotations(ResourceParameterEdits.ChangedMethodAnnotation)
                .Any(annotation => annotation.Data == state.Method.GetDocumentationCommentId()));
        var added = method.ParameterList.Parameters.Single(parameter => !oldNames.Contains(parameter.Identifier.ValueText));
        return document.WithSyntaxRoot(root.ReplaceNode(added, added.AddAttributeLists(RawLink(state, role))));
    }

    private static bool KeyOnly(ResourceRoleInfo role) => role.IsIdentityOnly
        && SymbolEqualityComparer.Default.Equals(role.ResourceType, role.CanonicalType);
    private static string ParameterName(string role) => char.ToLowerInvariant(role[0]) + role.Substring(1);
    private static string TypeName(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    private static AttributeListSyntax AttributeList(string type) => SyntaxFactory.AttributeList(
        SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Attribute(SyntaxFactory.ParseName(type))));
    private static AttributeListSyntax RawLink(ResourceBindingState state, ResourceRoleInfo role)
    {
        var source = state.Source == "$return" ? SyntaxFactory.ParseExpression("global::Raun.Subject.Return")
            : SyntaxFactory.ParseExpression("nameof(@" + state.Source + ")");
        var attribute = SyntaxFactory.Attribute(SyntaxFactory.ParseName($"global::Raun.LinkAttribute<{TypeName(state.Owner.AttributeType)}>"))
            .WithArgumentList(SyntaxFactory.AttributeArgumentList(SyntaxFactory.SeparatedList([
                SyntaxFactory.AttributeArgument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(role.Name))),
                SyntaxFactory.AttributeArgument(source).WithNameEquals(SyntaxFactory.NameEquals("Source")),
            ])));
        return SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(attribute));
    }
}
