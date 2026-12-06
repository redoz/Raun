using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Raun.Coverage.Instrumentation.Test;

/// <summary>Compiles test source the way the instrumentation tool does, and runs its <c>P.Run()</c>.</summary>
internal static class Snippet
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)).ToArray();

    public static CSharpCompilation Compile(params (string Path, string Source)[] files)
        => CSharpCompilation.Create("Snippet", files.Select(file => CSharpSyntaxTree.ParseText(
                SourceText.From(file.Source, Encoding.UTF8, SourceHashAlgorithm.Sha256), path: file.Path)),
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    public static CSharpCompilation Apply(CSharpCompilation compilation, RewriteResult result)
    {
        foreach (var file in result.Files)
        {
            compilation = compilation.ReplaceSyntaxTree(file.Original, file.Source);
            if (file.Probes is { } probes) { compilation = compilation.AddSyntaxTrees(probes); }
        }
        return compilation;
    }

    /// <summary>Errors and warnings at their mapped positions, without columns: a probe lengthens its line.</summary>
    public static string[] Diagnostics(CSharpCompilation compilation)
        => compilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d =>
            $"{d.Location.GetMappedLineSpan().Path}:{d.Location.GetMappedLineSpan().StartLinePosition.Line + 1} {d.Id} {d.GetMessage(CultureInfo.InvariantCulture)}")
            .Order(StringComparer.Ordinal).ToArray();

    public static string Run(CSharpCompilation compilation)
    {
        using var assembly = new MemoryStream();
        var emitted = compilation.Emit(assembly);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        assembly.Position = 0;
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            var run = context.LoadFromStream(assembly).GetType("P", throwOnError: true)!.GetMethod("Run", BindingFlags.Static | BindingFlags.Public)!;
            return (string)run.Invoke(null, null)!;
        }
        finally { context.Unload(); }
    }
}
