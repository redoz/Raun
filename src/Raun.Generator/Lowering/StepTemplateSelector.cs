using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Raun.Generator.Lowering;

/// <summary>Chooses a title whose placeholder roots were explicitly supplied at this call.</summary>
internal static class StepTemplateSelector
{
    /// <summary>The eligible title that shows the most parameters, or null when none is. A return value
    /// is available on completion; its discovery fallback, if any, still requires an explicit argument,
    /// just like a normal parameter path.</summary>
    public static IReadOnlyList<TitlePart>? Select(StepFacts step, SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        IReadOnlyList<TitlePart>? best = null;
        var bestCount = -1;
        foreach (var title in step.Titles)
        {
            var parameters = new HashSet<string>();
            var eligible = title.All(part =>
            {
                if (part.Parameter is not { } parameter)
                {
                    return true;
                }

                parameters.Add(parameter.Name);
                return CallArguments.IndexOf(arguments, parameter.Name, parameter.Ordinal) >= 0;
            });
            if (eligible && parameters.Count > bestCount)
            {
                best = title;
                bestCount = parameters.Count;
            }
        }

        return best;
    }
}
