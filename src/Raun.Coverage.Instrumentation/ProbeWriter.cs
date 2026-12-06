using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>Builds the replacement text of one edit, or a member of the probe class.</summary>
internal sealed class ProbeWriter(SourceFile file, bool inProbeClass = false)
{
    private readonly StringBuilder _output = new();
    private readonly List<ProbeMember> _members = [];

    public override string ToString() => _output.ToString();

    /// <summary>
    /// Emits code that stands for nothing in the source. In a rewritten file that can only be braces, labels and
    /// declarations without a value: the compiler's statement map ignores <c>#line hidden</c>, and a statement here
    /// would list the rewritten file as a source. The probe class has a document of its own for such statements.
    /// </summary>
    public ProbeWriter Scaffold(string code)
    {
        _output.Append(inProbeClass ? file.ScaffoldDirective : "#line hidden").Append('\n').Append(code).Append('\n');
        return this;
    }

    /// <summary>Adds a member of the probe class that the emitted text calls.</summary>
    public ProbeWriter Uses(ProbeMember member)
    {
        _members.Add(member);
        return this;
    }

    /// <summary>Emits a statement that does nothing but mark one edge of a decision as taken.</summary>
    public ProbeWriter Edge(SyntaxToken token, int edge)
        => Marker(ProbeContract.Edge(token.GetLocation().GetLineSpan().StartLinePosition, edge), file.EdgesLiteral);

    /// <summary>Emits a statement that does nothing but mark an expression as executed.</summary>
    public ProbeWriter Executed(ExpressionSyntax expression) => Marker(expression.GetLocation().GetLineSpan().Span, file.PathLiteral);

    /// <summary>Emits a statement mapped to exactly the given source range.</summary>
    public ProbeWriter Mapped(LinePositionSpan span, string code, int offset = 1)
    {
        Directive(span, offset, file.PathLiteral);
        _output.Append(code).Append('\n');
        return this;
    }

    /// <summary>Emits an original expression, with its operator probes, as part of a new statement mapped to it.</summary>
    public ProbeWriter Expression(ExpressionSyntax expression, string prefix, string suffix)
    {
        var rendered = file.Operators.Render(expression.Span, _members);
        // Text before the offset maps to the whole range. An unchanged expression can start at its own column.
        // One with probes is longer than the original, so it has to map as a whole.
        var offset = rendered == expression.ToString() ? Math.Max(1, prefix.Length) : prefix.Length + 1;
        return Mapped(expression.GetLocation().GetLineSpan().Span, prefix + rendered + suffix, offset);
    }

    /// <summary>Emits an arm as a statement: a throw, or the arm's value after the prefix.</summary>
    public ProbeWriter Arm(ExpressionSyntax arm, string prefix) => Expression(arm, arm is ThrowExpressionSyntax ? "" : prefix, ";");

    public SourceEdit Replace(EditKind kind, TextSpan span) => new(kind, [new(span, ToString())], _members);

    private ProbeWriter Marker(LinePositionSpan span, string document)
    {
        Directive(span, 1, document);
        _output.Append("global::System.GC.KeepAlive(null);\n");
        return this;
    }

    // The directive's positions are 1-based and its end is inclusive.
    private void Directive(LinePositionSpan span, int offset, string document)
        => _output.Append(CultureInfo.InvariantCulture, $"#line ({span.Start.Line + 1}, {span.Start.Character + 1}) - ({span.End.Line + 1}, {span.End.Character}) {offset} {document}\n");
}
