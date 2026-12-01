using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Raun.Generator;

namespace Raun.CodeFixes;

/// <summary>
/// RAUN008: a <c>[StepName]</c> placeholder whose name is no parameter gets one action per name that
/// would bind in its place — each parameter, and <c>$return</c> — closest spelling first. Only the name
/// changes: a member path, alignment, or format after it stays, and a name is offered only when the
/// whole placeholder then binds as the generator renders it. Every hole the same diagnostic reports
/// is renamed together. Refused where the name is not what fails (a member path, <c>$return</c> on a
/// non-generic task), and where the template is not a literal whose text is its value (a constant,
/// an escape sequence, a multi-line raw string), so no edit can land on the wrong characters.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(BindPlaceholderCodeFixProvider)), Shared]
public sealed class BindPlaceholderCodeFixProvider : CodeFixProvider
{
    private const string Return = "$return";

    public override ImmutableArray<string> FixableDiagnosticIds => ["RAUN008"];

    // Each action is one explicitly chosen name for one placeholder; there is nothing to batch.
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            var state = await GetStateAsync(context.Document, context.Span, diagnostic, context.CancellationToken).ConfigureAwait(false);
            if (state is null)
                continue;
            foreach (var candidate in state.Candidates)
            {
                context.RegisterCodeFix(CodeAction.Create($"Use {{{candidate.Placeholder.Trim()}}}",
                    cancellationToken => ApplyAsync(context.Document, context.Span, diagnostic, state.Placeholder, candidate.Name, cancellationToken),
                    $"Raun.BindPlaceholder:{state.Placeholder}:{candidate.Name}"), diagnostic);
            }
        }
    }

    private static async Task<Document> ApplyAsync(Document original, TextSpan span, Diagnostic diagnostic,
        string placeholder, string name, CancellationToken cancellationToken)
    {
        var document = await SavedActionDocument.CurrentAsync(original, cancellationToken).ConfigureAwait(false);
        if (document is null)
            return original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        var state = await GetStateAsync(document, span, diagnostic, cancellationToken).ConfigureAwait(false);
        if (state is null || state.Placeholder != placeholder || !state.Candidates.Any(candidate => candidate.Name == name))
            return document;
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        return document.WithText(text.WithChanges(state.Names.Select(hole => new TextChange(hole, name))));
    }

    private static async Task<PlaceholderState?> GetStateAsync(Document document, TextSpan span, Diagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root?.FindNode(span).FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method
            || !method.Identifier.Span.Contains(span))
            return null;
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model?.GetDeclaredSymbol(method, cancellationToken) is not IMethodSymbol symbol)
            return null;

        // The IDE rebuilds a diagnostic from its formatted message, so the hole is read from the
        // properties the analyzer reported, never matched against the descriptor's format.
        if (!diagnostic.Properties.TryGetValue(StepNameModel.PlaceholderProperty, out var placeholder) || placeholder is null
            || !diagnostic.Properties.TryGetValue(StepNameModel.PlaceholderStartProperty, out var startText)
            || !int.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out var reportedStart)
            || NameOf(placeholder) is not { } name
            || symbol.Parameters.Any(parameter => parameter.Name == name.Value))
            return null;

        var holes = new List<TextSpan>();
        var reportedFound = false;
        foreach (var attribute in method.AttributeLists.SelectMany(list => list.Attributes))
        {
            if (model.GetSymbolInfo(attribute, cancellationToken).Symbol?.ContainingType is not { Name: "StepNameAttribute" } type
                || type.ContainingNamespace.ToDisplayString() != "Raun"
                || TemplateArgument(attribute) is not { } argument
                || model.GetConstantValue(argument.Expression, cancellationToken).Value is not string template)
                continue;
            // Every hole with the reported text is the same mistake; each is renamed at its own offsets.
            var reported = StepNameModel.Placeholders(template).Where(hole => hole.Text == placeholder).ToArray();
            if (reported.Length == 0)
                continue;
            if (argument.Expression is not LiteralExpressionSyntax literal || ValueOffset(literal.Token) is not { } offset)
                return null;
            foreach (var hole in reported)
            {
                if (NameOf(hole.Text) is not { } holeName)
                    return null;
                reportedFound |= hole.Start == reportedStart;
                holes.Add(new TextSpan(literal.Token.SpanStart + offset + hole.Start + holeName.Start, holeName.Length));
            }
        }
        if (!reportedFound)
            return null;

        var candidates = symbol.Parameters
            .Select((parameter, order) => (Name: Spell(parameter.Name), Value: parameter.Name, Order: order))
            .Append((Name: Return, Value: "return", Order: int.MaxValue))
            .Select(candidate => (candidate.Name, candidate.Order, Distance: Distance(name.Value, candidate.Value),
                Placeholder: placeholder.Substring(0, name.Start) + candidate.Name + placeholder.Substring(name.Start + name.Length)))
            .Where(candidate => StepNameModel.TryBind(symbol, candidate.Placeholder, out _))
            .OrderBy(candidate => candidate.Distance).ThenBy(candidate => candidate.Order)
            .Select(candidate => new Candidate(candidate.Name, candidate.Placeholder))
            .ToArray();
        return candidates.Length == 0 ? null : new PlaceholderState(placeholder, candidates, holes);
    }

    /// <summary>The template argument: the first positional one, or one named <c>template:</c>.</summary>
    private static AttributeArgumentSyntax? TemplateArgument(AttributeSyntax attribute)
        => attribute.ArgumentList?.Arguments.FirstOrDefault(argument => argument.NameEquals is null
            && (argument.NameColon is null || argument.NameColon.Name.Identifier.ValueText == "template"));

    /// <summary>Where a string literal's value starts in its text, or null when the text is not the
    /// value verbatim (an escape sequence, a doubled quote, a multi-line raw string).</summary>
    private static int? ValueOffset(SyntaxToken token)
    {
        var text = token.Text;
        var value = token.ValueText;
        int offset;
        if (token.IsKind(SyntaxKind.StringLiteralToken))
            offset = text.StartsWith("@", StringComparison.Ordinal) ? 2 : 1;
        else if (token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken))
            offset = text.Length - text.TrimStart('"').Length;
        else
            return null;
        return offset + value.Length <= text.Length && string.CompareOrdinal(text, offset, value, 0, value.Length) == 0
            ? offset : null;
    }

    /// <summary>The name a placeholder starts at: its start, length, and value; null for <c>$return</c>
    /// or anything that is not an identifier.</summary>
    private static (int Start, int Length, string Value)? NameOf(string placeholder)
    {
        var start = 0;
        while (start < placeholder.Length && char.IsWhiteSpace(placeholder[start]))
            start++;
        var end = start < placeholder.Length && placeholder[start] == '@' ? start + 1 : start;
        if (end >= placeholder.Length || !SyntaxFacts.IsIdentifierStartCharacter(placeholder[end]))
            return null;
        var first = end;
        while (end < placeholder.Length && SyntaxFacts.IsIdentifierPartCharacter(placeholder[end]))
            end++;
        return (start, end - start, placeholder.Substring(first, end - first));
    }

    private static string Spell(string name)
        => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) == SyntaxKind.NameOfKeyword
            ? "@" + name : name;

    private static int Distance(string from, string to)
    {
        var previous = Enumerable.Range(0, to.Length + 1).ToArray();
        for (var i = 1; i <= from.Length; i++)
        {
            var current = new int[to.Length + 1];
            current[0] = i;
            for (var j = 1; j <= to.Length; j++)
            {
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1),
                    previous[j - 1] + (from[i - 1] == to[j - 1] ? 0 : 1));
            }
            previous = current;
        }
        return previous[to.Length];
    }

    private sealed class Candidate(string name, string placeholder)
    {
        internal string Name { get; } = name;
        internal string Placeholder { get; } = placeholder;
    }

    private sealed class PlaceholderState(string placeholder, IReadOnlyList<Candidate> candidates, IReadOnlyList<TextSpan> names)
    {
        internal string Placeholder { get; } = placeholder;
        internal IReadOnlyList<Candidate> Candidates { get; } = candidates;
        internal IReadOnlyList<TextSpan> Names { get; } = names;
    }
}
