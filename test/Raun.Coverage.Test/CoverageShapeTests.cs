using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Raun.Coverage.Coverlet;
using Raun.Coverage.Inventory;
using Raun.Coverage.MicrosoftXml;
using Raun.Coverage.Projects;
using Raun.Reporting.Coverage;
using Xunit;

namespace Raun.Coverage.Test;

/// <summary>
/// What Raun concludes from Microsoft's collector, checked against the collector itself. The CoverageShapes fixture
/// takes the first path of every shape, the second, or both, so what ran is known. A new compiler or collector that
/// changes the meaning of the numbers fails here.
/// </summary>
public sealed partial class CoverageShapeTests
{
    private static readonly string[] Runs = ["first", "second", "both"];

    [Theory]
    [InlineData("Unoptimized", 0)]
    [InlineData("Optimized", 1)]
    public async Task Outcomes_match_the_paths_that_ran(string build, int column)
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = Path.Combine(CoverageEnvironmentProbeTests.FindRoot(), "test", "Fixtures", "CoverageShapes");
        var configuration = typeof(CoverageShapeTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var assembly = Path.Combine(fixture, build, "bin", configuration, "net10.0", $"CoverageShapes.{build}.dll");
        var modules = new List<CoverageModule>();
        foreach (var paths in Runs)
        {
            var module = await CollectAsync(assembly, paths) with { Methods = CoverletPdbMapper.ReadMethods(assembly) };
            Assert.True(ModuleIdentity.Matches(assembly, module));
            modules.Add(module);
        }
        var trees = new[] { "PathShapes.cs", "TrickyShapes.cs" }.Select(name => Parse(Path.Combine(fixture, name), token)).ToArray();
        var compilation = TestCompilation.Create("global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading.Tasks;")
            .AddSyntaxTrees(trees).WithAssemblyName("CoverageShapes." + build);
        Assert.DoesNotContain(compilation.GetDiagnostics(token), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var inventory = BranchInventoryBuilder.Build(compilation, new CollectorScope(), token)
            .ToLookup(branch => (branch.Syntax.SyntaxTree, branch.Descriptor.Location.StartLinePosition.Line));
        var unmarked = inventory.Where(group => !ShapeMarker().IsMatch(group.Key.SyntaxTree.GetText(token).Lines[group.Key.Line].ToString()))
            .Select(group => $"{group.Key.SyntaxTree.FilePath}:{group.Key.Line + 1} ({group.Count()})");
        Assert.Empty(unmarked);
        var runs = modules.Select(module => new CoverageEvidence([module])).ToArray();
        var expressions = new List<InventoryBranch>();
        foreach (var tree in trees)
        {
            var markers = tree.GetText(token).Lines.Select(line => (line.LineNumber, Match: ShapeMarker().Match(line.ToString())))
                .Where(item => item.Match.Success).ToArray();
            Assert.NotEmpty(markers);
            foreach (var (line, marker) in markers)
            {
                var name = marker.Groups["shape"].Value;
                var expected = marker.Groups["expected"].Value.Split(' ')[column].Split(',');
                var branches = inventory[(tree, line)].ToArray();
                Assert.True(expected.Length == branches.Length,
                    $"{tree.FilePath}:{line + 1} {name}: expected {expected.Length} branches, got {branches.Length}");
                for (var i = 0; i < branches.Length; i++)
                {
                    var branch = branches[i];
                    var actual = string.Concat(runs.Select(run => Letter(CoverageOutcome.Of(CoverageResolver.Resolve(branch, run)).Outcome)));
                    Assert.Equal($"{name}: {expected[i]}", $"{name}: {actual}");
                    if (name != "GuardThrow" || branch.Descriptor.Form.ToString() != "If")
                    {
                        Assert.DoesNotContain('C', actual.Take(2));
                    }
                    if (name is "And" or "Or" or "NullCond" or "Ternary") { expressions.Add(branch); }
                }
            }
        }

        Assert.Equal(4, expressions.Count);
        var repeat = await CollectAsync(assembly, "first") with { Methods = modules[0].Methods };
        Assert.True(ModuleIdentity.Matches(assembly, repeat));
        foreach (var (second, expected) in new[] { (repeat, "unknown"), (modules[1], "unknown"), (modules[2], "covered") })
        {
            var combined = new CoverageEvidence([modules[0], second]);
            var previews = CoverageSourceBuilder.Build(expressions.Select(branch =>
                (branch, (BranchCategory?)null, CoverageResolver.Resolve(branch, combined))), combined);
            var reported = previews.SelectMany(source => source.Branches).ToArray();
            Assert.Equal(4, reported.Length);
            Assert.All(reported, branch => Assert.Equal(expected, branch.Outcome));
        }
    }

    private static char Letter(string outcome) => outcome switch { "covered" => 'C', "partial" => 'P', "uncovered" => 'U', _ => '?' };

    private static SyntaxTree Parse(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        return CSharpSyntaxTree.ParseText(SourceText.From(stream, checksumAlgorithm: SourceHashAlgorithm.Sha256), path: path, cancellationToken: token);
    }

    private static async Task<CoverageModule> CollectAsync(string assembly, string paths)
    {
        var results = Directory.CreateTempSubdirectory("raun-shapes-");
        try
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            // Exit code 8: no tests ran, which is right for this host.
            foreach (var argument in new[] { assembly, "--coverage", "--coverage-output-format", "xml", "--coverage-output", "shapes.xml",
                "--results-directory", results.FullName, "--ignore-exit-code", "8" }) { start.ArgumentList.Add(argument); }
            start.Environment["RAUN_SHAPE_PATHS"] = paths;
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
            var file = new FileInfo(Path.Combine(results.FullName, "shapes.xml"));
            Assert.True(process.ExitCode == 0 && file.Exists, $"Exit code {process.ExitCode}.{Environment.NewLine}{await output}{await error}");
            using var stream = file.OpenRead();
            return Assert.Single(MicrosoftCoverageXmlReader.Read(stream).Modules, module => module.Name == Path.GetFileName(assembly));
        }
        finally { results.Delete(recursive: true); }
    }

    // PathShapes.cs explains the comment.
    [GeneratedRegex(@"// (?<shape>\w+): (?<expected>[CPU?,]+ [CPU?,]+)\s*$")]
    private static partial Regex ShapeMarker();
}
