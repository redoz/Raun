using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Raun.Generator;
using Raun.Generator.Analysis;

namespace Raun.CodeFixes;

internal sealed class ResourceBindingState(Document document, MethodDeclarationSyntax syntax, IMethodSymbol method,
    Compilation compilation, ResourceActionInfo owner, string source, IReadOnlyList<ResourceRoleCandidates> missing, bool rawSource)
{
    internal Document Document { get; } = document;
    internal MethodDeclarationSyntax Syntax { get; } = syntax;
    internal IMethodSymbol Method { get; } = method;
    internal Compilation Compilation { get; } = compilation;
    internal ResourceActionInfo Owner { get; } = owner;
    internal string Source { get; } = source;
    internal IReadOnlyList<ResourceRoleCandidates> Missing { get; } = missing;
    internal bool RawSource { get; } = rawSource;

    internal static async Task<ResourceBindingState?> ReadAsync(Document document, TextSpan span,
        string ownerId, string source, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
        var syntax = root.FindNode(span).FirstAncestorOrSelf<MethodDeclarationSyntax>();
        var model = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        if (syntax is null || model.GetDeclaredSymbol(syntax, cancellationToken) is not IMethodSymbol method
            || !ResourceEditSafety.IsStepMethod(method, model.Compilation)
            || DocumentationCommentId.GetFirstSymbolForDeclarationId(ownerId, model.Compilation) is not INamedTypeSymbol type
            || !ResourceCodeModel.TryGetAction(model.Compilation, type, out var owner))
            return null;
        // The analyzer decides which bindings are missing; the editor does not duplicate normalization.
        var diagnostics = await model.Compilation.WithAnalyzers([new ScenarioAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
        var names = diagnostics.Where(d => d.Id == "RAUN036" && syntax.Span.Contains(d.Location.SourceSpan)
                && d.Location.SourceTree == syntax.SyntaxTree
                && d.Properties.TryGetValue("Raun.OwnerId", out var id) && id == ownerId
                && d.Properties.TryGetValue("Raun.Source", out var target) && target == source)
            .Select(d => d.Properties["Raun.RoleName"]).ToArray();
        var missing = new List<ResourceRoleCandidates>();
        foreach (var role in owner!.Roles.Where(role => names.Contains(role.Name)))
        {
            var candidates = method.Parameters.Where(parameter => parameter.Name != source
                && !HasLink(parameter, model.Compilation)
                && ResourceCodeModel.TryGetParameter(model.Compilation, parameter, out var value)
                && SymbolEqualityComparer.Default.Equals(value!.CanonicalType, role.CanonicalType)
                && ResourceCodeModel.GetParameterAction(model.Compilation, parameter, out _) != ResourceActionBindingStatus.Invalid).ToArray();
            missing.Add(new ResourceRoleCandidates(role, candidates));
        }
        var attributes = method.GetAttributes().Concat(method.GetReturnTypeAttributes())
            .Concat(method.Parameters.SelectMany(parameter => parameter.GetAttributes()));
        var applications = attributes.Count(attribute => attribute.AttributeClass is { } applied && IsDerivedFrom(applied, type));
        return missing.Count == 0 ? null : new ResourceBindingState(document, syntax, method, model.Compilation, owner, source, missing, applications > 1);
    }

    private static bool IsDerivedFrom(INamedTypeSymbol actual, INamedTypeSymbol expected)
    {
        for (var type = actual; type is not null; type = type.BaseType)
            if (SymbolEqualityComparer.Default.Equals(type, expected))
                return true;
        return false;
    }

    private static bool HasLink(IParameterSymbol parameter, Compilation compilation)
    {
        var raw = compilation.GetTypeByMetadataName("Raun.LinkAttribute`1");
        var marker = compilation.GetTypeByMetadataName("Raun.ResourceLinkAttribute`2");
        return parameter.GetAttributes().Any(attribute =>
        {
            for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
                if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, raw)
                    || SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, marker))
                    return true;
            return false;
        });
    }
}

internal sealed class ResourceRoleCandidates(ResourceRoleInfo role, IReadOnlyList<IParameterSymbol> candidates)
{
    internal ResourceRoleInfo Role { get; } = role;
    internal IReadOnlyList<IParameterSymbol> Candidates { get; } = candidates;
}
