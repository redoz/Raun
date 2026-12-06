using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>Marks both exits of the condition of an <c>if</c> without an <c>else</c>.</summary>
internal sealed class IfRewrite : IBranchRewrite
{
    public IEnumerable<SourceEdit> Edits(SourceFile file)
    {
        foreach (var decision in file.Editable<IfStatementSyntax>())
        {
            if (decision.Else is not null || file.Model.GetConstantValue(decision.Condition).HasValue) { continue; }
            var body = decision.Statement.Span;
            var open = new ProbeWriter(file).Scaffold("{").Edge(decision.IfKeyword, 0);
            var close = new ProbeWriter(file).Scaffold("} else {").Edge(decision.IfKeyword, 1).Scaffold("}");
            yield return new(EditKind.Wrap, [new(new TextSpan(body.Start, 0), open.ToString()), new(new TextSpan(body.End, 0), close.ToString())], []);
        }
    }
}
