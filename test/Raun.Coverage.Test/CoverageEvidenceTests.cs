using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Raun.Coverage.Coverlet;
using Raun.Coverage.Inventory;
using Raun.Coverage.MicrosoftXml;
using Raun.Coverage.Projects;
using Raun.Reporting.Coverage;
using Xunit;

namespace Raun.Coverage.Test;

public sealed class CoverageEvidenceTests
{
    private const string Source = "class C { int M(bool b) { return b ? 1 : 2; } }";

    [Theory]
    [InlineData(@"src\\fixture.cs", true)]
    [InlineData(@"src\other.cs", false)]
    public void Every_lookup_reads_a_path_with_doubled_separators_alike(string recorded, bool same)
    {
        var branch = Branch(@"src\fixture.cs");
        var module = Module(recorded, branch);

        Assert.Equal(same ? EvidenceStatus.Incomplete : EvidenceStatus.Unknown, Evidence.Resolve(branch, new CoverageObservations([module])));
        Assert.Equal(same ? [4L, 0L] : [], Evidence.PathHits(branch, module));
        Assert.Equal(same, new CoverageEvidence([module]).MergedRanges(branch).Length > 0);
    }

    [Fact]
    public void A_path_in_another_case_is_the_same_file_only_on_windows()
    {
        var branch = Branch("fixture.cs");
        var module = Module("FIXTURE.cs", branch);

        Assert.Equal(OperatingSystem.IsWindows() ? [4L, 0L] : [], Evidence.PathHits(branch, module));
        Assert.Equal(OperatingSystem.IsWindows(), new CoverageEvidence([module]).MergedRanges(branch).Length > 0);
    }

    [Fact]
    public void Evidence_of_two_builds_is_not_added_up()
    {
        var branch = Branch("fixture.cs");
        var module = Module("fixture.cs", branch);

        Assert.Empty(new CoverageEvidence([module, module with { Id = "other-build" }]).MergedRanges(branch));
    }

    // Work that grows with the square of the module takes minutes here. The limit only has to tell that
    // from a second or two, on a slow and busy machine; it also ends the wait when the work does not.
    [Fact]
    public async Task A_large_module_is_analysed_in_seconds()
    {
        const int Files = 150, Methods = 25;
        var directory = Directory.CreateTempSubdirectory("raun-large-");
        try
        {
            var text = Enumerable.Range(0, Files).Select(file => LargeFile(file, Methods)).ToArray();
            var trees = text.Select((source, file) => CSharpSyntaxTree.ParseText(
                SourceText.From(source, new UTF8Encoding(false), SourceHashAlgorithm.Sha256), path: Path.Combine(directory.FullName, file + ".cs"))).ToArray();
            var compilation = TestCompilation.Create("").RemoveAllSyntaxTrees().AddSyntaxTrees(trees);
            var output = Path.Combine(directory.FullName, "Fixture.dll");
            using (var assembly = File.Create(output))
            using (var pdb = File.Create(Path.ChangeExtension(output, ".pdb")))
            {
                Assert.True(compilation.Emit(assembly, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
                    cancellationToken: TestContext.Current.CancellationToken).Success);
            }
            var branches = BranchInventoryBuilder.Build(compilation, new CollectorScope(), TestContext.Current.CancellationToken);
            var lines = trees.SelectMany(tree => Enumerable.Range(1, tree.GetText(TestContext.Current.CancellationToken).Lines.Count)
                .Select(line => new CoverageLine(tree.FilePath, line, 1))).ToArray();

            Assert.Equal(Files * Methods * 2, branches.Count);
            await Task.Run(() => Analyse(lines, output, branches), TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        }
        finally
        {
            // Work that missed the limit still has the files open. That must not hide the timeout.
            try { directory.Delete(recursive: true); }
            catch (IOException) { }
        }
    }

    private static void Analyse(CoverageLine[] lines, string output, IReadOnlyList<InventoryBranch> branches)
    {
        var mapped = CoverletPdbMapper.Map(new CoverageModule("", "Fixture.dll", []) { IsCoverlet = true, Lines = lines }, output);
        foreach (var module in new[] { mapped, new CoverageModule(mapped.Id, mapped.Name, mapped.Ranges) })
        {
            var evidence = new CoverageEvidence([module]);
            var facts = branches.Select(branch => (Branch: branch, (BranchCategory?)null, Status: CoverageResolver.Resolve(branch, evidence))).ToArray();
            foreach (var method in facts.GroupBy(fact => fact.Branch.Descriptor.Member))
            {
                Assert.NotEmpty(Assert.Single(CoverageSourceBuilder.Build(method, evidence)).Execution);
            }
        }
    }

    private static string LargeFile(int file, int methods)
    {
        var text = new StringBuilder($"class C{file}\n{{\n");
        for (var method = 0; method < methods; method++)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"int M{method}(int a)\n{{\nvar x = a + 1;\nif (a > 3)\n{{\nx++;\n}}\nelse\n{{\nx--;\n}}\nSystem.Console.WriteLine(x);\nreturn x > 4 ? x : a;\n}}\n");
        }
        return text.Append("}\n").ToString();
    }

    private static InventoryBranch Branch(string path)
    {
        var tree = CSharpSyntaxTree.ParseText(Source, path: path, encoding: new UTF8Encoding(false), cancellationToken: TestContext.Current.CancellationToken);
        var compilation = TestCompilation.Create("").RemoveAllSyntaxTrees().AddSyntaxTrees(tree);
        return Assert.Single(BranchInventoryBuilder.Build(compilation, new CollectorScope(), TestContext.Current.CancellationToken));
    }

    private static CoverageModule Module(string recordedPath, InventoryBranch branch)
    {
        var document = new CoverageSource(recordedPath, "SHA256", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Source))));
        var span = branch.Syntax.GetLocation().GetLineSpan();
        return new CoverageModule("build", "Fixture.dll", [new CoverageRange(document, span.StartLinePosition, span.EndLinePosition, CoverageHit.Partial)])
        {
            IsCoverlet = true,
            Paths = [new CoveragePath(recordedPath, "M", 1, 20, 0, 4), new CoveragePath(recordedPath, "M", 1, 20, 1, 0)],
        };
    }
}
