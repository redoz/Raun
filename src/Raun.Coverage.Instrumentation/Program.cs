using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>
/// Reads the project description that Raun.Coverage.Runtime.targets writes to the <c>inputs</c> file of a directory,
/// and writes the replacement sources next to it.
/// </summary>
internal static class Program
{
    private static void Main(string[] args)
    {
        var directory = args[0];
        var inputs = File.ReadAllLines(Path.Combine(directory, "inputs")).Select(line => line.Split('=', 2))
            .ToLookup(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
        var parse = ParseOptions(inputs);
        var result = new RewriteResult([], []);
        // The probes are mapped with enhanced #line directives, which are C# 10.
        if (parse.LanguageVersion >= LanguageVersion.CSharp10) { result = BranchRewriter.Rewrite(ReadCompilation(inputs, parse)); }
        else { Console.WriteLine($"Raun : warning RAUNCOV002: Branch probes are unavailable for {inputs["assembly"].First()}: they need C# 10 or later, and the project uses C# {parse.LanguageVersion.ToDisplayString()}. Statement coverage still works."); }

        foreach (var file in result.Rejected)
        {
            var message = file.Diagnostic.GetMessage(CultureInfo.InvariantCulture).ReplaceLineEndings(" ");
            Console.WriteLine($"{file.Path} : warning RAUNCOV002: Branch probes are unavailable for this file: adding them would cause {file.Diagnostic.Id} ({message}). The file is compiled unchanged, and statement coverage still works.");
        }
        Write(directory, result.Files);
    }

    private static void Write(string directory, IReadOnlyList<RewrittenFile> files)
    {
        var replacements = new List<string>();
        foreach (var file in files)
        {
            // Keep the file name: .editorconfig sections can select on it.
            var folder = Directory.CreateDirectory(Path.Combine(directory, file.Id[..16])).FullName;
            replacements.Add(Path.Combine(folder, Path.GetFileName(file.Original.FilePath)));
            WriteIfChanged(replacements[^1], file.Source.ToString());
            if (file.Probes is { } probes)
            {
                replacements.Add(Path.Combine(folder, "RaunProbes.g.cs"));
                WriteIfChanged(replacements[^1], probes.ToString());
            }
        }
        WriteIfChanged(Path.Combine(directory, "originals"), string.Join('\n', files.Select(f => f.Original.FilePath)));
        WriteIfChanged(Path.Combine(directory, "replacements"), string.Join('\n', replacements));
        // Tells MSBuild that the outputs are current. The files above change only with their contents.
        File.WriteAllText(Path.Combine(directory, "stamp"), "");
    }

    private static void WriteIfChanged(string path, string contents)
    {
        if (!File.Exists(path) || File.ReadAllText(path) != contents) { File.WriteAllText(path, contents); }
    }

    private static CSharpParseOptions ParseOptions(ILookup<string, string> inputs)
    {
        // The SDK's compiler can know a newer version than this one.
        var version = LanguageVersionFacts.TryParse(inputs["langversion"].FirstOrDefault(), out var parsed) ? parsed : LanguageVersion.Preview;
        return CSharpParseOptions.Default.WithLanguageVersion(version)
            .WithPreprocessorSymbols(inputs["define"].SelectMany(d => d.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries)));
    }

    private static CSharpCompilation ReadCompilation(ILookup<string, string> inputs, CSharpParseOptions parse)
    {
        var trees = inputs["source"].Distinct(StringComparer.Ordinal).Select(path =>
        {
            using var stream = File.OpenRead(path);
            return CSharpSyntaxTree.ParseText(SourceText.From(stream, checksumAlgorithm: SourceHashAlgorithm.Sha256), parse, path);
        });
        var references = inputs["reference"].Select(line => line.Split('|', 2)).Select(parts =>
            MetadataReference.CreateFromFile(parts[1], new MetadataReferenceProperties(
                aliases: [.. parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)])));
        var executable = inputs["outputtype"].Any(type => type.EndsWith("exe", StringComparison.OrdinalIgnoreCase));
        var nullable = Enum.TryParse<NullableContextOptions>(inputs["nullable"].FirstOrDefault(), ignoreCase: true, out var context)
            ? context : NullableContextOptions.Disable;
        return CSharpCompilation.Create(inputs["assembly"].First(), trees, references,
            new CSharpCompilationOptions(executable ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary,
                allowUnsafe: true, warningLevel: 9999, nullableContextOptions: nullable));
    }
}
