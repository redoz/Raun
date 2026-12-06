using Raun.Model;
using Xunit;

namespace Raun.Generator.Test;

/// <summary>
/// A scenario body is C#, so the graph it is lowered into must do what the same statements do when
/// C# runs them. Every row compiles one body twice, once as an ordinary async method and once as a
/// scenario, runs both and compares what the steps were given. A construct the generator
/// supports belongs in this table: it needs no expected value, because C# supplies it.
/// </summary>
/// <remarks>The one known difference is not a row: a lambda in an argument captures a step local's value,
/// not the variable, so a later assignment to the local does not reach it (see "Parallel groups,
/// arguments, and branches" in docs/reference/scenario-authoring.md).</remarks>
public class PlainCSharpParityTests
{
    /// <summary>One construct: the statements, and any types they need.</summary>
    /// <param name="Name">What the row shows.</param>
    /// <param name="Body">The statements, compiled both as a method body and as a scenario body.</param>
    /// <param name="Types">Types declared next to both, in the scenario's namespace.</param>
    /// <param name="Usings">Using directives for the file both are written in.</param>
    public sealed record Construct(string Name, string Body, string Types = "", string Usings = "using System.Linq;");

    private static readonly Construct[] Constructs =
    [
        new("a step's result read by later steps",
            "var x = await Given.Int(1); await Given.Say(x); await Given.Say(x + 1);"),
        new("a local assigned again",
            "var x = await Given.Int(1); x = await Given.Int(x + 1); await Given.Say(x);"),
        new("a tuple group",
            "var (a, b) = await (Given.Int(1), Given.Text(\"b\")); await Given.Say(a + b);"),
        new("an array group",
            "var all = await new[] { Given.Int(1), Given.Int(2) }; await Given.Say(all.Length + all[1]);"),
        new("a LINQ group",
            "var all = await Enumerable.Range(2, 3).Select(i => Given.Int(i * 10)).ToArray(); await Given.Say(string.Join(\",\", all));"),
        new("a LINQ group over a range with named arguments",
            "var all = await Enumerable.Range(count: 3, start: 10).Select(i => Given.Int(i)).ToArray(); await Given.Say(all.Length);"),

        new("if with a local reassigned in one arm",
            "var x = await Given.Int(1); if (await Given.Is(true)) { x = await Given.Int(2); } await Given.Say(x);"),
        new("if not taken keeps the earlier value",
            "var x = await Given.Int(1); if (await Given.Is(false)) { x = await Given.Int(2); } await Given.Say(x);"),
        new("if/else assigning a local declared without a value",
            "int x; if (await Given.Is(false)) { x = await Given.Int(2); } else { x = await Given.Int(3); } await Given.Say(x);"),
        new("an is pattern and its variable",
            "if (await Given.Book(3) is Booked { Id: > 1 and var id }) { await Given.Say(id); } else { await Given.Say(\"else\"); }"),
        new("a negated is pattern",
            "if (await Given.Book(3) is not Booked booked) { await Given.Say(\"refused\"); } else { await Given.Say(booked.Id); }"),
        new("a switch with a default section",
            "var x = await Given.Int(1); switch (await Given.Book(1)) { case Refused: x = await Given.Int(2); break; default: x = await Given.Int(3); break; } await Given.Say(x);"),
        new("a switch no section of which matches",
            "var x = await Given.Int(1); switch (await Given.Int(5)) { case 1: x = await Given.Int(2); break; case 2 or 3: x = await Given.Int(4); break; } await Given.Say(x);"),
        new("a switch with only a default reassigning a local",
            "var x = await Given.Int(1); switch (await Given.Book(1)) { default: x = await Given.Int(2); break; } await Given.Say(x);"),
        new("a switch with only a default assigning a local without an earlier value",
            "int x; switch (await Given.Book(1)) { default: x = await Given.Int(2); break; } await Given.Say(x);"),
        new("a switch whose one section matches everything",
            "int x; var y = await Given.Int(1); switch (await Given.Int(5)) { case var n: x = await Given.Int(n); y = await Given.Int(n); break; } await Given.Say(x + y);"),
        new("an exhaustive switch reassigning a local",
            "var x = await Given.Int(1); switch (await Given.Is(false)) { case true: x = await Given.Int(2); break; case false: x = await Given.Int(3); break; } await Given.Say(x);"),
        new("a default-only switch inside an arm that is not taken",
            "var x = await Given.Int(1); if (await Given.Is(false)) { switch (await Given.Int(5)) { default: x = await Given.Int(2); break; } } await Given.Say(x);"),
        new("a local declared in one section and used in another",
            "switch (await Given.Int(5)) { case 1: int y; y = await Given.Int(2); await Given.Say(y); break; default: y = await Given.Int(3); await Given.Say(y); break; } await Given.Say(0);"),
        new("a switch section with a when clause",
            "var limit = await Given.Int(2); switch (await Given.Int(5)) { case var n when n > limit: await Given.Say(n); break; default: await Given.Say(\"default\"); break; }"),

        new("a local function in a lambda argument",
            "await Given.Call(() => { int Twice(int v) => v * 2; return Twice(4); });"),
        new("object, collection and with initializers",
            "var n = await Given.Text(\"n\"); await Given.Say(new Booked(1, n) with { Id = 7 }); await Given.Say(new List<string> { n, \"m\" }.Count);",
            Usings: "using System.Collections.Generic;"),
        new("an anonymous object argument",
            "var n = await Given.Text(\"n\"); await Given.Say(new { n, n.Length });"),
        new("a query expression",
            "var n = await Given.Int(1); await Given.Say((from q in new[] { 1, 2, 3 } where q > n select q * 2).Sum());"),
        new("interpolation with alignment and format",
            "var n = await Given.Int(5); await Given.Say($\"{n,4:D2}|{(n > 3 ? \"y\" : \"n\")}|{{n}}\");"),
        new("verbatim and raw strings",
            "await Given.Say(@\"a\"\"b\\c\"); await Given.Say(\"\"\"a \"quoted\" b\"\"\");"),
        new("a conditional, coalescing and switch expression",
            "var n = await Given.Int(5); await Given.Say(n switch { > 4 => \"big\", _ => \"small\" }); await Given.Say((string?)null ?? (n == 5 ? \"five\" : \"other\"));"),
        new("conditional access on members",
            "var t = await Given.Text(\"abc\"); await Given.Say(t?.Length); await Given.Say(((string?)null)?.Length);"),
        new("nameof and constants of the scenario's own namespace",
            "await Given.Say(nameof(Booked.Id) + Limits.Max);",
            "public static class Limits { public const int Max = 9; }"),
        new("named arguments out of order",
            "await Given.Pair(second: Counter.Next(), first: Counter.Next());",
            "public static class Counter { private static int _last; public static string Next() => (++_last % 2).ToString(); }"),
    ];

    public static TheoryData<string> Names => [.. Constructs.Select(construct => construct.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_scenario_does_what_the_same_statements_do(string name)
    {
        var construct = Constructs.Single(candidate => candidate.Name == name);
        var source = SourceOf(construct);
        var generated = GeneratorHarness.Run(source);
        generated.AssertCompiles();
        Assert.Empty(GeneratorHarness.GeneratedCodeWarnings(source));

        var log = (List<string>)generated.Assembly!.GetType("Parity.Journal")!.GetField("Entries")!.GetValue(null)!;
        var plain = Activator.CreateInstance(generated.Assembly.GetType("Parity.Cases.Plain")!)!;
        await (Task)plain.GetType().GetMethod("Run")!.Invoke(plain, null)!;
        string[] expected = [.. log];
        log.Clear();

        var results = await Assert.Single(generated.Definitions()).RunAsync(maxParallelism: 1);

        Assert.DoesNotContain(results, result => result.Status is StepStatus.Failed or StepStatus.Skipped);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, log);
    }

    private static string SourceOf(Construct construct) => $$"""
        {{construct.Usings}}
        using System.Threading.Tasks;
        using Raun;
        namespace Parity.Cases
        {
            {{construct.Types}}
            public sealed class Plain
            {
                private readonly Steps Given = new();
                public async Task Run() { {{construct.Body}} }
            }
            public sealed class Lowered : Raun.Scenarios
            {
                public Steps Given => Steps<Steps>();
                [Raun.Scenario] public async Task Story() { {{construct.Body}} }
            }
        }
        """ + "\n" + Dsl;

    /// <summary>The steps of every row. Each records what it was given, so the journal is what the
    /// body did.</summary>
    private const string Dsl = """
        namespace Parity
        {
            public static class Journal
            {
                public static readonly System.Collections.Generic.List<string> Entries = new();
                public static T Add<T>(string step, T value)
                {
                    Entries.Add(System.FormattableString.Invariant($"{step} {typeof(T).Name} {value}"));
                    return value;
                }
            }
            public abstract record Outcome;
            public sealed record Booked(int Id, string Name) : Outcome;
            public sealed record Refused(string Why) : Outcome;
            public sealed class Steps : Raun.Given
            {
                public System.Threading.Tasks.Task<int> Int(int value) => Done(Journal.Add("Int", value));
                public System.Threading.Tasks.Task<string> Text(string value) => Done(Journal.Add("Text", value));
                public System.Threading.Tasks.Task<bool> Is(bool value) => Done(Journal.Add("Is", value));
                public System.Threading.Tasks.Task<Outcome> Book(int id) => Done<Outcome>(Journal.Add("Book", new Booked(id, "n")));
                public System.Threading.Tasks.Task<T> Give<T>(T value) => Done(Journal.Add("Give", value));
                public System.Threading.Tasks.Task Say<T>(T value) => Done(Journal.Add("Say", value));
                public System.Threading.Tasks.Task Pair(string first, string second) => Done(Journal.Add("Pair", first + second));
                public System.Threading.Tasks.Task Call(System.Func<int> function) => Done(Journal.Add("Call", function()));
                private static System.Threading.Tasks.Task<T> Done<T>(T value) => System.Threading.Tasks.Task.FromResult(value);
            }
        }
        """;
}
