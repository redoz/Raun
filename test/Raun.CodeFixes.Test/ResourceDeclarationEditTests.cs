using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class ResourceDeclarationEditTests
{
    [Theory]
    [InlineData("Raun.ReadAttribute")]
    [InlineData("Raun.UpdatedAttribute")]
    public async Task Creates_nested_role_with_selected_resource_and_action(string action)
    {
        using var host = new CodeFixTestHost("""
            namespace Clinic;
            public sealed class Patient { }
            public sealed class Booked : Raun.CreatedAttribute
            {
                // Domain documentation survives.
                public const string Description = "Booked";
            }
            public sealed class Steps : Raun.When
            {
                [return: Booked]
                public Patient Book([Booked.Patient] Patient patient) => patient;
            }
            """);
        var owner = (await host.Document.GetSyntaxRootAsync())!.DescendantNodes()
            .OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "Booked");
        var changed = await ResourceDeclarationEdits.AddRoleAsync(host.Document, owner.Span,
            "Patient", "global::Clinic.Patient", "global::" + action, CancellationToken.None);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        var compilation = (await changed.Project.GetCompilationAsync())!;
        var marker = compilation.GetTypeByMetadataName("Clinic.Booked+PatientAttribute");
        Assert.NotNull(marker);
        Assert.Equal("Raun.ResourceLinkAttribute<Clinic.Patient, " + action + ">", marker.BaseType!.ToDisplayString());
        Assert.Contains("// Domain documentation survives.", (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Does_not_overwrite_or_duplicate_existing_role()
    {
        const string source = "public sealed class Booked : Raun.CreatedAttribute { public sealed class PatientAttribute { } }";
        using var host = new CodeFixTestHost(source);
        var owner = (await host.Document.GetSyntaxRootAsync())!.DescendantNodes().OfType<ClassDeclarationSyntax>().First();
        var changed = await ResourceDeclarationEdits.AddRoleAsync(host.Document, owner.Span,
            "Patient", "string", "global::Raun.ReadAttribute", CancellationToken.None);
        Assert.Equal(source, (await changed.GetTextAsync()).ToString());
    }
    [Fact]
    public async Task Refuses_to_modify_generated_owner()
    {
        const string source = "public sealed class Booked : Raun.CreatedAttribute { }";
        using var host = new CodeFixTestHost(source, "Owner.designer.cs");
        var owner = (await host.Document.GetSyntaxRootAsync())!.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();
        var changed = await ResourceDeclarationEdits.AddRoleAsync(host.Document, owner.Span, "Patient", "string", "global::Raun.ReadAttribute", CancellationToken.None);
        Assert.Equal(source, (await changed.GetTextAsync()).ToString());
    }}

