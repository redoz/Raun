using Raun.Model;
using Xunit;

namespace Raun.Generator.Test;

/// <summary>
/// A call may list the values of a <c>params</c> parameter. The title and the resource claims then read
/// the collection the step receives, and each value is still evaluated once.
/// </summary>
public class ParamsArgumentTests
{
    private static string Source(string steps, string body) => $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Raun;
        public static class Counter
        {
            public static int Calls;
            public static string Received = "";
            public static string Next() => "n" + ++Calls;
        }
        public sealed record User(string Name) : IResource<User>
        {
            public static ResourceKey KeyFor(User user) => user.Name;
        }
        public sealed class G : Given
        {
            public Task<User> User(string name) => Task.FromResult(new User(name));
            {{steps}}
        }
        public sealed class S : Scenarios
        {
            public G Given => Steps<G>();
            [Scenario] public async Task M() { {{body}} }
        }
        """;

    private static async Task<(StepResult Use, GeneratorResult Generated)> Run(string steps, string body)
    {
        var source = Source(steps, body);
        var generated = GeneratorHarness.Run(source);
        generated.AssertCompiles();
        Assert.Empty(GeneratorHarness.GeneratedCodeWarnings(source));
        var use = Assert.Single(await Assert.Single(generated.Definitions()).RunAsync(), result => result.Node.OperationName == "Use");
        Assert.Equal(StepStatus.Passed, use.Status);
        return (use, generated);
    }

    private static T Read<T>(GeneratorResult generated, string field)
        => (T)generated.Assembly!.GetType("Counter")!.GetField(field)!.GetValue(null)!;

    [Theory]
    [InlineData("string[]")]
    [InlineData("List<string>")]
    [InlineData("IEnumerable<string>")]
    [InlineData("IReadOnlyList<string>")]
    [InlineData("ReadOnlySpan<string>")]
    public async Task A_title_shows_the_listed_values_and_each_is_evaluated_once(string collection)
    {
        var step = $$"""
            [StepName("use {first} and {names}")]
            public Task Use(int first, params {{collection}} names)
            {
                foreach (var name in names) { Counter.Received += name + ";"; }
                return Task.CompletedTask;
            }
            """;

        var (use, generated) = await Run(step, "await Given.Use(1, Counter.Next(), \"b\", Counter.Next());");

        Assert.Equal(2, Read<int>(generated, "Calls"));
        Assert.Equal("n1;b;n2;", Read<string>(generated, "Received"));
        Assert.Equal("use 1 and {names}", use.Node.DisplayNameTemplate);
        Assert.StartsWith("use 1 and ", use.DisplayName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_member_path_reads_the_collection()
    {
        var (use, _) = await Run(
            "[StepName(\"use {names.Length}\")] public Task Use(params string[] names) => Task.CompletedTask;",
            "await Given.Use(\"a\", \"b\", \"c\");");

        Assert.Equal("use 3", use.DisplayName);
    }

    [Fact]
    public async Task One_value_listed_by_name_is_a_collection_of_one()
    {
        var (use, _) = await Run(
            "[StepName(\"use {names.Length}\")] public Task Use(int count = 0, params string[] names) => Task.CompletedTask;",
            "await Given.Use(names: \"a\");");

        Assert.Equal("use 1", use.DisplayName);
    }

    [Fact]
    public async Task A_resource_role_on_params_claims_every_listed_resource()
    {
        var (use, _) = await Run(
            "public Task Use([Read] params User[] users) => Task.CompletedTask;",
            "var a = await Given.User(\"a\"); var b = await Given.User(\"b\"); await Given.Use(a, b);");

        Assert.Equal(["a", "b"], use.Effects.Select(effect => effect.Identity.Key.Value));
    }

    [Fact]
    public async Task Parallel_steps_conflict_on_any_listed_resource()
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            Source(
                "public Task Use([Updated] params User[] users) => Task.CompletedTask;",
                "var a = await Given.User(\"a\"); var b = await Given.User(\"b\"); await (Given.Use(a, b), Given.Use(b));"),
            requireCompilable: true);

        Assert.Equal("RAUN013", Assert.Single(diagnostics).Id);
    }
}
