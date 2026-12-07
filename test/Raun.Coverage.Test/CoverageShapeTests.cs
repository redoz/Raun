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
        var results = new List<IReadOnlyList<(string Shape, string Expected, string Outcome)>>();
        foreach (var paths in Runs) { results.Add(await AnalyseAsync(build, column, paths)); }

        var actual = results[0].Select((branch, i) => $"{branch.Shape}: {string.Concat(results.Select(run => Letter(run[i].Outcome)))}").ToArray();
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(Environment.NewLine, actual));
        // The one mistake that must never happen: one path ran, and the branch counts as covered.
        // An argument check is the exception. It counts as covered once it has rejected something.
        Assert.DoesNotContain(results.Take(2).SelectMany(run => run), branch => branch.Outcome == "covered" && branch.Shape != "GuardThrow If");
        Assert.Equal(results[0].Select(branch => $"{branch.Shape}: {branch.Expected}"), actual);
    }

    private static char Letter(string outcome) => outcome switch { "covered" => 'C', "partial" => 'P', "uncovered" => 'U', _ => '?' };

    private static async Task<IReadOnlyList<(string Shape, string Expected, string Outcome)>> AnalyseAsync(string build, int column, string paths)
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = Path.Combine(CoverageEnvironmentProbeTests.FindRoot(), "test", "Fixtures", "CoverageShapes");
        var configuration = typeof(CoverageShapeTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var assembly = Path.Combine(fixture, build, "bin", configuration, "net10.0", $"CoverageShapes.{build}.dll");
        var module = await CollectAsync(assembly, paths) with { Methods = CoverletPdbMapper.ReadMethods(assembly) };
        Assert.True(ModuleIdentity.Matches(assembly, module));
        var evidence = new CoverageEvidence([module]);
        var trees = new[] { "PathShapes.cs", "TrickyShapes.cs" }.Select(name => Parse(Path.Combine(fixture, name), token)).ToArray();
        var compilation = TestCompilation.Create("global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading.Tasks;")
            .AddSyntaxTrees(trees).WithAssemblyName("CoverageShapes." + build);
        Assert.DoesNotContain(compilation.GetDiagnostics(token), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return [.. BranchInventoryBuilder.Build(compilation, new CollectorScope(), token)
            .GroupBy(Marker).Where(line => line.Key.Length > 0)
            .SelectMany(line => line.Zip(ShapeMarker().Match(line.Key).Groups["expected"].Value.Split(' ')[column].Split(','), (branch, expected) =>
                (ShapeMarker().Match(line.Key).Groups["shape"].Value + " " + branch.Descriptor.Form, expected,
                    CoverageOutcome.Of(CoverageResolver.Resolve(branch, evidence)).Outcome)))];
    }

    private static SyntaxTree Parse(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        return CSharpSyntaxTree.ParseText(SourceText.From(stream, checksumAlgorithm: SourceHashAlgorithm.Sha256), path: path, cancellationToken: token);
    }

    private static string Marker(InventoryBranch branch) => ShapeMarker().Match(
        branch.Syntax.SyntaxTree.GetText().Lines[branch.Descriptor.Location.StartLinePosition.Line].ToString()).Value;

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
