using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class BindResourceRolesTests
{
    private const string Owner = """
        public sealed class Booked : CreatedAttribute
        {
            public sealed class PatientAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { }
            public sealed class SlotAttribute : ResourceLinkAttribute<Slot, Reserved> { }
        }
        """;

    [Fact]
    public async Task Binds_all_unique_canonical_parameters_in_one_proposed_edit()
    {
        using var host = Host("PatientRow patient, Slot slot");
        var actions = await host.ActionsAsync(new BindResourceRolesCodeFixProvider());
        var action = Assert.Single(actions, a => a.Title == "Bind Booked relationships to parameters");
        var changed = await CodeFixTestHost.ApplyChangingAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var method = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Book");
        Assert.Contains("Booked.PatientAttribute", method.ParameterList.Parameters[0].ToString());
        Assert.Contains("Booked.SlotAttribute", method.ParameterList.Parameters[1].ToString());
        Assert.Empty(await host.ActionsAsync(new BindResourceRolesCodeFixProvider(), changed));
    }

    [Fact]
    public async Task Multiple_candidates_require_explicit_parameter_choice()
    {
        using var host = Host("[Booked.Patient] Patient patient, [Read] Slot slot, [Read] Slot alternative");
        var actions = await host.ActionsAsync(new BindResourceRolesCodeFixProvider());
        Assert.Equal(2, actions.Count);
        Assert.Contains(actions, a => a.Title == "Bind Booked.Slot to slot");
        var selected = Assert.Single(actions, a => a.Title == "Bind Booked.Slot to alternative");
        var changed = await CodeFixTestHost.ApplyAsync(selected, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var method = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Book");
        Assert.Equal("Read", Assert.Single(method.ParameterList.Parameters[1].AttributeLists).Attributes.Single().Name.ToString());
        Assert.Contains("LinkAttribute<global::Booked>", method.ParameterList.Parameters[2].ToString());
        Assert.Contains("[Booked.Patient] Patient patient", (await changed.GetTextAsync()).ToString());
    }

    [Theory]
    [InlineData("[ResourceKey<Patient>] string patient")]
    [InlineData("PatientRow[] patient")]
    public async Task Binds_typed_keys_and_supported_collections(string parameter)
    {
        using var host = Host(parameter + ", [Booked.Slot] Slot slot");
        var action = Assert.Single(await host.ActionsAsync(new BindResourceRolesCodeFixProvider()));
        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    [Fact]
    public async Task Preserves_explicit_parameter_effect_with_raw_link()
    {
        using var host = Host("[Read] Patient patient, [Booked.Slot] Slot slot");
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(await host.ActionsAsync(new BindResourceRolesCodeFixProvider())), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var text = (await changed.GetTextAsync()).ToString();
        Assert.Contains("[Read]", text);
        Assert.Contains("LinkAttribute<global::Booked>", text);
        Assert.DoesNotContain("[global::Booked.PatientAttribute]", text);
    }

    [Fact]
    public async Task Offers_parameter_when_no_candidate_exists_and_does_not_supply_caller_values()
    {
        using var host = Host("[Booked.Patient] Patient patient, int count = 1", "public Task<Booking> Caller(Patient p) => Book(p, 42);");
        var actions = await host.ActionsAsync(new BindResourceRolesCodeFixProvider());
        var action = Assert.Single(actions, a => a.Title.StartsWith("Add Slot slot parameter for Booked.Slot", StringComparison.Ordinal));
        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);
        var method = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Book");
        Assert.Equal("slot", method.ParameterList.Parameters[1].Identifier.ValueText);
        Assert.Equal("count", method.ParameterList.Parameters[2].Identifier.ValueText);
        var errors = (await changed.Project.GetCompilationAsync())!.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS7036", Assert.Single(errors).Id);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
    }

    [Fact]
    public async Task Opaque_strings_do_not_suppress_missing_parameter_offer()
    {
        using var host = Host("string patient, [Booked.Slot] Slot slot");
        var action = Assert.Single(await host.ActionsAsync(new BindResourceRolesCodeFixProvider()));
        Assert.StartsWith("Add Patient patient", action.Title);
        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        Assert.Contains("patient2", (await changed.GetTextAsync()).ToString());
    }

    private static CodeFixTestHost Host(string parameters, string caller = "") => new(ResourceSources.Models + Owner + $$"""
        public sealed class Steps : When
        {
            [return: Booked]
            public Task<Booking> Book({{parameters}}) => Task.FromResult(new Booking("b"));
            {{caller}}
        }
        """, useCore: true);
    [Fact]
    public async Task Identity_only_missing_target_offers_typed_key_parameter()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Tenant : IResource { }
            public sealed class Booked : CreatedAttribute
            { public sealed class TenantAttribute : ResourceLinkAttribute<Tenant, ReadAttribute> { } }
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book() => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var action = Assert.Single(await host.ActionsAsync(new BindResourceRolesCodeFixProvider()));
        Assert.StartsWith("Add typed Tenant key", action.Title);
        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var parameter = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Book").ParameterList.Parameters.Single();
        Assert.Equal("string", parameter.Type!.ToString());
        Assert.Contains("ResourceKeyAttribute<global::Tenant>", parameter.ToString());
    }

    [Fact]
    public async Task Two_missing_roles_do_not_reuse_one_newly_added_parameter()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Booked : CreatedAttribute
            {
                public sealed class PatientAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { }
                public sealed class GuardianAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { }
            }
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book() => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var provider = new BindResourceRolesCodeFixProvider();
        var first = Assert.Single(await host.ActionsAsync(provider), a => a.Title.StartsWith("Add Patient patient parameter", StringComparison.Ordinal));
        var changed = await CodeFixTestHost.ApplyAsync(first, host.Document);
        var second = Assert.Single(await host.ActionsAsync(provider, changed));
        Assert.StartsWith("Add Patient guardian parameter", second.Title);
        changed = await CodeFixTestHost.ApplyAsync(second, changed);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        var method = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Book");
        Assert.Equal(new[] { "patient", "guardian" }, method.ParameterList.Parameters.Select(p => p.Identifier.ValueText));
    }

    [Fact]
    public async Task Existing_raw_binding_is_preserved_and_only_missing_role_is_bound()
    {
        using var host = Host("[Read, Link<Booked>(\"Patient\")] Patient patient, Slot slot");
        var changed = await CodeFixTestHost.ApplyAsync(Assert.Single(await host.ActionsAsync(new BindResourceRolesCodeFixProvider())), host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        Assert.Contains("[Read, Link<Booked>(\"Patient\")] Patient patient", (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Shared_unique_candidate_still_offers_explicit_role_choice()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Booked : CreatedAttribute
            {
                public sealed class PatientAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { }
                public sealed class GuardianAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { }
            }
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book(Patient value) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var actions = await host.ActionsAsync(new BindResourceRolesCodeFixProvider());
        Assert.Contains(actions, a => a.Title == "Bind Booked.Patient to value");
        Assert.Contains(actions, a => a.Title == "Bind Booked.Guardian to value");
    }

    [Fact]
    public async Task Signature_addition_tracks_method_after_an_earlier_caller_changes_length()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Booked : CreatedAttribute
            { public sealed class PatientAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { } }
            public sealed class Steps : When
            {
                public Task<Booking> Caller(Booking previous) => Book(previous);
                [return: Booked]
                public Task<Booking> Book([Booked] Booking previous) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var actions = await host.ActionsAsync(new BindResourceRolesCodeFixProvider());
        var action = actions.First(a => a.Title.StartsWith("Add Patient patient parameter", StringComparison.Ordinal));
        var changed = await CodeFixTestHost.ApplyAsync(action, host.Document);
        Assert.Contains("LinkAttribute<global::Booked>", (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Saved_choice_recomputes_changed_mapping_in_another_document_without_duplicate_edits()
    {
        using var host = new CodeFixTestHost("""
            using Raun;
            using System.Threading.Tasks;
            public sealed class Booked : CreatedAttribute
            { public sealed class PatientAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { } }
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book([Read] Patient patient, [Read] PatientRow row) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        var models = host.AddSource("Models.cs", ResourceSources.Models);
        var provider = new BindResourceRolesCodeFixProvider();
        var saved = Assert.Single(await host.ActionsAsync(provider), a => a.Title == "Bind Booked.Patient to patient");
        var edited = models.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(ResourceSources.Models.Replace(", IResourceAlternate<PatientRow>", "", StringComparison.Ordinal)));
        Assert.True(edited.Project.Solution.Workspace.TryApplyChanges(edited.Project.Solution));
        var changed = await CodeFixTestHost.ApplyAsync(saved, host.Document);
        var parameter = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<ParameterSyntax>().Single(p => p.Identifier.ValueText == "patient");
        Assert.Single(parameter.AttributeLists.SelectMany(a => a.Attributes), a => a.Name.ToString().Contains("LinkAttribute", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refuses_signature_change_of_an_implicit_interface_implementation()
    {
        using var host = new CodeFixTestHost(ResourceSources.Models + """
            public sealed class Booked : CreatedAttribute
            {
                public sealed class PatientAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { }
            }
            public interface IBook { Task<Booking> Book(); }
            public sealed class Steps : When, IBook
            {
                [return: Booked]
                public Task<Booking> Book() => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        Assert.Empty(await host.ActionsAsync(new BindResourceRolesCodeFixProvider()));
    }
    [Fact]
    public async Task Binds_a_declared_role_from_a_metadata_owner()
    {
        using var host = new CodeFixTestHost("""
            using Raun;
            using System.Threading.Tasks;
            public sealed class Steps : When
            {
                [return: Booked]
                public Task<Booking> Book([Read] Patient patient) => Task.FromResult(new Booking("b"));
            }
            """, useCore: true);
        await host.AddMetadataAsync(ResourceSources.Models + """
            public sealed class Booked : CreatedAttribute
            {
                public sealed class PatientAttribute : ResourceLinkAttribute<Patient, ReadAttribute> { }
            }
            """);
        var selected = Assert.Single(await host.ActionsAsync(new BindResourceRolesCodeFixProvider()));
        var changed = await CodeFixTestHost.ApplyAsync(selected, host.Document);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        await CodeFixTestHost.AssertAnalyzerCleanAsync(changed);
        Assert.Contains("LinkAttribute<global::Booked>", (await changed.GetTextAsync()).ToString());
    }
}
