using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Raun.CodeFixes;

/// <summary>Applies a selected parameter representation without inventing values at its callers.</summary>
internal static class ResourceParameterEdits
{
    internal const string ChangedMethodAnnotation = "Raun.AddResourceParameter";
    internal static async Task<Document> AddAsync(Document document, TextSpan methodSpan, string preferredName,
        string valueType, string markerType, string? keyResourceType, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return document;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root?.FindNode(methodSpan) is not MethodDeclarationSyntax method
            || model?.GetDeclaredSymbol(method, cancellationToken) is not IMethodSymbol symbol)
            return document;
        if (symbol.ContainingType.AllInterfaces.SelectMany(type => type.GetMembers()).OfType<IMethodSymbol>()
            .Any(member => SymbolEqualityComparer.Default.Equals(
                symbol.ContainingType.FindImplementationForInterfaceMember(member), symbol)))
            return document;
        var name = preferredName;
        var suffix = 2;
        var usedNames = method.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken))
            .Select(t => t.ValueText).ToImmutableHashSet(StringComparer.Ordinal);
        while (usedNames.Contains(name))
            name = preferredName + (suffix++).ToString(CultureInfo.InvariantCulture);
        var parameter = SyntaxFactory.Parameter(SyntaxFactory.Identifier(Escape(name)))
            .WithType(SyntaxFactory.ParseTypeName(valueType))
            .AddAttributeLists(SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.Attribute(SyntaxFactory.ParseName(markerType)))));
        if (keyResourceType is not null)
            parameter = parameter.AddAttributeLists(SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.Attribute(SyntaxFactory.ParseName($"global::Raun.ResourceKeyAttribute<{keyResourceType}>")))));
        var insertionIndex = method.ParameterList.Parameters.Count;
        for (var i = 0; i < method.ParameterList.Parameters.Count; i++)
        {
            var existing = method.ParameterList.Parameters[i];
            if (existing.Default is not null || existing.Modifiers.Any(SyntaxKind.ParamsKeyword)
                || (i == method.ParameterList.Parameters.Count - 1
                    && SymbolEqualityComparer.Default.Equals(symbol.Parameters[i].Type,
                        model.Compilation.GetTypeByMetadataName("System.Threading.CancellationToken"))))
            {
                insertionIndex = i;
                break;
            }
        }

        var solution = document.Project.Solution;
        var references = await SymbolFinder.FindReferencesAsync(symbol, solution, cancellationToken).ConfigureAwait(false);
        var calls = new Dictionary<DocumentId, Dictionary<TextSpan, IInvocationOperation>>();
        foreach (var reference in references.SelectMany(r => r.Locations))
        {
            var caller = reference.Document;
            if (solution.GetDocument(caller.Id) is null || !await ResourceEditSafety.IsEditableAsync(caller, cancellationToken).ConfigureAwait(false))
                return document;
            var callerRoot = await caller.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var invocation = callerRoot?.FindNode(reference.Location.SourceSpan).FirstAncestorOrSelf<InvocationExpressionSyntax>();
            if (invocation is null)
                return document; // Method groups can silently rebind to another overload.
            var callerModel = await caller.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            var callerOperation = callerModel?.GetOperation(invocation, cancellationToken);
            if (callerOperation is INameOfOperation)
                continue;
            if (callerOperation is not IInvocationOperation operation
                || !SymbolEqualityComparer.Default.Equals(operation.TargetMethod.OriginalDefinition, symbol.OriginalDefinition))
                return document;
            var rewritten = NameExistingArguments(invocation, operation);
            if (rewritten is null)
                return document;
            if (!calls.TryGetValue(caller.Id, out var bySpan))
            {
                bySpan = [];
                calls.Add(caller.Id, bySpan);
            }
            bySpan[invocation.Span] = operation;
        }

        var methodAnnotation = new SyntaxAnnotation(ChangedMethodAnnotation, symbol.GetDocumentationCommentId());
        var callAnnotation = new SyntaxAnnotation();
        foreach (var id in calls.Keys.Concat([document.Id]).Distinct())
        {
            var current = solution.GetDocument(id)!;
            var currentRoot = (await current.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            if (id == document.Id)
            {
                var currentMethod = currentRoot.FindNode(methodSpan);
                currentRoot = currentRoot.ReplaceNode(currentMethod, currentMethod.WithAdditionalAnnotations(methodAnnotation));
            }
            if (calls.TryGetValue(id, out var replacements))
            {
                var invocations = currentRoot.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(node => replacements.ContainsKey(node.Span));
                currentRoot = currentRoot.ReplaceNodes(invocations, (original, rewritten) => NameExistingArguments(rewritten, replacements[original.Span])!.WithAdditionalAnnotations(callAnnotation));
            }
            if (id == document.Id)
            {
                var currentMethod = currentRoot.GetAnnotatedNodes(methodAnnotation).OfType<MethodDeclarationSyntax>().Single();
                currentRoot = currentRoot.ReplaceNode(currentMethod, currentMethod.WithParameterList(
                    currentMethod.ParameterList.WithParameters(currentMethod.ParameterList.Parameters.Insert(insertionIndex, parameter)))
                    .WithAdditionalAnnotations(Formatter.Annotation));
            }
            solution = solution.WithDocumentSyntaxRoot(id, currentRoot);
        }
        var changedDocument = solution.GetDocument(document.Id)!;
        var changedRoot = (await changedDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
        var changedModel = (await changedDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        var changedMethod = changedRoot.GetAnnotatedNodes(methodAnnotation).OfType<MethodDeclarationSyntax>().Single();
        var changedSymbol = changedModel.GetDeclaredSymbol(changedMethod, cancellationToken)!;
        foreach (var id in calls.Keys)
        {
            var caller = solution.GetDocument(id)!;
            var callerRoot = (await caller.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            var callerModel = (await caller.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
            foreach (var invocation in callerRoot.GetAnnotatedNodes(callAnnotation))
            {
                if (callerModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol rebound
                    && (rebound.OriginalDefinition.GetDocumentationCommentId() != changedSymbol.GetDocumentationCommentId()
                        || !rebound.ContainingAssembly.Identity.Equals(changedSymbol.ContainingAssembly.Identity)))
                    return document;
            }
        }
        return changedDocument;
    }

    private static InvocationExpressionSyntax? NameExistingArguments(InvocationExpressionSyntax invocation, IInvocationOperation operation)
    {
        var arguments = new List<(ArgumentSyntax Node, int SourceIndex)>();
        var original = (InvocationExpressionSyntax)operation.Syntax;
        foreach (var argument in operation.Arguments)
        {
            if (argument.ArgumentKind == ArgumentKind.DefaultValue)
                continue;
            var parameter = argument.Parameter;
            if (parameter is null)
                return null;
            if (argument.ArgumentKind == ArgumentKind.ParamArray)
            {
                if (argument.Value is not IArrayCreationOperation { Initializer: { } initializer }
                    || SyntaxFactory.ParseTypeName(parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)) is not ArrayTypeSyntax type)
                    return null;
                if (initializer.ElementValues.Length == 0)
                    continue;
                var firstSpan = initializer.ElementValues[0].Syntax.Span;
                var first = -1;
                for (var i = 0; i < original.ArgumentList.Arguments.Count; i++)
                    if (original.ArgumentList.Arguments[i].Expression.Span == firstSpan)
                        first = i;
                if (first < 0)
                    return null;
                var values = invocation.ArgumentList.Arguments.Skip(first).Select(a => a.Expression).ToArray();
                if (values.Length != initializer.ElementValues.Length)
                    return null;
                var separators = invocation.ArgumentList.Arguments.GetSeparators().Skip(first).Take(values.Length - 1);
                var array = SyntaxFactory.ArrayCreationExpression(type)
                    .WithInitializer(SyntaxFactory.InitializerExpression(SyntaxKind.ArrayInitializerExpression,
                        SyntaxFactory.SeparatedList(values, separators)));
                arguments.Add((SyntaxFactory.Argument(array).WithNameColon(
                    SyntaxFactory.NameColon(SyntaxFactory.IdentifierName(Escape(parameter.Name)))), first));
            }
            else if (argument.Syntax is ArgumentSyntax syntax)
            {
                var index = original.ArgumentList.Arguments.IndexOf(syntax);
                if (index < 0)
                    return null;
                var updated = invocation.ArgumentList.Arguments[index];
                arguments.Add((updated.WithNameColon(updated.NameColon ??
                    SyntaxFactory.NameColon(SyntaxFactory.IdentifierName(Escape(parameter.Name)))), index));
            }
            else
                return null;
        }
        var commas = arguments.Take(Math.Max(0, arguments.Count - 1))
            .Select(argument => invocation.ArgumentList.Arguments.GetSeparator(argument.SourceIndex));
        return invocation.WithArgumentList(invocation.ArgumentList.WithArguments(
            SyntaxFactory.SeparatedList(arguments.Select(a => a.Node), commas)))
            .WithAdditionalAnnotations(Formatter.Annotation);
    }
    private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;
}
