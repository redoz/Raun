using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class MoveIntoStepTests
{
    private const string Steps = """
        public sealed class ClinicGiven : Given
        {
            public Task<int> Count() => Task.FromResult(1);
        }
        public sealed class ClinicWhen : When
        {
            public Task<string> Named(int count) => Task.FromResult("n" + count);
        }
        public sealed class ClinicThen : Then
        {
            public Task Done(int count) => Task.CompletedTask;
        }
        """;

    private static string Scenario(string body, string phases = """
            public ClinicGiven Given => Steps<ClinicGiven>();
            public ClinicWhen When => Steps<ClinicWhen>();
            public ClinicThen Then => Steps<ClinicThen>();
        """, string steps = Steps, string parameters = "", string cases = "") => $$"""
        using Raun;
        using System.Threading.Tasks;
        namespace Clinic;
        public sealed class ClinicScenarios : Scenarios
        {
        {{phases}}
            [Scenario("a clinic")]{{cases}}
            public async Task Runs({{parameters}})
            {
        {{body}}
            }
        }
        {{steps}}
        """;

    private static async Task<Document> MoveAsync(CodeFixTestHost host, string title, Document? document = null)
    {
        document ??= host.Document;
        var actions = await host.ActionsAsync(new MoveIntoStepCodeFixProvider(), document);
        var action = Assert.Single(actions, a => a.Title == title);
        var changed = await CodeFixTestHost.ApplyAsync(action, document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertGeneratorReportsNoneAsync(changed, "RAUN002");
        return changed;
    }

    private static async Task<MethodDeclarationSyntax> MethodAsync(Document document, string name)
        => (await document.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == name);

    private static async Task<string> BodyAsync(Document document)
        => (await MethodAsync(document, "Runs")).Body!.ToString();

    [Fact]
    public async Task Moves_a_statement_without_data_flow_into_a_new_step()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    await Given.Count();
                    System.Console.WriteLine("hello");
            """), useCore: true);
        var changed = await MoveAsync(host, "Move into a new Given step");
        var step = await MethodAsync(changed, "NewStep");
        Assert.Equal("ClinicGiven", ((ClassDeclarationSyntax)step.Parent!).Identifier.ValueText);
        Assert.Equal("public Task NewStep()", step.WithBody(null).WithExpressionBody(null).WithAttributeLists(default).ToString().Trim());
        Assert.Contains("System.Console.WriteLine(\"hello\");", step.Body!.ToString());
        Assert.Contains("return Task.CompletedTask;", step.Body!.ToString());
        Assert.Contains("await Given.NewStep();", await BodyAsync(changed));
        Assert.DoesNotContain("WriteLine", await BodyAsync(changed));
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    [Fact]
    public async Task Offers_only_the_phases_the_scenario_exposes()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    await Then.Done(1);
                    System.Console.WriteLine("hello");
            """, phases: """
                public ClinicWhen Act => Steps<ClinicWhen>();
                public ClinicThen Then => Steps<ClinicThen>();
                private ClinicGiven Hidden => Steps<ClinicGiven>();
            """), useCore: true);
        var actions = await host.ActionsAsync(new MoveIntoStepCodeFixProvider());
        Assert.Equal(["Move into a new Act step", "Move into a new Then step"], actions.Select(a => a.Title).ToArray());
        Assert.Null(new MoveIntoStepCodeFixProvider().GetFixAllProvider());
    }

    [Fact]
    public async Task Locals_read_inside_become_parameters()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    var count = await Given.Count();
                    var name = await When.Named(count);
                    System.Console.WriteLine(name + count + label);
            """, parameters: "string label", cases: "[ScenarioCase(\"labelled\", \"x\")]"), useCore: true);
        var changed = await MoveAsync(host, "Move into a new Then step");
        var step = await MethodAsync(changed, "NewStep");
        Assert.Equal("(string label, int count, string name)", step.ParameterList.ToString());
        Assert.Contains("await Then.NewStep(label, count, name);", await BodyAsync(changed));
    }

    [Fact]
    public async Task A_local_read_afterwards_becomes_the_return_value()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    var count = await Given.Count();
                    var doubled = count * 2;
                    await Then.Done(doubled);
            """), useCore: true);
        var changed = await MoveAsync(host, "Move into a new When step");
        var step = await MethodAsync(changed, "NewStep");
        Assert.Equal("Task<int>", step.ReturnType.ToString());
        Assert.Contains("var doubled = count * 2;", step.Body!.ToString());
        Assert.Contains("return Task.FromResult(doubled);", step.Body!.ToString());
        Assert.Contains("var doubled = await When.NewStep(count);", await BodyAsync(changed));
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    [Fact]
    public async Task An_explicitly_typed_local_keeps_its_type()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    long total = 40 + 2;
                    await Then.Done((int)total);
            """), useCore: true);
        var changed = await MoveAsync(host, "Move into a new Given step");
        Assert.Contains("long total = await Given.NewStep();", await BodyAsync(changed));
        Assert.Equal("Task<long>", (await MethodAsync(changed, "NewStep")).ReturnType.ToString());
    }

    [Fact]
    public async Task Code_that_awaits_becomes_an_async_step()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    var value = (await Task.FromResult(41)) + 1;
                    await Then.Done(value);
            """), useCore: true);
        var changed = await MoveAsync(host, "Move into a new Given step");
        var step = await MethodAsync(changed, "NewStep");
        Assert.Contains(step.Modifiers, m => m.ValueText == "async");
        Assert.Equal("Task<int>", step.ReturnType.ToString());
        Assert.Contains("return value;", step.Body!.ToString());
        Assert.Contains("var value = await Given.NewStep();", await BodyAsync(changed));
    }

    [Fact]
    public async Task Moves_a_run_of_adjacent_plain_statements_together()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    var count = await Given.Count();
                    // say hello first
                    System.Console.WriteLine("hello");
                    var total = count /* one more */ + 1;
                    await Then.Done(total);
            """), useCore: true);
        var actions = await host.ActionsAsync(new MoveIntoStepCodeFixProvider());
        Assert.Contains(actions, a => a.Title == "Move into a new When step");
        var changed = await MoveAsync(host, "Move 2 statements into a new When step");
        var step = await MethodAsync(changed, "NewStep");
        var text = step.Body!.ToString();
        Assert.Contains("System.Console.WriteLine(\"hello\");", text);
        Assert.Contains("var total = count /* one more */ + 1;", text);
        Assert.Contains("return Task.FromResult(total);", text);
        var body = await BodyAsync(changed);
        Assert.Contains("// say hello first", body);
        Assert.Contains("var total = await When.NewStep(count);", body);
    }

    [Fact]
    public async Task Keeps_comments_inside_the_moved_code()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine( // the greeting
                        "hello" /* exactly */);
            """), useCore: true);
        var changed = await MoveAsync(host, "Move into a new Given step");
        var text = (await MethodAsync(changed, "NewStep")).Body!.ToString();
        Assert.Contains("// the greeting", text);
        Assert.Contains("/* exactly */", text);
    }

    [Fact]
    public async Task Adds_the_step_to_a_step_class_in_another_document()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine("hello");
            """, steps: ""), "Scenarios.cs", useCore: true);
        var stepsDocument = host.AddSource("Steps.cs", "using Raun;\nusing System.Threading.Tasks;\nnamespace Clinic;\n" + Steps);
        var changed = await MoveAsync(host, "Move into a new Then step");
        Assert.Contains("await Then.NewStep();", await BodyAsync(changed));
        var steps = changed.Project.GetDocument(stepsDocument.Id)!;
        var step = await MethodAsync(steps, "NewStep");
        Assert.Equal("ClinicThen", ((ClassDeclarationSyntax)step.Parent!).Identifier.ValueText);
    }

    [Fact]
    public async Task Picks_a_name_unused_in_the_step_class_and_marks_it_for_rename()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine("hello");
            """, steps: Steps.Replace("public Task Done(", "public Task NewStep() => Task.CompletedTask;\n    public Task Done(", StringComparison.Ordinal)), useCore: true);
        var action = Assert.Single(await host.ActionsAsync(new MoveIntoStepCodeFixProvider()), a => a.Title == "Move into a new Then step");
        var operation = Assert.Single((await action.GetOperationsAsync(CancellationToken.None)).OfType<ApplyChangesOperation>());
        var root = (await operation.ChangedSolution.GetDocument(host.Document.Id)!.GetSyntaxRootAsync())!;
        var renamed = root.GetAnnotatedTokens(RenameAnnotation.Kind).Select(t => t.ValueText).ToArray();
        Assert.NotEmpty(renamed);
        Assert.All(renamed, name => Assert.Equal("NewStep2", name));
        var changed = await MoveAsync(host, "Move into a new Then step");
        Assert.Contains("await Then.NewStep2();", await BodyAsync(changed));
    }

    [Fact]
    public async Task Refuses_when_two_locals_flow_out()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    int a = 1, b = 2;
                    await Then.Done(a + b);
            """), useCore: true);
        await CodeFixTestHost.AssertGeneratorReportsAsync(host.Document, "RAUN002");
        Assert.Empty(await host.ActionsAsync(new MoveIntoStepCodeFixProvider()));
    }

    [Fact]
    public async Task Refuses_when_an_outer_local_is_written()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    var count = await Given.Count();
                    count = count + 1;
                    await Then.Done(count);
            """), useCore: true);
        await CodeFixTestHost.AssertGeneratorReportsAsync(host.Document, "RAUN002");
        Assert.Empty(await host.ActionsAsync(new MoveIntoStepCodeFixProvider()));
    }

    [Fact]
    public async Task Refuses_code_that_uses_the_scenario_instance()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine(Label);
                    System.Console.WriteLine(this.ToString());
            """, phases: """
                public ClinicGiven Given => Steps<ClinicGiven>();
                public string Label => "label";
            """), useCore: true);
        await CodeFixTestHost.AssertGeneratorReportsAsync(host.Document, "RAUN002");
        Assert.Empty(await host.ActionsAsync(new MoveIntoStepCodeFixProvider()));
    }

    [Fact]
    public async Task Refuses_code_that_calls_a_step()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    var pending = Given.Count();
            """), useCore: true);
        await CodeFixTestHost.AssertGeneratorReportsAsync(host.Document, "RAUN002");
        Assert.Empty(await host.ActionsAsync(new MoveIntoStepCodeFixProvider()));
    }

    [Fact]
    public async Task Does_not_carry_a_return_into_the_step()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine("hello");
                    return;
            """), useCore: true);
        var changed = await MoveAsync(host, "Move into a new Given step");
        Assert.DoesNotContain("return", (await MethodAsync(changed, "NewStep")).Body!.ToString().Replace("return Task.CompletedTask;", "", StringComparison.Ordinal));
        Assert.Contains("return;", await BodyAsync(changed));
    }

    [Theory]
    [InlineData("Scenarios.g.cs")]
    [InlineData("Scenarios.generated.cs")]
    public async Task Does_not_edit_a_generated_scenario(string fileName)
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine("hello");
            """), fileName, useCore: true);
        await CodeFixTestHost.AssertGeneratorReportsAsync(host.Document, "RAUN002");
        Assert.Empty(await host.ActionsAsync(new MoveIntoStepCodeFixProvider()));
    }

    [Fact]
    public async Task Does_not_offer_a_step_class_in_a_generated_document()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine("hello");
            """, steps: Steps.Replace("ClinicThen", "Unused", StringComparison.Ordinal)), "Scenarios.cs", useCore: true);
        host.AddSource("Steps.g.cs", "using Raun;\nusing System.Threading.Tasks;\nnamespace Clinic;\npublic sealed class ClinicThen : Then { }");
        var actions = await host.ActionsAsync(new MoveIntoStepCodeFixProvider());
        Assert.Equal(["Move into a new Given step", "Move into a new When step"], actions.Select(a => a.Title).ToArray());
    }

    [Fact]
    public async Task Does_not_offer_a_step_class_from_metadata()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine("hello");
            """, phases: """
                public ClinicGiven Given => Steps<ClinicGiven>();
                public Library.LibraryThen Then => Steps<Library.LibraryThen>();
            """), useCore: true);
        await host.AddMetadataAsync("namespace Library; public sealed class LibraryThen : Raun.Then { }");
        var actions = await host.ActionsAsync(new MoveIntoStepCodeFixProvider());
        Assert.Equal(["Move into a new Given step"], actions.Select(a => a.Title).ToArray());
    }

    [Fact]
    public async Task Saved_action_refuses_a_changed_document()
    {
        var source = Scenario("""
                    System.Console.WriteLine("hello");
            """);
        using var host = new CodeFixTestHost(source, useCore: true);
        var action = (await host.ActionsAsync(new MoveIntoStepCodeFixProvider()))[0];
        var newer = host.Document.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(source.Replace("hello", "bye", StringComparison.Ordinal)));
        Assert.True(newer.Project.Solution.Workspace.TryApplyChanges(newer.Project.Solution));
        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);
        Assert.Equal((await newer.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Qualifies_scenario_types_for_a_step_class_elsewhere()
    {
        using var host = new CodeFixTestHost("""
            using Raun;
            using Other;
            using System.Threading.Tasks;
            namespace Clinic;
            public sealed record Greeting(string Text);
            public sealed class ClinicScenarios : Scenarios
            {
                public OtherGiven Given => Steps<OtherGiven>();
                [Scenario("a clinic")]
                public async Task Runs()
                {
                    var greeting = new Greeting("hi");
                    await Given.Greets(greeting.Text);
                }
            }
            """, "Scenarios.cs", useCore: true);
        var stepsDocument = host.AddSource("Steps.cs", """
            namespace Other;
            public sealed class OtherGiven : Raun.Given
            {
                public System.Threading.Tasks.Task Greets(string text) => System.Threading.Tasks.Task.CompletedTask;
            }
            """);
        var changed = await MoveAsync(host, "Move into a new Given step");
        var steps = (await changed.Project.GetDocument(stepsDocument.Id)!.GetTextAsync()).ToString();
        Assert.DoesNotContain("using", steps);
        Assert.Contains("var greeting = new Clinic.Greeting(\"hi\");", steps);
        Assert.Contains("Task<Clinic.Greeting> NewStep()", steps);
        Assert.Contains("var greeting = await Given.NewStep();", await BodyAsync(changed));
    }

    /// <summary>Asserts an edit adds no compiler warning the document did not already have.</summary>
    private static async Task AssertNoNewWarningsAsync(Document before, Document after)
    {
        static async Task<List<string>> WarningsAsync(Document document)
            => [.. (await document.Project.GetCompilationAsync())!.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Warning)
                .Select(d => d.Id + ": " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];
        var old = await WarningsAsync(before);
        var added = await WarningsAsync(after);
        foreach (var warning in old)
            added.Remove(warning);
        Assert.Empty(added);
    }

    /// <summary>What every name in the nodes binds to: locals and parameters by name, the rest by symbol.</summary>
    private static async Task<string[]> BoundSymbolsAsync(Document document, IEnumerable<SyntaxNode> nodes)
    {
        var model = (await document.GetSemanticModelAsync())!;
        return [.. nodes.SelectMany(n => n.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            .Select(n => model.GetSymbolInfo(n).Symbol)
            .Where(s => s is not null and not INamespaceSymbol)
            .Select(s => s is ILocalSymbol or IParameterSymbol
                ? "local " + s.Name
                : ((s as IMethodSymbol)?.ReducedFrom ?? s!).OriginalDefinition.ToDisplayString())
            .Distinct().Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task A_var_local_flowing_out_returns_its_non_null_flow_state()
    {
        using var host = new CodeFixTestHost("#nullable enable\n" + Scenario("""
                    var name = "n".Trim();
                    await Then.Done(name.Length);
            """), useCore: true);
        var before = host.Document;
        var changed = await MoveAsync(host, "Move into a new Given step");
        Assert.Equal("Task<string>", (await MethodAsync(changed, "NewStep")).ReturnType.ToString());
        await AssertNoNewWarningsAsync(before, changed);
    }

    [Fact]
    public async Task A_var_local_flowing_in_takes_its_non_null_flow_state()
    {
        using var host = new CodeFixTestHost("#nullable enable\n" + Scenario("""
                    var name = await When.Named(1);
                    var n = await Given.Count();
                    System.Console.WriteLine(name.Length + n);
            """), useCore: true);
        var before = host.Document;
        var changed = await MoveAsync(host, "Move into a new Then step");
        Assert.Equal("(string name, int n)", (await MethodAsync(changed, "NewStep")).ParameterList.ToString());
        await AssertNoNewWarningsAsync(before, changed);
    }

    [Fact]
    public async Task A_maybe_null_var_local_stays_nullable()
    {
        using var host = new CodeFixTestHost("#nullable enable\n" + Scenario("""
                    var name = await When.Maybe();
                    System.Console.WriteLine(name?.Length);
            """, steps: Steps.Replace("public Task<string> Named(", "public Task<string?> Maybe() => Task.FromResult<string?>(null);\n    public Task<string> Named(", StringComparison.Ordinal)), useCore: true);
        var before = host.Document;
        var changed = await MoveAsync(host, "Move into a new Then step");
        Assert.Equal("(string? name)", (await MethodAsync(changed, "NewStep")).ParameterList.ToString());
        await AssertNoNewWarningsAsync(before, changed);
    }

    [Fact]
    public async Task An_explicitly_nullable_local_keeps_its_annotation()
    {
        using var host = new CodeFixTestHost("#nullable enable\n" + Scenario("""
                    string? name = "n";
                    await Then.Done(name.Length);
            """), useCore: true);
        var changed = await MoveAsync(host, "Move into a new Given step");
        Assert.Contains("string? name = await Given.NewStep();", await BodyAsync(changed));
        Assert.Equal("Task<string?>", (await MethodAsync(changed, "NewStep")).ReturnType.ToString());
    }

    private const string RebindingScenario = """
        using Raun;
        using System.Threading.Tasks;
        using Clinic.Text;
        using static Clinic.Printer;
        namespace Clinic;
        public sealed class Note { public string Text => "clinic"; }
        public static class Printer { public static void Print(string text) { } }
        public sealed class ClinicScenarios : Scenarios
        {
            public Other.OtherGiven Given => Steps<Other.OtherGiven>();
            [Scenario("a clinic")]
            public async Task Runs()
            {
                await Given.Ready();
                System.Console.WriteLine(new Note().Text);
                Print("hi".Loud());
            }
        }
        """;

    private const string RebindingSteps = """
        namespace Other;
        public sealed class Note { public string Text => "other"; }
        public static class OtherShout { public static string Loud(this string text) => text; }
        public sealed class OtherGiven : Raun.Given
        {
            public System.Threading.Tasks.Task Ready() => System.Threading.Tasks.Task.CompletedTask;
            public static void Print(string text) { }
        }
        """;

    private const string RebindingExtensions = """
        namespace Clinic.Text;
        public static class Shout { public static string Loud(this string text) => text + "!"; }
        """;

    [Fact]
    public async Task Moved_names_bind_to_what_they_bound_to_in_the_scenario()
    {
        using var host = new CodeFixTestHost(RebindingScenario, "Scenarios.cs", useCore: true);
        host.AddSource("Extensions.cs", RebindingExtensions);
        var stepsDocument = host.AddSource("Steps.cs", RebindingSteps);
        var before = host.Document;
        var moved = (await MethodAsync(before, "Runs")).Body!.Statements.Skip(1).ToArray();
        var expected = await BoundSymbolsAsync(before, moved);
        Assert.Contains("Clinic.Note", expected);
        Assert.Contains("Clinic.Text.Shout.Loud(string)", expected);
        Assert.Contains("Clinic.Printer.Print(string)", expected);

        var changed = await MoveAsync(host, "Move 2 statements into a new Given step");
        var steps = changed.Project.GetDocument(stepsDocument.Id)!;
        var step = await MethodAsync(steps, "NewStep");
        var body = step.Body!.Statements.Where(s => s is not ReturnStatementSyntax).ToArray();
        var actual = await BoundSymbolsAsync(steps, body);
        Assert.Empty(expected.Except(actual));
        // Anything more is a qualifier written out for a member the scenario named bare.
        Assert.All(actual.Except(expected), extra => Assert.Contains(expected, e => e.StartsWith(extra + ".", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_type_the_step_file_names_differently_stays_the_scenario_type()
    {
        using var host = new CodeFixTestHost(RebindingScenario.Replace("""
                    Print("hi".Loud());

            """, "", StringComparison.Ordinal), "Scenarios.cs", useCore: true);
        host.AddSource("Extensions.cs", RebindingExtensions);
        var stepsDocument = host.AddSource("Steps.cs", RebindingSteps);
        var changed = await MoveAsync(host, "Move into a new Given step");
        var steps = changed.Project.GetDocument(stepsDocument.Id)!;
        var model = (await steps.GetSemanticModelAsync())!;
        var creation = (await MethodAsync(steps, "NewStep")).DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
        Assert.Equal("Clinic.Note", model.GetTypeInfo(creation).Type!.ToDisplayString());
        var text = (await steps.GetTextAsync()).ToString();
        Assert.DoesNotContain("using static", text);
        Assert.DoesNotContain("using Clinic.Text;", text);
    }

    [Fact]
    public async Task Offers_the_move_without_compiling_and_leaves_code_that_would_not_compile_unchanged()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    System.Console.WriteLine(new Note().Text);
            """, steps: "file sealed class Note { public string Text => \"file\"; }"), "Scenarios.cs", useCore: true);
        host.AddSource("Steps.cs", "using Raun;\nusing System.Threading.Tasks;\nnamespace Clinic;\n" + Steps);
        var action = Assert.Single(await host.ActionsAsync(new MoveIntoStepCodeFixProvider()), a => a.Title == "Move into a new Given step");
        var before = (await host.Document.GetTextAsync()).ToString();
        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);
        Assert.Equal(before, (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Moves_a_statement_out_of_a_switch_section()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    switch (await Given.Count())
                    {
                        case 1:
                            System.Console.WriteLine("one");
                            break;
                        default:
                            await Then.Done(0);
                            break;
                    }
            """), useCore: true);
        await CodeFixTestHost.AssertGeneratorReportsAsync(host.Document, "RAUN002");
        var changed = await MoveAsync(host, "Move into a new When step");
        var body = await BodyAsync(changed);
        Assert.Contains("await When.NewStep();", body);
        Assert.DoesNotContain("WriteLine", body);
    }

    [Fact]
    public async Task Moves_a_braceless_if_arm()
    {
        using var host = new CodeFixTestHost(Scenario("""
                    if (await Given.Count() is 1)
                        System.Console.WriteLine("one");
                    else
                        await Then.Done(0);
            """), useCore: true);
        await CodeFixTestHost.AssertGeneratorReportsAsync(host.Document, "RAUN002");
        var changed = await MoveAsync(host, "Move into a new When step");
        var body = await BodyAsync(changed);
        Assert.Contains("await When.NewStep();", body);
        Assert.DoesNotContain("WriteLine", body);
    }
}
