using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class UseTeardownContextTests
{
    private static string Step(string registration) => $$"""
        using System.Threading.Tasks;
        using Raun;
        namespace Cleanups;
        public static class Db
        {
            public static Task Delete(int id) => Task.CompletedTask;
        }
        public sealed partial class CleanupGiven : Given<NoWorld>
        {
            [StepName("a row exists")]
            public Task<int> RowExists()
            {
                var ctx = Context;
                var id = 42;
        {{registration}}
                return Task.FromResult(id);
            }
        }
        """;

    public static TheoryData<string, string, string> Rewrites => new()
    {
        {
            // A parameterless cleanup takes the teardown context.
            """
                    ctx.OnTeardown(() =>
                    {
                        // Keep this comment.
                        ctx.Log("deleting");
                        return Db.Delete(id);
                    });
            """,
            """
                    ctx.OnTeardown(teardown =>
                    {
                        // Keep this comment.
                        teardown.Log("deleting");
                        return Db.Delete(id);
                    });
            """,
            "teardown"
        },
        {
            // The kind overload, and a local that holds the step's context.
            """
                    var step = ctx;
                    ctx.OnTeardown(Cleanup.Required, () =>
                    {
                        step?.AddAttachment("deleted", "row");
                        ctx.Log("deleting");
                        return Db.Delete(id);
                    });
            """,
            """
                    var step = ctx;
                    ctx.OnTeardown(Cleanup.Required, teardown =>
                    {
                        teardown?.AddAttachment("deleted", "row");
                        teardown.Log("deleting");
                        return Db.Delete(id);
                    });
            """,
            "teardown"
        },
        {
            // An async cleanup stays async.
            """
                    ctx.OnTeardown(async () => { ctx.Log("deleting"); await Db.Delete(id); });
            """,
            """
                    ctx.OnTeardown(async teardown => { teardown.Log("deleting"); await Db.Delete(id); });
            """,
            "teardown"
        },
        {
            // The cleanup already takes the teardown context: use it.
            """
                    ctx.OnTeardown(cleanup =>
                    {
                        cleanup.Log("deleting");
                        ctx.AddAttachment("deleted", "row");
                        return Db.Delete(id);
                    });
            """,
            """
                    ctx.OnTeardown(cleanup =>
                    {
                        cleanup.Log("deleting");
                        cleanup.AddAttachment("deleted", "row");
                        return Db.Delete(id);
                    });
            """,
            "cleanup"
        },
        {
            """
                    ctx.OnTeardown((ScenarioContext done) => { ctx!.Log("deleting"); return Db.Delete(id); });
            """,
            """
                    ctx.OnTeardown((ScenarioContext done) => { done!.Log("deleting"); return Db.Delete(id); });
            """,
            "done"
        },
        {
            // A discard-named parameter is no name to log through; it gets one.
            """
                    ctx.OnTeardown(_ => { ctx.Log("deleting"); return Db.Delete(id); });
            """,
            """
                    ctx.OnTeardown(teardown => { teardown.Log("deleting"); return Db.Delete(id); });
            """,
            "teardown"
        },
        {
            // A name already in scope is not reused.
            """
                    var teardown = "taken";
                    ctx.OnTeardown(() => { ctx.Log(teardown); return Db.Delete(id); });
            """,
            """
                    var teardown = "taken";
                    ctx.OnTeardown(teardown2 => { teardown2.Log(teardown); return Db.Delete(id); });
            """,
            "teardown2"
        },
    };

    [Theory]
    [MemberData(nameof(Rewrites))]
    public async Task Rewrites_the_cleanup_to_use_the_teardown_context(string before, string after, string parameter)
    {
        using var host = new CodeFixTestHost(Step(before), useCore: true);
        var provider = new UseTeardownContextCodeFixProvider();
        var action = Assert.Single(await host.ActionsAsync(provider));
        Assert.Equal($"Use the teardown context '{parameter}'", action.Title);

        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);

        Assert.Equal(Step(after), (await changed.GetTextAsync()).ToString());
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        Assert.Empty(await host.ActionsAsync(provider, changed));
        Assert.Null(provider.GetFixAllProvider());
    }

    [Theory]
    // An anonymous method has no parameter to add without restating its signature.
    [InlineData("""ctx.OnTeardown(delegate { ctx.Log("deleting"); return Db.Delete(id); });""")]
    // The parameter's name means another context where the step's is used.
    [InlineData("""ctx.OnTeardown(t => { System.Func<ScenarioContext, Task> inner = t => { ctx.Log("deleting"); return Db.Delete(id); }; return inner(t); });""")]
    // nameof names the variable, not the context.
    [InlineData("""ctx.OnTeardown(() => { System.Console.WriteLine(nameof(ctx)); return Db.Delete(id); });""")]
    // Assigning to the captured variable is not a use of the context.
    [InlineData("""ctx.OnTeardown(() => { ctx = null!; return Db.Delete(id); });""")]
    public async Task Refuses_shapes_it_cannot_rewrite_faithfully(string registration)
    {
        using var host = new CodeFixTestHost(Step(registration), useCore: true);
        Assert.Empty(await host.ActionsAsync(new UseTeardownContextCodeFixProvider()));
    }

    [Theory]
    [InlineData("""ctx.OnTeardown(() => Db.Delete(id));""")]
    [InlineData("""ctx.OnTeardown(teardown => { teardown.Log("deleting"); return Db.Delete(id); });""")]
    [InlineData("""ctx.OnTeardown(() => { ScenarioContext.Current?.Log("deleting"); return Db.Delete(id); });""")]
    [InlineData("""ctx.Log("created"); ctx.OnTeardown(() => Db.Delete(id));""")]
    public async Task Not_offered_where_the_cleanup_is_clean(string registration)
    {
        using var host = new CodeFixTestHost(Step(registration), useCore: true);
        Assert.Empty(await host.ActionsAsync(new UseTeardownContextCodeFixProvider()));
    }

    [Theory]
    [InlineData("Steps.g.cs")]
    [InlineData("Steps.designer.cs")]
    public async Task Does_not_edit_generated_source(string fileName)
    {
        using var host = new CodeFixTestHost(Step("""ctx.OnTeardown(() => { ctx.Log("deleting"); return Db.Delete(id); });"""), fileName, useCore: true);
        Assert.Empty(await host.ActionsAsync(new UseTeardownContextCodeFixProvider()));
    }

    [Fact]
    public async Task Saved_action_refuses_a_changed_document()
    {
        var source = Step("""ctx.OnTeardown(() => { ctx.Log("deleting"); return Db.Delete(id); });""");
        using var host = new CodeFixTestHost(source, useCore: true);
        var action = Assert.Single(await host.ActionsAsync(new UseTeardownContextCodeFixProvider()));
        var newer = host.Document.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(source.Replace("deleting", "removing", StringComparison.Ordinal)));
        Assert.True(newer.Project.Solution.Workspace.TryApplyChanges(newer.Project.Solution));

        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);

        Assert.Equal((await newer.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }
}
