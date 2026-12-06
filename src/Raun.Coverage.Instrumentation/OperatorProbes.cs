using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>Renders source text with a probe after the left operand of each built-in <c>&amp;&amp;</c> and <c>||</c>.</summary>
internal sealed class OperatorProbes
{
    private readonly SourceFile _file;

    public OperatorProbes(SourceFile file)
    {
        _file = file;
        Sites = file.Editable<BinaryExpressionSyntax>().Where(binary =>
            (binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression))
            && !file.Model.GetConstantValue(binary.Left).HasValue
            && file.Model.GetOperation(binary) is IBinaryOperation
            {
                OperatorMethod: null,
                LeftOperand.Type.SpecialType: SpecialType.System_Boolean,
                RightOperand.Type.SpecialType: SpecialType.System_Boolean,
            }).ToArray();
    }

    public IReadOnlyList<BinaryExpressionSyntax> Sites { get; }

    /// <summary>Returns the text of the span with its probes, and adds the probe methods it calls to the list.</summary>
    public string Render(TextSpan span, List<ProbeMember> members)
    {
        // Literal branches retain flow analysis (e.g. `x is T t && t.Valid`).
        const string Unreachable = " : throw new global::System.InvalidOperationException())";
        var inserts = new List<(int Position, string Code)>();
        foreach (var site in Sites.Where(s => span.Contains(s.Span)))
        {
            var name = "P" + site.OperatorToken.SpanStart.ToString(CultureInfo.InvariantCulture);
            members.Add(new(name, Probe(site, name)));
            var call = "global::" + _file.ProbeType + "." + name;
            var (whenTrue, whenFalse) = site.IsKind(SyntaxKind.LogicalAndExpression) ? ("(true)", "(false)") : ("(false)", "(true)");
            inserts.Add((site.Left.SpanStart, "(("));
            inserts.Add((site.Left.Span.End, ") ? (" + call + whenTrue + " ? true" + Unreachable + " : (" + call + whenFalse + " ? false" + Unreachable + ")"));
        }
        var output = new StringBuilder();
        var position = span.Start;
        foreach (var (next, code) in inserts.OrderBy(i => i.Position))
        {
            output.Append(_file.Text.ToString(TextSpan.FromBounds(position, next))).Append(code);
            position = next;
        }
        return output.Append(_file.Text.ToString(TextSpan.FromBounds(position, span.End))).ToString();
    }

    private string Probe(BinaryExpressionSyntax site, string name)
    {
        var writer = new ProbeWriter(_file, inProbeClass: true).Scaffold($"internal static bool {name}(bool enter) {{\nif (enter) {{").Edge(site.OperatorToken, 0);
        if (ProbeContract.RunsAsAWhole(site.Right)) { writer.Executed(site.Right); }
        return writer.Scaffold("return true;\n}").Edge(site.OperatorToken, 1).Scaffold("return true;\n}").ToString();
    }
}
