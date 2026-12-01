using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class ContendedResourceKindTests
{
    private static CodeFixTestHost Host(string attributes, string fileName = "Steps.cs") => new($$"""
        using Raun;
        namespace Lab;
        // Keep this comment.
        {{attributes}}public sealed class Printer : IContendedResource { }
        public sealed class Other { }
        """, fileName, useCore: true);

    [Theory]
    [InlineData("Add [ExclusiveResource] to 'Printer'", "[ExclusiveResource]")]
    [InlineData("Add [SharedResource] to 'Printer'", "[SharedResource]")]
    [InlineData("Add [PooledResource(2)] to 'Printer'", "[PooledResource(2)]")]
    public async Task Offers_each_kind_when_none_is_declared(string title, string attribute)
    {
        using var host = Host("");
        var provider = new ContendedResourceKindCodeFixProvider();
        var actions = await host.ActionsAsync(provider);
        Assert.Equal(
            ["Add [ExclusiveResource] to 'Printer'", "Add [SharedResource] to 'Printer'", "Add [PooledResource(2)] to 'Printer'"],
            actions.Select(a => a.Title));
        var changed = await CodeFixTestHost.ApplyChangingAsync(Assert.Single(actions, a => a.Title == title), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var text = (await changed.GetTextAsync()).ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains($"// Keep this comment.\n{attribute}\npublic sealed class Printer : IContendedResource {{ }}", text);
        Assert.Empty(await host.ActionsAsync(provider, changed));
        Assert.Null(provider.GetFixAllProvider());
    }

    [Fact]
    public async Task Puts_the_caret_on_the_pool_capacity()
    {
        using var host = Host("");
        var action = Assert.Single(await host.ActionsAsync(new ContendedResourceKindCodeFixProvider()), a => a.Title.Contains("Pooled", StringComparison.Ordinal));
        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var solution = Assert.Single(operations.OfType<ApplyChangesOperation>()).ChangedSolution;
        var root = (await solution.GetDocument(host.Document.Id)!.GetSyntaxRootAsync())!;
        // Roslyn keeps NavigationAnnotation internal; the IDE finds the caret target by its kind.
        var kind = (string)typeof(CodeAction).Assembly.GetType("Microsoft.CodeAnalysis.CodeActions.NavigationAnnotation")!
            .GetField("Kind", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        var token = Assert.Single(root.GetAnnotatedTokens(kind));
        Assert.Equal("2", token.Text);
        Assert.IsType<LiteralExpressionSyntax>(token.Parent);
    }

    [Theory]
    [InlineData("[ExclusiveResource, SharedResource]\n", "[ExclusiveResource]\n", "[SharedResource]\n")]
    [InlineData("[ExclusiveResource]\n[SharedResource]\n", "[ExclusiveResource]\n", "[SharedResource]\n")]
    [InlineData("[System.Serializable, ExclusiveResource]\n[SharedResource]\n", "[System.Serializable, ExclusiveResource]\n", "[System.Serializable]\n[SharedResource]\n")]
    public async Task Offers_to_keep_only_one_of_several_kinds(string attributes, string keepExclusive, string keepShared)
    {
        using var host = Host(attributes);
        var provider = new ContendedResourceKindCodeFixProvider();
        var actions = await host.ActionsAsync(provider);
        Assert.Equal(["Keep only [ExclusiveResource] on 'Printer'", "Keep only [SharedResource] on 'Printer'"], actions.Select(a => a.Title));
        foreach (var (title, expected) in new[] { (actions[0].Title, keepExclusive), (actions[1].Title, keepShared) })
        {
            using var fresh = Host(attributes);
            var action = Assert.Single(await fresh.ActionsAsync(provider), a => a.Title == title);
            var changed = await CodeFixTestHost.ApplyChangingAsync(action, fresh.Document);
            await CodeFixTestHost.AssertCompilesAsync(changed);
            await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
            var text = (await changed.GetTextAsync()).ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.Contains("// Keep this comment.\n" + expected + "public sealed class Printer", text);
            Assert.Empty(await fresh.ActionsAsync(provider, changed));
        }
    }

    // Inside a block namespace every line is indented; removing a list must not add its indentation
    // to what follows it.
    [Theory]
    [InlineData("Keep only [ExclusiveResource] on 'Printer'", "[ExclusiveResource]\n")]
    [InlineData("Keep only [SharedResource] on 'Printer'", "[SharedResource]\n")]
    public async Task Keeps_indentation_when_removing_a_kind(string title, string expected)
    {
        using var host = new CodeFixTestHost("""
            using Raun;
            namespace Lab
            {
                // Keep this comment.
                [ExclusiveResource]
                [SharedResource]
                public sealed class Printer : IContendedResource { }
            }
            """, useCore: true);
        var action = Assert.Single(await host.ActionsAsync(new ContendedResourceKindCodeFixProvider()), a => a.Title == title);

        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);

        var text = (await changed.GetTextAsync()).ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("\n    // Keep this comment.\n    " + expected + "    public sealed class Printer", text);
        await CodeFixTestHost.AssertCompilesAsync(changed);
    }

    // A comment trailing the last list explains that list; the new one goes on its own line without it.
    [Fact]
    public async Task Adds_a_kind_without_copying_a_trailing_comment()
    {
        using var host = new CodeFixTestHost("""
            using Raun;
            namespace Lab
            {
                [System.Serializable] // why
                public sealed class Printer : IContendedResource { }
            }
            """, useCore: true);
        var action = Assert.Single(await host.ActionsAsync(new ContendedResourceKindCodeFixProvider()), a => a.Title == "Add [ExclusiveResource] to 'Printer'");

        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);

        var text = (await changed.GetTextAsync()).ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("\n    [System.Serializable] // why\n    [ExclusiveResource]\n    public sealed class Printer", text);
    }

    [Fact]
    public async Task Keeping_a_pool_keeps_its_capacity()
    {
        using var host = Host("[SharedResource, PooledResource(3)]\n");
        var actions = await host.ActionsAsync(new ContendedResourceKindCodeFixProvider());
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(actions, a => a.Title == "Keep only [PooledResource] on 'Printer'"), host.Document);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        Assert.Contains("[PooledResource(3)]\npublic sealed class Printer", (await changed.GetTextAsync()).ToString().Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[PooledResource(0)]\n")]
    [InlineData("[PooledResource(-4)]\n")]
    [InlineData("[PooledResource(capacity: 0)]\n")]
    public async Task Sets_a_pool_too_small_to_one(string attributes)
    {
        using var host = Host(attributes);
        var provider = new ContendedResourceKindCodeFixProvider();
        var action = Assert.Single(await host.ActionsAsync(provider));
        Assert.Equal("Set the pool capacity of 'Printer' to 1", action.Title);
        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        Assert.Contains("(1)]\npublic sealed class Printer", (await changed.GetTextAsync()).ToString().Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("capacity: ", "", StringComparison.Ordinal));
        Assert.Empty(await host.ActionsAsync(provider, changed));
    }

    [Fact]
    public async Task Does_not_keep_a_pool_that_would_stay_too_small()
    {
        using var host = Host("[ExclusiveResource, PooledResource(0)]\n");
        var titles = (await host.ActionsAsync(new ContendedResourceKindCodeFixProvider())).Select(a => a.Title);
        Assert.Equal(["Keep only [ExclusiveResource] on 'Printer'"], titles);
    }

    [Theory]
    [InlineData("Steps.g.cs")]
    [InlineData("Steps.designer.cs")]
    public async Task Does_not_edit_generated_source(string fileName)
    {
        using var host = Host("", fileName);
        Assert.Empty(await host.ActionsAsync(new ContendedResourceKindCodeFixProvider()));
    }

    [Fact]
    public async Task Does_not_offer_for_valid_or_unrelated_types()
    {
        using var host = Host("[PooledResource(2)]\n");
        Assert.Empty(await host.ActionsAsync(new ContendedResourceKindCodeFixProvider()));
    }

    [Fact]
    public async Task Handles_structs_records_and_interfaces()
    {
        using var host = new CodeFixTestHost("""
            using Raun;
            public readonly record struct Port(int Number) : IContendedResource;
            public interface IDevice : IContendedResource { }
            """, useCore: true);
        var provider = new ContendedResourceKindCodeFixProvider();
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(await host.ActionsAsync(provider), a => a.Title == "Add [SharedResource] to 'Port'"), host.Document);
        changed = await CodeFixTestHost.ApplyAsync(Assert.Single(await host.ActionsAsync(provider, changed), a => a.Title == "Add [ExclusiveResource] to 'IDevice'"), changed);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        Assert.Empty(await host.ActionsAsync(provider, changed));
    }

    [Fact]
    public async Task Does_not_remove_a_kind_declared_in_another_file()
    {
        using var host = new CodeFixTestHost("""
            using Raun;
            [ExclusiveResource]
            public sealed partial class Printer : IContendedResource { }
            """, useCore: true);
        host.AddSource("Printer.Part.cs", "[Raun.SharedResource] public sealed partial class Printer { }");
        Assert.Empty(await host.ActionsAsync(new ContendedResourceKindCodeFixProvider()));
    }

    [Fact]
    public async Task Saved_action_refuses_a_changed_document()
    {
        using var host = Host("");
        var actions = await host.ActionsAsync(new ContendedResourceKindCodeFixProvider());
        var source = (await host.Document.GetTextAsync()).ToString();
        var newer = host.Document.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(source.Replace("public sealed class Printer", "[SharedResource] public sealed class Printer", StringComparison.Ordinal)));
        Assert.True(newer.Project.Solution.Workspace.TryApplyChanges(newer.Project.Solution));
        var changed = await CodeFixTestHost.ApplyAsync(actions[0], host.Document);
        Assert.Equal((await newer.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }
}
