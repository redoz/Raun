using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class ResourceParameterEditTests
{
    private const string Declarations = """
        public sealed class Patient { }
        public sealed class Booked : Raun.CreatedAttribute
        {
            public sealed class PatientAttribute : Raun.ResourceLinkAttribute<Patient, Raun.ReadAttribute> { }
        }
        """;

    [Fact]
    public async Task Adds_required_parameter_before_optional_and_preserves_call_argument_binding()
    {
        using var host = new CodeFixTestHost(Declarations + """
            public sealed class Steps : Raun.When
            {
                [return: Booked]
                public Patient Book(int count = 1) => new Patient();
                public Patient Caller() => Book(42);
            }
            """);
        var changed = await AddAsync(host, "patient");
        var root = (await changed.GetSyntaxRootAsync())!;
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Book");
        Assert.Equal("patient", method.ParameterList.Parameters[0].Identifier.ValueText);
        Assert.Null(method.ParameterList.Parameters[0].Default);
        Assert.Equal("count", method.ParameterList.Parameters[1].Identifier.ValueText);
        var call = Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>());
        Assert.Equal("count", call.ArgumentList.Arguments[0].NameColon!.Name.Identifier.ValueText);
        Assert.Equal("42", call.ArgumentList.Arguments[0].Expression.ToString());
        var errors = (await changed.Project.GetCompilationAsync())!.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.All(errors, diagnostic => Assert.Equal("CS7036", diagnostic.Id));
        Assert.Single(errors);
    }

    [Theory]
    [InlineData("int patient", "patient2")]
    [InlineData("int patient, int patient2", "patient3")]
    public async Task Chooses_collision_free_name_and_compiles_without_callers(string parameters, string expectedName)
    {
        using var host = new CodeFixTestHost(Declarations + $"public sealed class Steps : Raun.When {{ public Patient Book({parameters}) => new Patient(); }}");
        var changed = await AddAsync(host, "patient");
        await CodeFixTestHost.AssertCompilesAsync(changed);
        var method = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        Assert.Equal(expectedName, method.ParameterList.Parameters.Last().Identifier.ValueText);
        Assert.Equal("global::Booked.PatientAttribute", Assert.Single(method.ParameterList.Parameters.Last().AttributeLists).Attributes.Single().Name.ToString());
    }

    [Fact]
    public async Task Adds_typed_key_for_identity_only_target()
    {
        using var host = new CodeFixTestHost(Declarations + "public sealed class Steps : Raun.When { public Patient Book() => new Patient(); }");
        var method = (await host.Document.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var changed = await ResourceParameterEdits.AddAsync(host.Document, method.Span, "patient", "string",
            "global::Booked.PatientAttribute", "global::Patient", CancellationToken.None);
        await CodeFixTestHost.AssertCompilesAsync(changed);
        var parameter = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<ParameterSyntax>().Single();
        Assert.Equal("string", parameter.Type!.ToString());
        Assert.Contains(parameter.AttributeLists.SelectMany(a => a.Attributes), a => a.Name.ToString() == "global::Raun.ResourceKeyAttribute<global::Patient>");
    }

    [Fact]
    public async Task Adds_parameter_before_params_and_preserves_expanded_values()
    {
        using var host = new CodeFixTestHost(Declarations + """
            public sealed class Steps : Raun.When
            {
                public Patient Book(params string[] notes) => new Patient();
                public Patient Caller() => Book("first", "second");
            }
            """);
        var changed = await AddAsync(host, "patient");
        var root = (await changed.GetSyntaxRootAsync())!;
        var call = Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>());
        var argument = Assert.Single(call.ArgumentList.Arguments);
        Assert.Equal("notes", argument.NameColon!.Name.Identifier.ValueText);
        var array = Assert.IsType<ArrayCreationExpressionSyntax>(argument.Expression);
        Assert.Equal(new[] { "\"first\"", "\"second\"" }, array.Initializer!.Expressions.Select(e => e.ToString()));
        var errors = (await changed.Project.GetCompilationAsync())!.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS7036", Assert.Single(errors).Id);
    }

    private static async Task<Document> AddAsync(CodeFixTestHost host, string name)
    {
        var method = (await host.Document.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Book");
        return await ResourceParameterEdits.AddAsync(host.Document, method.Span, name, "global::Patient",
            "global::Booked.PatientAttribute", null, CancellationToken.None);
    }
    [Fact]
    public async Task Preserves_nested_recursive_call_arguments()
    {
        using var host = new CodeFixTestHost(Declarations + """
            public sealed class Steps : Raun.When
            {
                public Patient Book(Patient prior = null) => Book(Book(null));
            }
            """);
        var changed = await AddAsync(host, "patient");
        var calls = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<InvocationExpressionSyntax>().ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Equal("prior", calls[0].ArgumentList.Arguments[0].NameColon!.Name.Identifier.ValueText);
        Assert.Equal("prior", calls[1].ArgumentList.Arguments[0].NameColon!.Name.Identifier.ValueText);
        var errors = (await changed.Project.GetCompilationAsync())!.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.NotEmpty(errors);
        Assert.All(errors, diagnostic => Assert.Equal("CS7036", diagnostic.Id));
    }

    [Fact]
    public async Task Preserves_argument_comments()
    {
        using var host = new CodeFixTestHost(Declarations + """
            public sealed class Steps : Raun.When
            {
                public Patient Book(int count = 1, int priority = 2) => new Patient();
                public Patient Caller() => Book(42, /* user intent */ 99);
            }
            """);
        var changed = await AddAsync(host, "patient");
        Assert.Contains("/* user intent */", (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Preserves_callers_in_other_source_documents()
    {
        using var host = new CodeFixTestHost(Declarations + "public sealed class Steps : Raun.When { public Patient Book(int count = 1) => new Patient(); }");
        var caller = host.AddSource("Caller.cs", "public static class Caller { public static Patient Call(Steps steps) => steps.Book(42); }");
        var changed = await AddAsync(host, "patient");
        var changedCaller = changed.Project.Solution.GetDocument(caller.Id)!;
        var call = (await changedCaller.GetSyntaxRootAsync())!.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        Assert.Equal("count", call.ArgumentList.Arguments[0].NameColon!.Name.Identifier.ValueText);
        Assert.Equal("42", call.ArgumentList.Arguments[0].Expression.ToString());
        var errors = (await changed.Project.GetCompilationAsync())!.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS7036", Assert.Single(errors).Id);
    }

    [Fact]
    public async Task Does_not_rewrite_generated_callers()
    {
        using var host = new CodeFixTestHost(Declarations + "public sealed class Steps : Raun.When { public Patient Book(int count = 1) => new Patient(); }");
        const string source = "// <auto-generated/>\npublic static class Caller { public static Patient Call(Steps steps) => steps.Book(42); }";
        var caller = host.AddSource("Caller.g.cs", source);
        var changed = await AddAsync(host, "patient");
        Assert.Equal(source, (await changed.Project.Solution.GetDocument(caller.Id)!.GetTextAsync()).ToString());
        Assert.Equal((await host.Document.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Refuses_signature_change_that_redirects_a_caller_to_another_overload()
    {
        using var host = new CodeFixTestHost(Declarations + """
            public sealed class Steps : Raun.When
            {
                public Patient Book(int count = 1) => new Patient();
                public Patient Book(long count) => new Patient();
                public Patient Caller() => Book(42);
            }
            """);
        var method = (await host.Document.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "Book" && m.ParameterList.Parameters[0].Type!.ToString() == "int");
        var changed = await ResourceParameterEdits.AddAsync(host.Document, method.Span, "patient", "global::Patient",
            "global::Booked.PatientAttribute", null, CancellationToken.None);
        Assert.Equal((await host.Document.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Refuses_to_modify_generated_signature()
    {
        using var host = new CodeFixTestHost(Declarations + "public sealed class Steps : Raun.When { public Patient Book() => new Patient(); }", "Steps.g.i.cs");
        var changed = await AddAsync(host, "patient");
        Assert.Equal((await host.Document.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task Refuses_method_group_that_can_rebind_to_another_overload()
    {
        using var host = new CodeFixTestHost(Declarations + """
            public sealed class Steps : Raun.When
            {
                public Patient Book(string value) => new Patient();
                public Patient Book(object value) => new Patient();
                public System.Func<string, Patient> Caller() => Book;
            }
            """);
        var method = (await host.Document.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "Book" && m.ParameterList.Parameters[0].Type!.ToString() == "string");
        var changed = await ResourceParameterEdits.AddAsync(host.Document, method.Span, "patient", "global::Patient",
            "global::Booked.PatientAttribute", null, CancellationToken.None);
        Assert.Equal((await host.Document.GetTextAsync()).ToString(), (await changed.GetTextAsync()).ToString());
    }
    [Fact]
    public async Task Inserts_required_parameter_before_trailing_cancellation_token()
    {
        using var host = new CodeFixTestHost(Declarations + """
            public sealed class Steps : Raun.When
            {
                public Patient Book(System.Threading.CancellationToken cancellationToken) => new Patient();
            }
            """);
        var changed = await AddAsync(host, "patient");
        var method = (await changed.GetSyntaxRootAsync())!.DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        Assert.Equal(new[] { "patient", "cancellationToken" }, method.ParameterList.Parameters.Select(p => p.Identifier.ValueText));
        await CodeFixTestHost.AssertCompilesAsync(changed);
    }
}
