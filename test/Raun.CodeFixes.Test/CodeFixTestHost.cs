using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Raun.CodeFixes.Test;

internal sealed class CodeFixTestHost : IDisposable
{
    // Interim compilation contract; replace with real core references at integration.
    private const string Contract = """
        namespace Raun
        {
            public abstract class Phase { }
            public abstract class When : Phase { }
            public abstract class ResourceAttribute : System.Attribute { }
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
    internal Document Document { get; }

    internal CodeFixTestHost(string source, string fileName = "Steps.cs")
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var project = workspace.AddProject("Authoring", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.Preview))
            .AddMetadataReferences(references);
        project = project.AddDocument("Contract.cs", Contract).Project;
        var document = project.AddDocument(fileName, SourceText.From(source), filePath: fileName);
        Assert.True(workspace.TryApplyChanges(document.Project.Solution));
        Document = workspace.CurrentSolution.GetDocument(document.Id)!;
    }

    internal async Task<IReadOnlyList<CodeAction>> ActionsAsync(CodeFixProvider provider, Document? document = null)
    {
        document ??= Document;
        var compilation = (await document.Project.GetCompilationAsync())!;
        var tree = await document.GetSyntaxTreeAsync();
        var actions = new List<CodeAction>();
        foreach (var diagnostic in compilation.GetDiagnostics().Where(d =>
                     d.Location.SourceTree == tree && provider.FixableDiagnosticIds.Contains(d.Id)))
        {
            await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic,
                (action, _) => actions.Add(action), CancellationToken.None));
        }
        return actions.DistinctBy(action => action.EquivalenceKey).ToArray();
    }

    internal static async Task<Document> ApplyAsync(CodeAction action, Document document)
    {
        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var change = Assert.Single(operations.OfType<ApplyChangesOperation>());
        return change.ChangedSolution.GetDocument(document.Id)!;
    }

    internal static async Task AssertCompilesAsync(Document document)
    {
        var compilation = (await document.Project.GetCompilationAsync())!;
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    public void Dispose() => workspace.Dispose();
}
