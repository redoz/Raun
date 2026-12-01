using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Raun.Generator.Lowering;

namespace Raun.Generator;

/// <summary>One placeholder of a <c>[StepName]</c> template: the text between its braces, and the
/// index in the template where that text starts.</summary>
public readonly record struct StepNamePlaceholder(string Text, int Start);

/// <summary>Shares <c>[StepName]</c> placeholder binding between the generator, analyzers, and editor actions.</summary>
public static class StepNameModel
{
    /// <summary>
    /// The placeholders of <paramref name="template"/>, in order, with the same text the analyzer
    /// reports for them. Empty for a template that is not C# interpolation content, which the
    /// analyzer reports whole.
    /// </summary>
    public static IReadOnlyList<StepNamePlaceholder> Placeholders(string template)
    {
        var placeholders = new List<StepNamePlaceholder>();
        var parsed = TemplateInterpolation.Read(template, out var source);
        if (parsed is null)
        {
            return placeholders;
        }

        // The parsed source is $@"template" with every quote doubled; map its offsets back.
        var templateIndex = new int[source.Length + 1];
        for (int t = 0, s = 3; t <= template.Length; t++)
        {
            templateIndex[s] = t;
            if (t < template.Length && template[t] == '"')
            {
                templateIndex[s + 1] = t;
                s += 2;
            }
            else
            {
                s++;
            }
        }

        foreach (var part in parsed.Contents)
        {
            if (part is InterpolationSyntax hole)
            {
                var start = templateIndex[hole.Span.Start + 1];
                var end = templateIndex[hole.Span.End - 1];
                placeholders.Add(new StepNamePlaceholder(template.Substring(start, end - start), start));
            }
        }

        return placeholders;
    }

    /// <summary>Whether <paramref name="placeholder"/> binds against <paramref name="method"/> exactly as
    /// the generator renders it; otherwise <paramref name="reason"/> is what RAUN008 says.</summary>
    public static bool TryBind(IMethodSymbol method, string placeholder, out string reason)
        => PlaceholderPath.TryBind(method, placeholder, out _, out reason);
}
