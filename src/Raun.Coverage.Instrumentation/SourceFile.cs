using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>One source file being rewritten, with everything the rewrites share.</summary>
internal sealed class SourceFile
{
    private const string Sha256Guid = "{8829d00f-11b8-4213-878b-770e8597ac16}";

    public SourceFile(SyntaxTree tree, SemanticModel model, IEnumerable<TextSpan> errors)
    {
        Root = tree.GetRoot();
        Model = model;
        Text = tree.GetText();
        // Directive paths are not C# string literals: a backslash is literal.
        PathLiteral = "\"" + tree.FilePath + "\"";
        EdgesLiteral = "\"" + tree.FilePath + ProbeContract.EdgeDocumentSuffix + "\"";
        // Two assemblies can compile the same linked file and see each other's internals.
        Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(model.Compilation.AssemblyName + "|" + tree.FilePath)));
        ProbeType = "__RaunProbes_" + Id;
        Eligibility = new Eligibility(Root, model, errors);
        Operators = new OperatorProbes(this);
        var checksum = Convert.ToHexString(Text.GetChecksum().AsSpan());
        Checksums = string.Concat(new[] { PathLiteral, EdgesLiteral, ScaffoldLiteral }.Select(document => $"#pragma checksum {document} \"{Sha256Guid}\" \"{checksum}\"\n"));
    }

    public SyntaxNode Root { get; }
    public SemanticModel Model { get; }
    public SourceText Text { get; }
    public string Id { get; }
    public string ProbeType { get; }
    public string PathLiteral { get; }
    public string EdgesLiteral { get; }

    /// <summary>
    /// Maps the plumbing of the probe class to a document of its own, which nothing reads. The span form is needed:
    /// the compiler opens the file of a plain #line directive when it embeds sources, and this one does not exist.
    /// </summary>
    public string ScaffoldDirective => "#line (1, 1) - (1, 1) 1 " + ScaffoldLiteral;

    private string ScaffoldLiteral => "\"" + Root.SyntaxTree.FilePath + ".raun-probes\"";

    public string Checksums { get; }
    public Eligibility Eligibility { get; }
    public OperatorProbes Operators { get; }

    /// <summary>The nodes of a kind that a rewrite may replace or insert text into.</summary>
    public IEnumerable<T> Editable<T>() where T : SyntaxNode => Root.DescendantNodes().OfType<T>().Where(Eligibility.CanEdit);
}
