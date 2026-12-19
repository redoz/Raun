using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class DeclareResourceAccessTests
{
    [Theory]
    [InlineData("ResourceAttribute", "Resource")]
    [InlineData("ResourceAttribute<T>", "Resource<int>")]
    [InlineData("ResourceLinkAttribute<T, U>", "ResourceLink<int, int>")]
    public async Task Foreign_lookalikes_do_not_hide_the_missing_return_action(string declaration, string usage)
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + $$"""
            namespace Raun { public sealed class {{declaration}} : System.Attribute { } }
            public sealed class Steps : When
            {
                [return: {{usage}}]
                public Task<Booking> Book([Read] Patient patient) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var actions = await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider());
        var action = Assert.Single(actions, a => a.Title == "Add [return: Created] to 'Book'");
        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    private static CodeFixTestHost Host(string parameters, string returnAttribute = "[return: Created]", string fileName = "Steps.cs")
        => new(ResourceSources.Models + $$"""
            public sealed class Steps : When
            {
                // Keep this comment.
                {{(returnAttribute.Length == 0 ? "" : returnAttribute + "\n    ")}}public Task<Booking> Book({{parameters}}) => Task.FromResult(new Booking("b"));
            }
            """, fileName, useCore: true);

    [Theory]
    [InlineData("Read")]
    [InlineData("Updated")]
    [InlineData("Deleted")]
    public async Task Offers_each_parameter_access_as_an_explicit_choice(string access)
    {
        using var host = Host("[Read] Patient patient, /* keep */ Slot slot");
        var provider = new DeclareResourceAccessCodeFixProvider();
        var actions = await host.ActionsAsync(provider);
        Assert.Equal(
            ["Add [Read] to parameter 'slot'", "Add [Updated] to parameter 'slot'", "Add [Deleted] to parameter 'slot'",
                "Add [Reserved] (Update) to parameter 'slot'"],
            actions.Select(a => a.Title));
        var changed = await CodeFixTestHost.ApplyChangingAsync(Assert.Single(actions, a => a.Title == $"Add [{access}] to parameter 'slot'"), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var text = (await changed.GetTextAsync()).ToString();
        Assert.Contains($"Book([Read] Patient patient, /* keep */ [{access}] Slot slot)", text);
        Assert.Contains("// Keep this comment.", text);
        Assert.Empty(await host.ActionsAsync(provider, changed));
        Assert.Null(provider.GetFixAllProvider());
    }

    [Theory]
    [InlineData("Created")]
    [InlineData("Read")]
    [InlineData("Updated")]
    public async Task Offers_each_return_access_as_an_explicit_choice(string access)
    {
        using var host = Host("[Read] Patient patient", returnAttribute: "");
        var provider = new DeclareResourceAccessCodeFixProvider();
        var actions = await host.ActionsAsync(provider);
        Assert.Equal(
            ["Add [return: Created] to 'Book'", "Add [return: Read] to 'Book'", "Add [return: Updated] to 'Book'",
                "Add [return: Reserved] (Update) to 'Book'"],
            actions.Select(a => a.Title));
        var changed = await CodeFixTestHost.ApplyChangingAsync(Assert.Single(actions, a => a.Title == $"Add [return: {access}] to 'Book'"), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var text = (await changed.GetTextAsync()).ToString();
        Assert.Contains($"// Keep this comment.\n    [return: {access}]\n    public Task<Booking> Book(", text.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Empty(await host.ActionsAsync(provider, changed));
    }

    [Fact]
    public async Task Domain_action_is_applied_by_its_own_name()
    {
        using var host = Host("[Read] Patient patient, Slot slot");
        var actions = await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider());
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(actions, a => a.Title == "Add [Reserved] (Update) to parameter 'slot'"), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        Assert.Contains("[Reserved] Slot slot", (await changed.GetTextAsync()).ToString());
    }

    [Theory]
    [InlineData("Slot[] slots", "slots")]
    [InlineData("System.Collections.Generic.IReadOnlyList<Slot> slots", "slots")]
    [InlineData("System.Collections.Generic.List<Slot> slots", "slots")]
    [InlineData("[ResourceKey<Slot>] string slot", "slot")]
    [InlineData("PatientRow row", "row")]
    public async Task Handles_every_resource_shaped_parameter(string parameter, string name)
    {
        using var host = Host("[Read] Patient patient, " + parameter);
        var actions = await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider());
        var changed = await CodeFixTestHost.ApplyChangingAsync(Assert.Single(actions, a => a.Title == $"Add [Read] to parameter '{name}'"), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    [Fact]
    public async Task Handles_a_collection_return_and_a_plain_return()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Steps : When
            {
                public Task<Booking[]> Many([Read] Patient patient) => Task.FromResult<Booking[]>([]);
                public ValueTask<Booking> One([Read] Patient patient) => new(new Booking("b"));
            }
            """, useCore: true);
        var actions = await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider());
        Assert.Equal(8, actions.Count);
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(actions, a => a.Title == "Add [return: Created] to 'Many'"), host.Document);
        changed = await CodeFixTestHost.ApplyAsync(Assert.Single(await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider(), changed),
            a => a.Title == "Add [return: Read] to 'One'"), changed);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    [Fact]
    public async Task Qualifies_the_attribute_when_Raun_is_not_imported()
    {
        using var host = new CodeFixTestHost("""
            namespace Clinic
            {
                public sealed record Slot(string Id) : global::Raun.IResource<Slot>
                {
                    public static global::Raun.ResourceKey KeyFor(Slot value) => new(value.Id);
                }
                public sealed class Steps : global::Raun.When
                {
                    [global::Raun.StepName("book {slot}")]
                    public void Book(Slot slot) { }
                }
            }
            """, useCore: true);
        var actions = await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider());
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(actions, a => a.Title == "Add [Read] to parameter 'slot'"), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    [Fact]
    public async Task Does_not_offer_actions_the_attribute_usage_forbids_or_unrelated_parameters()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            [System.AttributeUsage(System.AttributeTargets.ReturnValue)]
            public sealed class Issued : CreatedAttribute { }
            [System.AttributeUsage(System.AttributeTargets.Parameter)]
            public sealed class Checked : ReadAttribute { }
            public sealed class Steps : When
            {
                [return: Created]
                public Task<Booking> Book([Read] Patient patient, Slot slot, string note, int count) => Task.FromResult(new Booking("b"));
                public Task<Booking> Make([Read] Patient patient) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var titles = (await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider())).Select(a => a.Title).ToArray();
        Assert.Contains("Add [Checked] (Read) to parameter 'slot'", titles);
        Assert.DoesNotContain("Add [Issued] (Create) to parameter 'slot'", titles);
        Assert.Contains("Add [return: Issued] (Create) to 'Make'", titles);
        Assert.DoesNotContain("Add [return: Checked] (Read) to 'Make'", titles);
        Assert.DoesNotContain(titles, t => t.Contains("'note'", StringComparison.Ordinal) || t.Contains("'count'", StringComparison.Ordinal));
        Assert.DoesNotContain(titles, t => t.Contains("Deleted] to 'Make'", StringComparison.Ordinal)
            || t.Contains("[Created] to parameter", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Steps.g.cs")]
    [InlineData("Steps.generated.cs")]
    public async Task Does_not_edit_generated_source(string fileName)
    {
        using var host = Host("[Read] Patient patient, Slot slot", fileName: fileName);
        Assert.Empty(await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider()));
    }

    [Fact]
    public async Task Saved_action_refuses_a_changed_document()
    {
        using var host = Host("[Read] Patient patient, Slot slot");
        var actions = await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider());
        var source = (await host.Document.GetTextAsync()).ToString();
        var newer = host.Document.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(source.Replace("Slot slot", "[Read] Slot slot", StringComparison.Ordinal)));
        Assert.True(newer.Project.Solution.Workspace.TryApplyChanges(newer.Project.Solution));
        var changed = await CodeFixTestHost.ApplyAsync(actions[0], host.Document);
        Assert.Equal((await newer.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Adds_return_access_after_existing_attributes()
    {
        using var host = Host("[Read] Patient patient", returnAttribute: "[StepName(\"book for {patient}\")]");
        var actions = await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider());
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(actions, a => a.Title == "Add [return: Created] to 'Book'"), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var method = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Book");
        Assert.Equal(["StepName(\"book for {patient}\")", "Created"],
            method.AttributeLists.Select(list => list.Attributes.Single().ToString()));
    }

    [Fact]
    public async Task Adds_return_access_without_copying_a_trailing_comment()
    {
        using var host = Host("[Read] Patient patient", returnAttribute: "[StepName(\"book for {patient}\")] // why");
        var actions = await host.ActionsAsync(new DeclareResourceAccessCodeFixProvider());

        var changed = await CodeFixTestHost.ApplyChangingAsync(Assert.Single(actions, a => a.Title == "Add [return: Created] to 'Book'"), host.Document);

        var text = (await changed.GetTextAsync()).ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("    [StepName(\"book for {patient}\")] // why\n    [return: Created]\n    public Task<Booking> Book(", text);
    }
}
