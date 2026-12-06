using Xunit;

namespace Raun.Generator.Test;

/// <summary>
/// The generator has the declaring symbols, so the definition carries the namespace and type name
/// directly instead of leaving every adapter to split <c>MethodName</c> on dots.
/// </summary>
public class IdentityLoweringTests
{
    [Fact]
    public void A_scenario_carries_its_namespace_and_declaring_type_name()
    {
        var result = GeneratorHarness.Run(SampleSources.Dsl + SampleSources.LinearScenario);
        result.AssertCompiles();

        var def = Assert.Single(result.Definitions());

        Assert.Equal("Demo", def.Namespace);
        Assert.Equal("BookingScenarios", def.TypeName);
        Assert.Equal("Demo.BookingScenarios.Booking", def.MethodName);
    }

    [Theory]
    [InlineData("public sealed class Foo_Bar : AppointmentSuite { {0} Baz() {1} } public sealed class Foo : AppointmentSuite { {0} Bar_Baz() {1} }")]
    [InlineData("public sealed class Accounts : AppointmentSuite { {0} Login() {1} {0} LogIn() {1} }")]
    public void Scenarios_whose_generated_names_would_collide_are_all_generated(string classes)
    {
        // A hint name used twice throws and takes every generated file with it. Roslyn ignores case there.
        const string Third = "public sealed class Other : AppointmentSuite { {0} Plain() {1} }";
        var source = SampleSources.Dsl + (classes + Third)
            .Replace("{0}", "[Scenario] public async Task", StringComparison.Ordinal)
            .Replace("{1}", "{ await Given.AvailableSlot(); }", StringComparison.Ordinal);

        var result = GeneratorHarness.Run(source);
        result.AssertCompiles();

        var definitions = result.Definitions();
        Assert.Equal(3, definitions.Select(definition => definition.MethodName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(3, definitions.Select(definition => definition.ScenarioId).Distinct(StringComparer.Ordinal).Count());
        // A scenario nothing collides with keeps its plain name.
        Assert.Contains("RaunScenario.Demo_Other_Plain.g.cs", GeneratorHarness.RunGeneratedFiles(source).Keys);
    }

    [Fact]
    public void A_nested_declaring_type_is_joined_with_plus_while_the_method_name_stays_dotted()
    {
        var result = GeneratorHarness.Run(SampleSources.Dsl + SampleSources.NestedTypeScenario);
        result.AssertCompiles();

        var def = Assert.Single(result.Definitions());

        Assert.Equal("Demo", def.Namespace);
        Assert.Equal("Outer+Inner", def.TypeName);
        Assert.Equal("Demo.Outer.Inner.Run", def.MethodName);
    }
}
