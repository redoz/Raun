using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Raun.Generator.Lowering;

namespace Raun.Generator;

/// <summary>One placeholder of a <c>[StepName]</c> template: the text between its braces, and the
/// index in the template where that text starts.</summary>
public readonly record struct StepNamePlaceholder(string Text, int Start);

/// <summary>Shares <c>[StepName]</c> placeholder binding between the generator, analyzers, and editor actions.</summary>
public static class StepNameModel
{
    /// <summary>RAUN008's property holding the unbound placeholder's text, as <see cref="Placeholders"/> reads it.</summary>
    public const string PlaceholderProperty = "Raun.Placeholder";

    /// <summary>RAUN008's property holding where that text starts in its template; absent when the
    /// template is not interpolation content and is reported whole.</summary>
    public const string PlaceholderStartProperty = "Raun.PlaceholderStart";

    /// <summary>
    /// The placeholders of <paramref name="template"/>, in order, with the same text the analyzer
    /// reports for them. Empty for a template that is not C# interpolation content, which the
    /// analyzer reports whole.
    /// </summary>
    public static IReadOnlyList<StepNamePlaceholder> Placeholders(string template)
        => TemplateTokenizer.Tokenize(template)
            .Where(token => token.IsPlaceholder && token.Start >= 0)
            .Select(token => new StepNamePlaceholder(token.Text, token.Start))
            .ToList();

    /// <summary>Whether <paramref name="placeholder"/> binds against <paramref name="method"/> exactly as
    /// the generator renders it; otherwise <paramref name="reason"/> is what RAUN008 says.</summary>
    public static bool TryBind(IMethodSymbol method, string placeholder, out string reason)
        => PlaceholderPath.TryBind(method, placeholder, out _, out reason);
}
