using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class BindPlaceholderTests
{
    private static string Steps(string attributes, string signature = "public Task<Patient> Admitted(Patient patient, string ward)") => $$"""
        using System.Threading.Tasks;
        using Raun;
        namespace Clinic;
        public sealed record Patient(string Name, System.DateTime When);
        public sealed partial class Admission : Given<NoWorld>
        {
            // Keep this comment.
            {{attributes}}
            {{signature}} => Task.FromResult(new Patient("p", default));
        }
        """;

    [Fact]
    public async Task Offers_every_name_that_binds_closest_first()
    {
        using var host = new CodeFixTestHost(Steps("""[StepName("patient {patinet} is admitted to {ward}")]"""), useCore: true);
        var provider = new BindPlaceholderCodeFixProvider();

        var actions = await host.ActionsAsync(provider);

        Assert.Equal(["Use {patient}", "Use {ward}", "Use {$return}"], actions.Select(action => action.Title));
        Assert.Null(provider.GetFixAllProvider());
    }

    [Theory]
    [InlineData("""[StepName("patient {patinet} is admitted to {ward}")]""", """[StepName("patient {patient} is admitted to {ward}")]""", "Use {patient}")]
    [InlineData("""[StepName("patient {patinet} is admitted to {ward}")]""", """[StepName("patient {$return} is admitted to {ward}")]""", "Use {$return}")]
    // The path, alignment, and format stay; only the name changes.
    [InlineData("""[StepName("admitted on { patinet.When,12:yyyy-MM-dd}")]""", """[StepName("admitted on { patient.When,12:yyyy-MM-dd}")]""", "Use {patient.When,12:yyyy-MM-dd}")]
    [InlineData("""[StepName(@"admitted {patinet}")]""", """[StepName(@"admitted {patient}")]""", "Use {patient}")]
    [InlineData(""""[StepName("""admitted {patinet}""")]"""", """"[StepName("""admitted {patient}""")]"""", "Use {patient}")]
    // Every hole that reports the same placeholder is the same mistake.
    [InlineData("""[StepName("{patinet} admitted")] [StepName("{patinet} admitted to {ward}, {patinet}")]""", """[StepName("{patient} admitted")] [StepName("{patient} admitted to {ward}, {patient}")]""", "Use {patient}")]
    public async Task Replaces_only_the_placeholders_name(string before, string after, string title)
    {
        using var host = new CodeFixTestHost(Steps(before), useCore: true);
        var provider = new BindPlaceholderCodeFixProvider();
        var action = Assert.Single(await host.ActionsAsync(provider), action => action.Title == title);

        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);

        Assert.Equal(Steps(after), (await changed.GetTextAsync()).ToString());
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var compilation = (await changed.Project.GetCompilationAsync())!;
        var diagnostics = await compilation.WithAnalyzers([new Raun.Generator.Analysis.ScenarioAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN008");
        Assert.Empty(await host.ActionsAsync(provider, changed));
    }

    [Fact]
    public async Task Offers_only_names_the_rest_of_the_placeholder_binds_with()
    {
        using var host = new CodeFixTestHost(Steps("""[StepName("admitted on {patinet.When:yyyy}")]"""), useCore: true);
        var actions = await host.ActionsAsync(new BindPlaceholderCodeFixProvider());
        // 'ward' has no When, and $return takes no member path.
        Assert.Equal(["Use {patient.When:yyyy}"], actions.Select(action => action.Title));
    }

    [Theory]
    // The name binds; what fails is the member, which no other name fixes.
    [InlineData("""[StepName("patient {patient.Nmae}")]""")]
    // $return needs a Task<T> result; a parameter would be a different title.
    [InlineData("""[StepName("patient {$return}")]""", "public Task Admitted(Patient patient)")]
    // Not interpolation content: there is no placeholder to rename.
    [InlineData("""[StepName("patient {patient")]""")]
    // Escapes make the literal's text differ from its value; not rewritten.
    [InlineData("""[StepName("patient\t{patinet}")]""")]
    [InlineData(""""[StepName(@"patient ""{patinet}""")]"""")]
    // Not a literal.
    [InlineData("""public const string Title = "patient {patinet}"; [StepName(Title)]""")]
    // Everything binds.
    [InlineData("""[StepName("patient {patient} is admitted to {ward}")]""")]
    public async Task Not_offered(string attributes, string signature = "public Task<Patient> Admitted(Patient patient, string ward)")
    {
        using var host = new CodeFixTestHost(Steps(attributes, signature), useCore: true);
        Assert.Empty(await host.ActionsAsync(new BindPlaceholderCodeFixProvider()));
    }

    [Theory]
    [InlineData("Steps.g.cs")]
    [InlineData("Steps.generated.cs")]
    public async Task Does_not_edit_generated_source(string fileName)
    {
        using var host = new CodeFixTestHost(Steps("""[StepName("patient {patinet}")]"""), fileName, useCore: true);
        Assert.Empty(await host.ActionsAsync(new BindPlaceholderCodeFixProvider()));
    }

    [Fact]
    public async Task Saved_action_refuses_a_changed_document()
    {
        var source = Steps("""[StepName("patient {patinet}")]""");
        using var host = new CodeFixTestHost(source, useCore: true);
        var action = (await host.ActionsAsync(new BindPlaceholderCodeFixProvider()))[0];
        var newer = host.Document.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(source.Replace("patient {", "the patient {", StringComparison.Ordinal)));
        Assert.True(newer.Project.Solution.Workspace.TryApplyChanges(newer.Project.Solution));

        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);

        Assert.Equal((await newer.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }
}
