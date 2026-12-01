using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class MakeScenarioAsyncTests
{
    private const string Suite = """
        using System.Threading.Tasks;
        using Raun;
        namespace Clinic;
        public sealed partial class Admission : Given<NoWorld>
        {
            [StepName("a patient is admitted")]
            public Task Admitted() => Task.CompletedTask;
        }
        public abstract class ClinicSuite : Scenarios<NoWorld>
        {
            public Admission Given => Steps<Admission>();
        }

        """;

    private static string Scenario(string signature, string body = "await Given.Admitted();") => Suite + $$"""
        public sealed class Admissions : ClinicSuite
        {
            // Keep this comment.
            [Scenario]
            {{signature}} // and this one
            {
                {{body}}
            }
        }
        """;

    [Theory]
    [InlineData("public void Admits()", "public async Task Admits()")]
    [InlineData("public Task Admits()", "public async Task Admits()")]
    [InlineData("public ValueTask Admits()", "public async ValueTask Admits()")]
    [InlineData("public async void Admits()", "public async Task Admits()")]
    [InlineData("public System.Threading.Tasks.Task Admits()", "public async System.Threading.Tasks.Task Admits()")]
    public async Task Makes_the_scenario_async_and_keeps_the_rest(string signature, string expected)
    {
        using var host = new CodeFixTestHost(Scenario(signature), useCore: true);
        var provider = new MakeScenarioAsyncCodeFixProvider();
        var action = Assert.Single(await host.ActionsAsync(provider));
        Assert.Equal("Make 'Admits' async", action.Title);

        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);

        Assert.Equal(Scenario(expected), (await changed.GetTextAsync()).ToString());
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var compilation = (await changed.Project.GetCompilationAsync())!;
        Assert.DoesNotContain(CodeFixTestHost.GeneratorDiagnostics(compilation), d => d.Id == "RAUN001");
        Assert.Empty(await host.ActionsAsync(provider, changed));
        Assert.Null(provider.GetFixAllProvider());
    }

    [Fact]
    public async Task Adds_async_in_front_of_a_return_type_without_modifiers()
    {
        var source = Suite + """
            public sealed class Admissions : ClinicSuite
            {
                [Scenario]
                // Leading comment on the return type.
                Task Admits() { return Task.CompletedTask; }
                [Scenario]
                void Discharges() { }
            }
            """;
        using var host = new CodeFixTestHost(source, useCore: true);
        var action = Assert.Single(await host.ActionsAsync(new MakeScenarioAsyncCodeFixProvider()));
        Assert.Equal("Make 'Discharges' async", action.Title);

        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);

        Assert.Equal(source.Replace("void Discharges()", "async Task Discharges()", StringComparison.Ordinal),
            (await changed.GetTextAsync()).ToString());
    }

    [Theory]
    // async would turn these into compiler errors: a value returned from an async Task method.
    [InlineData("public Task Admits()", "return Given.Admitted();")]
    [InlineData("public ValueTask Admits()", "return default;")]
    // Not a void-like task: changing the result type is the author's call.
    [InlineData("public Task<int> Admits()", "await Given.Admitted(); return 1;")]
    [InlineData("public async Task<int> Admits()", "await Given.Admitted(); return 1;")]
    [InlineData("public int Admits()", "return 1;")]
    public async Task Refuses_a_rewrite_that_would_not_compile_or_changes_the_result(string signature, string body)
    {
        using var host = new CodeFixTestHost(Scenario(signature, body), useCore: true);
        Assert.Empty(await host.ActionsAsync(new MakeScenarioAsyncCodeFixProvider()));
    }

    // void -> Task changes a signature another declaration fixes; the edit could never compile.
    [Theory]
    [InlineData("""
        public abstract class Base : ClinicSuite { public virtual void Admits() { } }
        public sealed class Admissions : Base
        {
            [Scenario]
            public override void Admits() { _ = Given.Admitted(); }
        }
        """)]
    [InlineData("""
        public interface IAdmits { void Admits(); }
        public sealed class Admissions : ClinicSuite, IAdmits
        {
            [Scenario]
            public void Admits() { _ = Given.Admitted(); }
        }
        """)]
    public async Task Refuses_a_void_scenario_whose_signature_is_not_its_own(string scenarios)
    {
        using var host = new CodeFixTestHost(Suite + scenarios, useCore: true);
        await CodeFixTestHost.AssertGeneratorReportsAsync(host.Document, "RAUN001");
        Assert.Empty(await host.ActionsAsync(new MakeScenarioAsyncCodeFixProvider()));
    }

    [Fact]
    public async Task Refuses_an_expression_bodied_scenario()
    {
        var source = Suite + """
            public sealed class Admissions : ClinicSuite
            {
                [Scenario]
                public Task Admits() => Given.Admitted();
            }
            """;
        using var host = new CodeFixTestHost(source, useCore: true);
        Assert.Empty(await host.ActionsAsync(new MakeScenarioAsyncCodeFixProvider()));
    }

    [Fact]
    public async Task Ignores_methods_that_are_no_scenario()
    {
        var source = Suite + """
            public sealed class Admissions : ClinicSuite
            {
                public void Helper() { }
                [Scenario]
                public async Task Admits() { await Given.Admitted(); }
            }
            """;
        using var host = new CodeFixTestHost(source, useCore: true);
        Assert.Empty(await host.ActionsAsync(new MakeScenarioAsyncCodeFixProvider()));
    }

    [Theory]
    [InlineData("Steps.g.cs")]
    [InlineData("Steps.generated.cs")]
    public async Task Does_not_edit_generated_source(string fileName)
    {
        using var host = new CodeFixTestHost(Scenario("public void Admits()"), fileName, useCore: true);
        Assert.Empty(await host.ActionsAsync(new MakeScenarioAsyncCodeFixProvider()));
    }

    [Fact]
    public async Task Saved_action_refuses_a_changed_document()
    {
        using var host = new CodeFixTestHost(Scenario("public void Admits()"), useCore: true);
        var action = Assert.Single(await host.ActionsAsync(new MakeScenarioAsyncCodeFixProvider()));
        var newer = host.Document.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(Scenario("public void Admits()", "await Given.Admitted(); await Given.Admitted();")));
        Assert.True(newer.Project.Solution.Workspace.TryApplyChanges(newer.Project.Solution));

        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);

        Assert.Equal((await newer.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }
}
