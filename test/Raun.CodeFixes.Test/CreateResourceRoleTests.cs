using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class CreateResourceRoleTests
{
    [Theory]
    [InlineData("Patient", "")]
    [InlineData("PatientRow", "")]
    [InlineData("string", "[ResourceKey<Patient>]")]
    [InlineData("PatientRow[]", "")]
    public async Task Creates_canonical_nested_role_with_explicit_target_action(string type, string key)
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + $$"""
            public sealed class Booked : CreatedAttribute { }
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book({{key}} [Booked.Patient] {{type}} patient) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var actions = await host.ActionsAsync(new CreateResourceRoleCodeFixProvider());
        var action = Assert.Single(actions, a => a.Title == "Create Booked.Patient using Read (Read)");
        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var marker = (await changed.Project.GetCompilationAsync())!.GetTypeByMetadataName("Booked+PatientAttribute")!;
        Assert.Equal("Raun.ResourceLinkAttribute<Patient, Raun.ReadAttribute>", marker.BaseType!.ToDisplayString());
        Assert.Empty(await host.ActionsAsync(new CreateResourceRoleCodeFixProvider(), changed));
    }

    [Fact]
    public async Task Offers_named_domain_action_without_guessing_from_role_name()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Booked : CreatedAttribute { }
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book([Booked.Slot] Slot slot) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var actions = await host.ActionsAsync(new CreateResourceRoleCodeFixProvider());
        Assert.Contains(actions, a => a.Title == "Create Booked.Slot using Read (Read)");
        var selected = Assert.Single(actions, a => a.Title == "Create Booked.Slot using Reserved (Update)");
        var changed = await CodeFixTestHost.ApplyAsync(selected, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    [Fact]
    public async Task Does_not_infer_resource_from_an_unannotated_string_name()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Booked : CreatedAttribute { }
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book([Booked.Patient] string patient) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        Assert.Empty(await host.ActionsAsync(new CreateResourceRoleCodeFixProvider()));
    }
    [Theory]
    [InlineData("public", "Patient(42)")]
    [InlineData("internal", "Patient")]
    public async Task Does_not_offer_a_role_declaration_that_adds_compiler_errors(string accessibility, string usage)
    {
        var models = ResourceSources.Models.Replace("public sealed record Patient(", accessibility + " sealed record Patient(", StringComparison.Ordinal);
        using var host = new CodeFixTestHost(models + $$"""
            public sealed class Booked : CreatedAttribute { }
            internal sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book([Booked.{{usage}}] Patient patient) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        Assert.Empty(await host.ActionsAsync(new CreateResourceRoleCodeFixProvider()));
    }

    [Fact]
    public async Task Inserts_into_first_editable_partial_declaration_and_preserves_comments()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book([Booked.Patient] Patient patient) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var first = host.AddSource("A.Owner.cs", "// owner documentation\npublic sealed partial class Booked : Raun.CreatedAttribute { /* retain */ }");
        var second = host.AddSource("B.Owner.cs", "public sealed partial class Booked { }");
        var selected = Assert.Single(await host.ActionsAsync(new CreateResourceRoleCodeFixProvider()),
            action => action.Title == "Create Booked.Patient using Read (Read)");
        var changed = await CodeFixTestHost.ApplyAsync(selected, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var changedFirst = (await changed.Project.Solution.GetDocument(first.Id)!.GetTextAsync()).ToString();
        Assert.Contains("PatientAttribute", changedFirst);
        Assert.Contains("// owner documentation", changedFirst);
        Assert.Contains("/* retain */", changedFirst);
        Assert.Equal((await second.GetTextAsync()).ToString(), (await changed.Project.Solution.GetDocument(second.Id)!.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Refuses_to_invent_a_missing_role_on_a_metadata_owner()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book([Booked.Patient] Patient patient) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        await host.AddMetadataAsync("public sealed class Booked : Raun.CreatedAttribute { }");
        Assert.Empty(await host.ActionsAsync(new CreateResourceRoleCodeFixProvider()));
    }
}
