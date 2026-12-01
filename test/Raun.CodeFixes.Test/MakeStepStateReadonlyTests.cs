using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Raun.Generator.Analysis;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class MakeStepStateReadonlyTests
{
    private static CodeFixTestHost Host(string members, string fileName = "Steps.cs", string other = "") => new($$"""
        using Raun;
        using System.Threading.Tasks;
        namespace Lab;
        public sealed partial class Steps : When
        {
            {{members}}
            public Task Step() => Task.CompletedTask;
        }
        {{other}}
        """, fileName, useCore: true);

    private static async Task AssertNoRaun022Async(Document document)
    {
        var compilation = (await document.Project.GetCompilationAsync())!;
        var diagnostics = await compilation.WithAnalyzers([new ScenarioAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN022");
    }

    [Theory]
    [InlineData("private int count = 1;", "private readonly int count = 1;", "count")]
    [InlineData("private int count; public Steps() { count = 2; }", "private readonly int count;", "count")]
    [InlineData("private int count; public Steps(int start) { this.count = start; } public Steps() : this(1) { }", "private readonly int count;", "count")]
    [InlineData("private static int total = 3;", "private static readonly int total = 3;", "total")]
    [InlineData("private static int total; static Steps() { total = 4; }", "private static readonly int total;", "total")]
    [InlineData("internal string name = \"n\"; public int Length() => name.Length + nameof(name).Length;", "internal readonly string name = \"n\";", "name")]
    [InlineData("int bare;", "readonly int bare;", "bare")]
    [InlineData("private System.DateTime when; public Steps() { when = System.DateTime.UnixEpoch; }", "private readonly System.DateTime when;", "when")]
    [InlineData("private int count; public Steps() { Read(in count); } private static void Read(in int value) { }", "private readonly int count;", "count")]
    public async Task Makes_a_field_written_only_at_construction_readonly(string members, string expected, string name)
    {
        using var host = Host("// Keep this comment.\n    " + members);
        var provider = new MakeStepStateReadonlyCodeFixProvider();
        var action = Assert.Single(await host.ActionsAsync(provider));
        Assert.Equal($"Make '{name}' readonly", action.Title);
        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await AssertNoRaun022Async(changed);
        var text = (await changed.GetTextAsync()).ToString();
        Assert.Contains("// Keep this comment.\n    " + expected, text.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Empty(await host.ActionsAsync(provider, changed));
        Assert.Null(provider.GetFixAllProvider());
    }

    [Theory]
    [InlineData("public int Count { get; set; } = 1;", "public int Count { get; } = 1;", "Count")]
    [InlineData("public int Count { get; private set; } public Steps() { Count = 2; }", "public int Count { get; }", "Count")]
    [InlineData("public static string Shared { get; set; } = \"s\";", "public static string Shared { get; } = \"s\";", "Shared")]
    [InlineData("public int Count { get; set; } public Steps() { Count = 2; } public int Twice => Count * 2;", "public int Count { get; }", "Count")]
    public async Task Makes_an_auto_property_written_only_at_construction_get_only(string members, string expected, string name)
    {
        using var host = Host("// Keep this comment.\n    " + members);
        var provider = new MakeStepStateReadonlyCodeFixProvider();
        var action = Assert.Single(await host.ActionsAsync(provider));
        Assert.Equal($"Make '{name}' get-only", action.Title);
        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await AssertNoRaun022Async(changed);
        Assert.Contains("// Keep this comment.\n    " + expected, (await changed.GetTextAsync()).ToString().Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Empty(await host.ActionsAsync(provider, changed));
    }

    [Fact]
    public async Task Makes_every_variable_of_a_shared_declaration_readonly_when_all_qualify()
    {
        using var host = Host("private int low = 1, high = 2;");
        var actions = await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider());
        var action = Assert.Single(actions);
        Assert.Equal("Make 'low', 'high' readonly", action.Title);
        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await AssertNoRaun022Async(changed);
    }

    // Each case is a write after construction, or one the compiler would not accept on a readonly
    // member. A write inside a lambda or local function in a constructor is refused: it may run later,
    // and C# rejects it for readonly fields and get-only properties.
    [Theory]
    [InlineData("private int count; public void Bump() { count = 2; }")]
    [InlineData("private int count; public void Bump() { count++; }")]
    [InlineData("private int count; public void Bump() { count += 1; }")]
    [InlineData("private int count; public void Bump() { Set(ref count); } private static void Set(ref int value) => value = 1;")]
    [InlineData("private int count; public void Bump() { Set(out count); } private static void Set(out int value) => value = 1;")]
    [InlineData("private int count; public void Bump() { (count, _) = (1, 2); }")]
    [InlineData("private int count; public void Bump() { ref var alias = ref count; alias = 3; }")]
    [InlineData("private string? name; public void Bump() { name ??= \"n\"; }")]
    [InlineData("private int count; public Steps() { System.Action set = () => count = 1; set(); }")]
    [InlineData("private int count; public Steps() { Set(); void Set() => count = 1; }")]
    [InlineData("private int count; public Steps(Steps other) { other.count = 1; }")]
    [InlineData("private static int total; public Steps() { total = 1; }")]
    [InlineData("private volatile int count;")]
    [InlineData("private Counter counter; public void Bump() => counter.Next();")]
    [InlineData("public int Count { get; set; } public void Bump() { Count = 2; }")]
    [InlineData("public int Count { get; set; } public void Bump() { Count++; }")]
    [InlineData("private int backing; public int Count { get => backing; set => backing = value; }")]
    [InlineData("public virtual int Count { get; set; } = 1;")]
    [InlineData("public int Count { get; set; } public Steps() { System.Action set = () => Count = 1; set(); }")]
    public async Task Does_not_offer_when_another_write_exists(string members)
    {
        using var host = Host(members, other: "public struct Counter { private int n; public void Next() => n++; }");
        Assert.Empty(await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider()));
    }

    // The setter is part of a contract the edit would break: an interface asks for it, or 'required'
    // needs one. Refused before offering, not by the compile check after choosing.
    [Theory]
    [InlineData("public int Count { get; set; }", "public interface IHasCount { int Count { get; set; } } public sealed partial class Steps : IHasCount { }")]
    [InlineData("public int Count { get; set; }", "public interface IHasCount { int Count { set; } } public sealed partial class Steps : IHasCount { }")]
    [InlineData("public required string Name { get; set; }", "")]
    [InlineData("public required int count;", "")]
    public async Task Does_not_offer_a_setter_a_contract_needs(string members, string other)
    {
        using var host = Host(members, other: other);
        var compilation = (await host.Document.Project.GetCompilationAsync())!;
        var diagnostics = await compilation.WithAnalyzers([new ScenarioAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.Contains(diagnostics, d => d.Id == "RAUN022");
        Assert.Empty(await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider()));
    }

    [Fact]
    public async Task Offers_a_property_whose_interface_only_reads_it()
    {
        using var host = Host("public int Count { get; set; } = 1;",
            other: "public interface IHasCount { int Count { get; } } public sealed partial class Steps : IHasCount { }");
        var action = Assert.Single(await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider()));
        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
    }

    [Theory]
    [InlineData("internal int count;", "public sealed class Setter { public void Set(Steps steps) => steps.count = 1; }")]
    [InlineData("public int Count { get; set; }", "public sealed class Setter { public Steps Make() => new() { Count = 1 }; }")]
    public async Task Does_not_offer_when_another_type_writes(string members, string other)
    {
        using var host = Host(members, other: other);
        Assert.Empty(await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider()));
    }

    [Fact]
    public async Task Does_not_offer_when_another_file_writes()
    {
        using var host = Host("internal int count;");
        host.AddSource("Steps.More.cs", "namespace Lab; public sealed partial class Steps { public void Bump() => count = 2; }");
        Assert.Empty(await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider()));
    }

    [Fact]
    public async Task Accepts_a_constructor_in_another_part_of_the_class()
    {
        using var host = Host("internal int count;");
        host.AddSource("Steps.More.cs", "namespace Lab; public sealed partial class Steps { public Steps() { count = 2; } }");
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider())), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await AssertNoRaun022Async(changed);
    }

    [Theory]
    [InlineData("Steps.g.cs")]
    [InlineData("Steps.generated.cs")]
    public async Task Does_not_edit_generated_source(string fileName)
    {
        using var host = Host("private int count = 1;", fileName);
        Assert.Empty(await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider()));
    }

    [Fact]
    public async Task Does_not_offer_outside_step_classes()
    {
        using var host = Host("", other: "public sealed class Plain { private int count = 1; public int Count { get; set; } }");
        Assert.Empty(await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider()));
    }

    [Fact]
    public async Task Saved_action_refuses_a_changed_document()
    {
        using var host = Host("private int count = 1;");
        var actions = await host.ActionsAsync(new MakeStepStateReadonlyCodeFixProvider());
        var source = (await host.Document.GetTextAsync()).ToString();
        var newer = host.Document.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(source.Replace(
            "public Task Step()", "public void Bump() => count = 2;\n    public Task Step()", StringComparison.Ordinal)));
        Assert.True(newer.Project.Solution.Workspace.TryApplyChanges(newer.Project.Solution));
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(actions), host.Document);
        Assert.Equal((await newer.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }
}
