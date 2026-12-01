using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.CodeAnalysis.Diagnostics;
using System.Collections.Immutable;
using Raun.Generator;
using Raun.Generator.Analysis;
using Xunit;

namespace Raun.CodeFixes.Test;

internal sealed class CodeFixTestHost : IDisposable
{
    // Isolated syntax-edit fixture. Provider tests opt into the real runtime and analyzer.
    private const string Contract = """
        namespace Raun
        {
            public abstract class Phase { }
            public abstract class When : Phase { }
            public abstract class ResourceAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Parameter)]
            public abstract class ResourceLinkAttribute<TResource, TAction> : System.Attribute where TAction : ResourceAttribute { }
            [System.AttributeUsage(System.AttributeTargets.Parameter)]
            public sealed class ResourceKeyAttribute<TResource> : System.Attribute { }
            public enum ResourceEffect { Create, Read, Update, Delete }
            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class ResourceActionDefinitionAttribute(ResourceEffect effect) : System.Attribute
            { public ResourceEffect Effect { get; } = effect; }
            [System.AttributeUsage(System.AttributeTargets.ReturnValue | System.AttributeTargets.Parameter | System.AttributeTargets.Method)]
            [ResourceActionDefinition(ResourceEffect.Create)] public class CreatedAttribute : ResourceAttribute { }
            [System.AttributeUsage(System.AttributeTargets.ReturnValue | System.AttributeTargets.Parameter | System.AttributeTargets.Method)]
            [ResourceActionDefinition(ResourceEffect.Read)] public class ReadAttribute : ResourceAttribute { }
            [System.AttributeUsage(System.AttributeTargets.ReturnValue | System.AttributeTargets.Parameter | System.AttributeTargets.Method)]
            [ResourceActionDefinition(ResourceEffect.Update)] public class UpdatedAttribute : ResourceAttribute { }
            [System.AttributeUsage(System.AttributeTargets.ReturnValue | System.AttributeTargets.Parameter | System.AttributeTargets.Method)]
            [ResourceActionDefinition(ResourceEffect.Delete)] public class DeletedAttribute : ResourceAttribute { }
        }
        """;
    private readonly AdhocWorkspace workspace = new();
    private readonly DocumentId documentId;
    internal Document Document => workspace.CurrentSolution.GetDocument(documentId)!;

    internal CodeFixTestHost(string source, string fileName = "Steps.cs", bool useCore = false)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Where(path => useCore || Path.GetFileName(path) != "Raun.dll")
            .Select(path => MetadataReference.CreateFromFile(path));
        var project = workspace.AddProject("Authoring", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.Preview))
            .AddMetadataReferences(references);
        if (!useCore)
            project = project.AddDocument("Contract.cs", Contract).Project;
        var document = project.AddDocument(fileName, SourceText.From(source), filePath: fileName);
        Assert.True(workspace.TryApplyChanges(document.Project.Solution));
        documentId = document.Id;
    }

    internal async Task<IReadOnlyList<CodeAction>> ActionsAsync(CodeFixProvider provider, Document? document = null)
    {
        document ??= Document;
        var compilation = (await document.Project.GetCompilationAsync())!;
        var tree = await document.GetSyntaxTreeAsync();
        var actions = new List<CodeAction>();
        var diagnostics = compilation.GetDiagnostics();
        if (provider.FixableDiagnosticIds.Any(id => id.StartsWith("RAUN", StringComparison.Ordinal)))
        {
            diagnostics = diagnostics.AddRange(await compilation.WithAnalyzers([new ScenarioAnalyzer()]).GetAnalyzerDiagnosticsAsync());
            diagnostics = diagnostics.AddRange(GeneratorDiagnostics(compilation));
        }
        foreach (var diagnostic in diagnostics.Where(d =>
                     d.Location.SourceTree == tree && provider.FixableDiagnosticIds.Contains(d.Id)))
        {
            await provider.RegisterCodeFixesAsync(new CodeFixContext(document, AsTheIdeReports(diagnostic),
                (action, _) => actions.Add(action), CancellationToken.None));
        }
        return actions.DistinctBy(action => action.EquivalenceKey).ToArray();
    }

    /// <summary>
    /// A diagnostic as the IDE hands it to a code fix: rebuilt from its formatted message, so its
    /// descriptor's message has no format holes and its arguments are gone. Only the id, location,
    /// and properties survive to tell a provider what was reported.
    /// </summary>
    private static Diagnostic AsTheIdeReports(Diagnostic diagnostic)
        => Diagnostic.Create(diagnostic.Id, diagnostic.Descriptor.Category,
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), diagnostic.Severity,
            diagnostic.DefaultSeverity, diagnostic.Descriptor.IsEnabledByDefault, diagnostic.WarningLevel,
            diagnostic.Descriptor.Title, diagnostic.Descriptor.Description, diagnostic.Descriptor.HelpLinkUri,
            diagnostic.Location, diagnostic.AdditionalLocations, diagnostic.Descriptor.CustomTags, diagnostic.Properties);

    /// <summary>
    /// What only the generator reports: the parser's verdict on a [Scenario] body (RAUN001, ...). The
    /// IDE shows these beside the analyzer's; ids the analyzer reports itself are left to it, so no
    /// diagnostic is seen twice.
    /// </summary>
    internal static ImmutableArray<Diagnostic> GeneratorDiagnostics(Compilation compilation)
    {
        var parseOptions = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        CSharpGeneratorDriver.Create([new Raun.Generator.ScenarioGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        var analyzerIds = new ScenarioAnalyzer().SupportedDiagnostics.Select(d => d.Id).ToHashSet();
        return [.. diagnostics.Where(d => !analyzerIds.Contains(d.Id))];
    }

    internal static async Task<Document> ApplyAsync(CodeAction action, Document document)
    {
        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var change = Assert.Single(operations.OfType<ApplyChangesOperation>());
        Assert.True(document.Project.Solution.Workspace.TryApplyChanges(change.ChangedSolution));
        return document.Project.Solution.Workspace.CurrentSolution.GetDocument(document.Id)!;
    }

    /// <summary>Applies <paramref name="action"/> and asserts it changed the document's text: an
    /// offered fix that does nothing is a refusal that should have happened at registration.</summary>
    internal static async Task<Document> ApplyChangingAsync(CodeAction action, Document document)
    {
        var before = (await document.GetTextAsync()).ToString();
        var changed = await ApplyAsync(action, document);
        Assert.NotEqual(before, (await changed.GetTextAsync()).ToString());
        return changed;
    }

    internal static async Task AssertCompilesAsync(Document document)
    {
        var compilation = (await document.Project.GetCompilationAsync())!;
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    internal static async Task AssertAnalyzerCleanAsync(Document document)
    {
        var compilation = (await document.Project.GetCompilationAsync())!;
        var diagnostics = await compilation.WithAnalyzers([new ScenarioAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    /// <summary>Asserts the generator reports no diagnostic with the given id after an edit.</summary>
    internal static async Task AssertGeneratorReportsNoneAsync(Document document, string id)
    {
        var compilation = (await document.Project.GetCompilationAsync())!;
        Assert.Empty(GeneratorDiagnostics(compilation).Where(d => d.Id == id));
    }

    /// <summary>Asserts the generator reports the given id, so a refusal is not vacuous.</summary>
    internal static async Task AssertGeneratorReportsAsync(Document document, string id)
    {
        var compilation = (await document.Project.GetCompilationAsync())!;
        Assert.Contains(GeneratorDiagnostics(compilation), d => d.Id == id);
    }

    internal Document AddSource(string fileName, string source)
    {
        var added = Document.Project.AddDocument(fileName, source, filePath: fileName);
        Assert.True(workspace.TryApplyChanges(added.Project.Solution));
        return workspace.CurrentSolution.GetDocument(added.Id)!;
    }

    internal async Task AddMetadataAsync(string source)
    {
        var existing = (await Document.Project.GetCompilationAsync())!;
        var library = CSharpCompilation.Create("DomainActions", [CSharpSyntaxTree.ParseText(source)], existing.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = library.Emit(stream);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var project = Document.Project.AddMetadataReference(MetadataReference.CreateFromImage(stream.ToArray()));
        Assert.True(workspace.TryApplyChanges(project.Solution));
    }

    public void Dispose() => workspace.Dispose();
}
