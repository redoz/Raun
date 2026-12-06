using Raun.Model;
using Xunit;

namespace Raun.Generator.Test;

/// <summary>
/// A case's values are constants the generator spells again in generated code. Every type an attribute
/// can carry has to come out as the value that went in, to the last bit.
/// </summary>
public class ScenarioCaseLiteralTests
{
    /// <summary>The parameter's type, the constant as written in the case, and the value it is.</summary>
    public static TheoryData<string, string, object> Constants => new()
    {
        { "bool", "true", true },
        { "bool", "false", false },
        { "sbyte", "(sbyte)-128", sbyte.MinValue },
        { "byte", "(byte)255", byte.MaxValue },
        { "short", "(short)-32768", short.MinValue },
        { "ushort", "(ushort)65535", ushort.MaxValue },
        { "int", "-1", -1 },
        { "int", "int.MinValue", int.MinValue },
        { "uint", "uint.MaxValue", uint.MaxValue },
        { "long", "-1L", -1L },
        { "long", "long.MinValue", long.MinValue },
        { "long", "long.MaxValue", long.MaxValue },
        { "long", "-1", -1L },
        { "ulong", "ulong.MaxValue", ulong.MaxValue },
        { "float", "-1.5f", -1.5f },
        { "float", "-0.0f", -0.0f },
        { "float", "float.Epsilon", float.Epsilon },
        { "float", "float.MinValue", float.MinValue },
        { "float", "float.NaN", float.NaN },
        { "float", "float.PositiveInfinity", float.PositiveInfinity },
        { "float", "float.NegativeInfinity", float.NegativeInfinity },
        { "double", "0.1", 0.1 },
        { "double", "0.0", 0.0 },
        { "double", "-0.0", -0.0 },
        { "double", "double.Epsilon", double.Epsilon },
        { "double", "double.MaxValue", double.MaxValue },
        { "double", "double.NaN", double.NaN },
        { "double", "double.PositiveInfinity", double.PositiveInfinity },
        { "double", "double.NegativeInfinity", double.NegativeInfinity },
        { "decimal", "-1", -1m },
        { "char", "'a'", 'a' },
        { "char", "'\\''", '\'' },
        { "char", "'\\\\'", '\\' },
        { "char", "'\\0'", '\0' },
        { "string", "\"\"", "" },
        { "string", "\"a\\\"b\\\\c\\r\\n\\t{d}\\u2028\"", "a\"b\\c\r\n\t{d}\u2028" },
        { "char", "'\\ud800'", '\ud800' },
        { "System.DayOfWeek", "System.DayOfWeek.Friday", DayOfWeek.Friday },
        { "System.DayOfWeek", "(System.DayOfWeek)(-7)", (DayOfWeek)(-7) },
        { "System.AttributeTargets", "System.AttributeTargets.Class | System.AttributeTargets.Enum", AttributeTargets.Class | AttributeTargets.Enum },
        { "int?", "5", 5 },
        { "object", "-2L", -2L },
    };

    [Theory]
    [MemberData(nameof(Constants))]
    public async Task A_case_value_reaches_the_step_unchanged(string type, string constant, object expected)
    {
        var source = $$"""
            using System.Threading.Tasks;
            using Raun;
            public static class Probe { public static object? Value; }
            public sealed class G : Given { public Task Keep({{type}} value) { Probe.Value = value; return Task.CompletedTask; } }
            public sealed class S : Scenarios
            {
                public G Given => Steps<G>();
                [Scenario, ScenarioCase("only", {{constant}})] public async Task M({{type}} value) { await Given.Keep(value); }
            }
            """;
        var generated = GeneratorHarness.Run(source);
        generated.AssertCompiles();
        Assert.Empty(GeneratorHarness.GeneratedCodeWarnings(source));

        var results = await Assert.Single(generated.Definitions()).RunAsync();

        Assert.All(results, result => Assert.Equal(StepStatus.Passed, result.Status));
        var actual = generated.Assembly!.GetType("Probe")!.GetField("Value")!.GetValue(null);
        Assert.Equal(expected.GetType(), actual?.GetType());
        Assert.Equal(Bits(expected), Bits(actual!));
    }

    /// <summary>The value itself, or its bits for a floating-point one: -0.0 equals 0.0, and is not it.</summary>
    private static object Bits(object value) => value switch
    {
        double number => BitConverter.DoubleToInt64Bits(number),
        float number => BitConverter.SingleToInt32Bits(number),
        _ => value,
    };
}
