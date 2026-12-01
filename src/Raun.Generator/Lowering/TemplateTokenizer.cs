using System.Collections.Generic;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Raun.Generator.Lowering;

/// <summary>Splits authored C# interpolation content into decoded literals and placeholder text.</summary>
internal static class TemplateTokenizer
{
    /// <summary>One part of a template. <paramref name="Start"/> is the index in the template where a
    /// placeholder's text (between its braces) or a literal's text begins; -1 for the single token of
    /// a template that is not interpolation content, which stands whole as one placeholder.</summary>
    public readonly record struct Token(string Text, bool IsPlaceholder, int Start);

    public static List<Token> Tokenize(string template)
    {
        var parsed = TemplateInterpolation.Read(template, out var source);
        if (parsed is null) return new List<Token> { new(template, true, -1) };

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

        var tokens = new List<Token>();
        foreach (var part in parsed.Contents)
        {
            if (part is InterpolatedStringTextSyntax literal)
                tokens.Add(new Token(literal.TextToken.ValueText.Replace("{{", "{").Replace("}}", "}"), false, templateIndex[literal.Span.Start]));
            else if (part is InterpolationSyntax hole)
                tokens.Add(new Token(source.Substring(hole.Span.Start + 1, hole.Span.Length - 2).Replace("\"\"", "\""), true, templateIndex[hole.Span.Start + 1]));
        }
        return tokens;
    }
}
