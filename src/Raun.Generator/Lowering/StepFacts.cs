using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Raun.Generator.Lowering;

/// <summary>One part of a <c>[StepName]</c> title: literal text, or a placeholder and what it binds to.</summary>
internal readonly record struct TitlePart(string Text, PlaceholderPath? Path)
{
    /// <summary>The parameter the part shows, a return placeholder's fallback included.</summary>
    public IParameterSymbol? Parameter => Path?.Parameter ?? Path?.Fallback?.Parameter;
}

/// <summary>
/// What a step method declares, read once per compilation. Every call of a step needs its titles, roles
/// and relationships, and lowering runs for every scenario on every edit, so reading them per call
/// was a large part of what a keystroke cost.
/// </summary>
internal sealed class StepFacts
{
    // Weak on the compilation, so its symbols live no longer than it does. Nullability counts in the key:
    // a Show<string> and a Show<string?> declare parameters of different types.
    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<ISymbol, StepFacts>> Facts = new();

    private StepFacts(IMethodSymbol method, Compilation compilation)
    {
        var templates = AttributeReader.StepTemplates(method).ToList();
        HasTitles = templates.Count > 0;
        Titles = templates.Select(template => Bind(method, template)).OfType<IReadOnlyList<TitlePart>>().ToList();
        ParameterActions = method.Parameters.Select(AttributeReader.ParameterAction).ToList();
        ReturnAction = AttributeReader.ReturnAction(method);

        var relationships = RelationshipReader.Read(method, compilation);
        Relationships = relationships.Relationships;

        // A step in source is the analyzer's to judge, where it is declared.
        ReferencedIssues = method.DeclaringSyntaxReferences.Length > 0
            ? []
            : relationships.Issues.Select(issue => (issue.Id, issue.Subject.Name, issue.Reason))
                .Concat(ResourceRoleMetadata.Validate(method, compilation).Select(problem => (problem.Id, problem.Subject.Name, problem.Reason)))
                .ToList();
    }

    /// <summary>Whether the step declares any <c>[StepName]</c> title.</summary>
    public bool HasTitles { get; }

    /// <summary>The titles every placeholder of which binds, in declaration order.</summary>
    public IReadOnlyList<IReadOnlyList<TitlePart>> Titles { get; }

    /// <summary>Each parameter's resource role, null for a parameter without one.</summary>
    public IReadOnlyList<ResourceRoleMetadata?> ParameterActions { get; }

    public ResourceRoleMetadata? ReturnAction { get; }

    public IReadOnlyList<DeclaredRelationship> Relationships { get; }

    /// <summary>What is wrong with the resource metadata of a step from a referenced assembly.</summary>
    public IReadOnlyList<(string Id, string Subject, string Reason)> ReferencedIssues { get; }

    public static StepFacts Of(IMethodSymbol method, Compilation compilation)
        => Facts.GetValue(compilation, static _ => new(SymbolEqualityComparer.IncludeNullability))
            .GetOrAdd(method, step => new StepFacts((IMethodSymbol)step, compilation));

    private static List<TitlePart>? Bind(IMethodSymbol method, string template)
    {
        var parts = new List<TitlePart>();
        foreach (var token in TemplateTokenizer.Tokenize(template))
        {
            PlaceholderPath? path = null;
            if (token.IsPlaceholder && !PlaceholderPath.TryBind(method, token.Text, out path, out _))
            {
                return null;
            }

            parts.Add(new TitlePart(token.Text, path));
        }

        return parts;
    }
}
