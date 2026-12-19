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
        new("a boxed result keeps its identity and mutations",
            "ICounter c = await Given.Give(new Counter()); await Given.Say(c.Next()); await Given.Say(c.Next()); await Given.Say(object.ReferenceEquals(c, c));",
            CounterTypes),
        new("a local assigned again",
            "var x = await Given.Int(1); x = await Given.Int(x + 1); await Given.Say(x);"),
        new("a tuple group",
            "var (a, b) = await (Given.Int(1), Given.Text(\"b\")); await Given.Say(a + b);"),
        new("an array group",
            "var all = await new[] { Given.Int(1), Given.Int(2) }; await Given.Say(all.Length + all[1]);"),
        new("a LINQ group",
            "var all = await Enumerable.Range(2, 3).Select(i => Given.Int(i * 10)).ToArray(); await Given.Say(string.Join(\",\", all));"),
        new("an empty typed LINQ group",
            "var all = await Enumerable.Range(0, 0).Select(i => Given.Int(i)).ToArray(); await Given.Say(all.GetType().Name); await Given.Say(Choose.Kind(all));",
            ArrayOverloads),
        new("a populated typed LINQ group",
            "var all = await Enumerable.Range(0, 1).Select(i => Given.Int(i)).ToArray(); await Given.Say(Choose.Kind(all));",
            ArrayOverloads),
        new("a readonly struct member and a mutable array element",
            "var c = await Given.Give(new Counter()); await Given.Say(c.Read()); var a = await Given.Give(new Counter[1]); await Given.Say(a[0].Next()); await Given.Say(a[0].Next());",
            CounterTypes),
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
        new("an array group of nullable results",
            "var all = await new[] { Given.Maybe(), Given.Maybe() }; await Given.Nulls(all);"),
        new("types with nullable type arguments",
            """
            var list = await Given.Give(new List<string?> { null });
            await Given.Nulls(list);
            await Given.Nulls(new List<string?> { null });
            var settings = await Given.Give(new Dictionary<string, List<string?>> { ["a"] = new List<string?> { null } });
            await Given.Nulls(settings["a"]);
            """,
            Usings: "using System.Collections.Generic;"),
        new("open generic types",
            "await Given.Say(typeof(List<>).Name + typeof(Dictionary<,>).Name + typeof(System.Collections.Generic.Queue<>).Name + typeof(Outer<>.Inner<>).FullName);",
            "public class Outer<T> { public class Inner<TInner> { } }",
            "using System.Collections.Generic;"),
        new("arrays of arrays of another rank",
            "await Given.Titled(new int[2][,]); var ranks = await Given.Give(new int[3][,]); await Given.Say(ranks.Length);"),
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
        new("an anonymous result nothing reads",
            "await Given.Give(new { A = 1 });"),
        new("an anonymous argument a title shows",
            "var n = await Given.Int(1); await Given.Titled(new { n }); await Given.Titled(new[] { new { n } }.Length);"),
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
        new("an extension method nearer than System.Linq's",
            "var t = await Given.Text(\"abc\"); await Given.Say(t.Count()); await Given.Say(t.First());",
            """
            public static class Near
            {
                public static int Count(this object value) => 42;
                public static string First<T>(this System.Collections.Generic.IEnumerable<T> value) => typeof(T).Name;
            }
            """),
        new("an extension method behind conditional access",
            """
            var t = await Given.Text("abc");
            await Given.Say(t?.Count());
            await Given.Say(Near.Nothing()?.Count());
            await Given.Say(t?.Trim().Self()?.Self()!.Length);
            await Given.Say(t?.Substring(1)?.Self());
            await Given.Say(new[] { "a", null }.Select(s => s?.Self()?[0]).Count(x => x is null));
            """,
            "public static class Near { public static string? Nothing() => null; public static int Count(this object value) => 42; public static string? Self(this string value) => value; }"),
        new("an extension method behind conditional access as a statement",
            """
            await Given.Call(() => { var log = new StringBuilder(); log?.Put("a")?.Put("b"); return log!.Length; });
            await Given.Call(() => { StringBuilder? log = new(); Action<StringBuilder?> put = l => l?.PutOnly("abc"); put(log); put(null); return log.Length; });
            """,
            "public static class Near { public static StringBuilder? Put(this StringBuilder to, string text) => to.Append(text); public static void PutOnly(this StringBuilder to, string text) => to.Append(text); }",
            "using System; using System.Text;"),
        new("an extension method evaluates its receiver first",
            "await Given.Say(Trace.Mark(\"a\").Join(second: Trace.Mark(\"c\"), first: Trace.Mark(\"b\")) + Trace.Order); await Given.Say(Trace.Clear());",
            """
            public static class Trace
            {
                public static string Order = "";
                public static string Mark(string name) { Order += name; return name; }
                public static string Clear() => Order = "";
                public static string Join(this string self, string first, string second) => self + first + second;
            }
            """),
        new("an extension method by ref, in and ref readonly",
            "await Given.Call(() => { var n = new Number { Value = 1 }; n.Raise(); n.Raise(); return n.Read() + n.Peek() + new Number { Value = 5 }.Read(); });",
            """
            public struct Number { public int Value; }
            public static class Numbers
            {
                public static void Raise(this ref Number number) => number.Value++;
                public static int Read(this in Number number) => number.Value;
                public static int Peek(this ref readonly Number number) => number.Value;
            }
            """),
        new("an extension method whose class has a better static overload",
            "var n = await Given.Int(1); await Given.Say(n.Kind()); await Given.Say(n.Plain(2));",
            """
            public static class Kinds
            {
                public static string Kind(this object value) => "object";
                public static string Kind(this long value) => "long";
                public static string Plain(this object value, int other) => "extension";
                public static string Plain(int value, int other) => "static";
            }
            """),
        new("extension methods with explicit and inferred type arguments",
            "var t = await Given.Text(\"abc\"); await Given.Say(new object[] { t, 1 }.OfType<string>().Select(s => new { s }).ToList()[0]); await Given.Say(t.As<object>());",
            "public static class Near { public static string As<T>(this string value) => typeof(T).Name; }"),
        new("extension members of an extension block",
            "var t = await Given.Text(\"abc\"); await Given.Say(t.Doubled(\"-\")); await Given.Say(t.Size); await Given.Say(t?.Size); await Given.Say(string.Blank); await Given.Say(string.Twice(\"x\")); await Given.Say(new[] { 1, 2 }.Tail<int, string>());",
            """
            public static class Blocks
            {
                extension(string value)
                {
                    public string Doubled(string separator) => value + separator + value;
                    public int Size => value.Length * 100;
                    public static string Blank => "blank";
                    public static string Twice(string text) => text + text;
                }
                extension<T>(System.Collections.Generic.IEnumerable<T> values)
                {
                    public string Tail<TOther>() => typeof(T).Name + typeof(TOther).Name;
                }
            }
            """),
        new("caller info of helpers called in an argument",
            "var n = await Given.Int(1); await Given.Say(Caller.Quote(n + 1)); await Given.Say(n.Quoted()); await Given.Say(new Caller(n * 2).Text); await Given.Say(Caller.Named().Length > 0);",
            """
            public sealed class Caller
            {
                public Caller(int value, [System.Runtime.CompilerServices.CallerArgumentExpression("value")] string text = "") => Text = text;
                public string Text { get; }
                public static string Quote(int value, [System.Runtime.CompilerServices.CallerArgumentExpression("value")] string @string = "") => @string;
                public static string Named([System.Runtime.CompilerServices.CallerMemberName] string name = "") => name is "Run" or "Story" ? name : "";
            }
            public static class Callers { public static string Quoted(this int value, [System.Runtime.CompilerServices.CallerArgumentExpression("value")] string text = "") => text; }
            """),
        new("keywords as pattern variables",
            "switch (await Given.Book(1)) { case Booked @event: await Given.Say(@event.Id); break; } if (await Given.Book(2) is Booked { Id: var @int, Name: var @class }) { await Given.Say(@class + @int); }"),
        new("nameof and constants of the scenario's own namespace",
            "await Given.Say(nameof(Booked.Id) + Limits.Max);",
            "public static class Limits { public const int Max = 9; }"),
        new("named arguments out of order",
            "await Given.Pair(second: Counter.Next(), first: Counter.Next());",
            "public static class Counter { private static int _last; public static string Next() => (++_last % 2).ToString(); }"),
    ];

    private const string ArrayOverloads = """
        public static class Choose
        {
            public static string Kind(int[] values) => "integers";
            public static string Kind(object[] values) => "objects";
        }
        """;
    private const string CounterTypes = """
        public struct Outer { public Counter Field; }
        public interface ICounter { int Next(); }
        public struct Counter : ICounter
        {
            private int count;
            public int Next() => ++count;
            public int Value => ++count;
            public int this[int index] => ++count;
            public readonly int Read() => count;
        }
        """;

    [Theory]
    [InlineData("Counter", "c.Next()")]
    [InlineData("Counter", "(c).Value")]
    [InlineData("Counter", "c[0]")]
    [InlineData("Outer", "c.Field.Next()")]
    public void Mutating_a_struct_output_cannot_silently_change_the_result(string type, string expression)
    {
        var source = SourceOf(new Construct("mutable output",
            $"var c = await Given.Give(new {type}()); await Given.Say({expression}); await Given.Say({expression});",
            CounterTypes));
        var result = GeneratorHarness.Run(source);
        Assert.Contains(result.GeneratorDiagnostics, diagnostic => diagnostic.Id == "RAUN007"
            && diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("readonly", StringComparison.Ordinal));
    }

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
                public System.Threading.Tasks.Task<string?> Maybe() => Done<string?>(null);
                public System.Threading.Tasks.Task Nulls(System.Collections.Generic.IList<string?> values) => Done(Journal.Add("Nulls", values.Count));
                [Raun.StepName("titled {value}")]
                public System.Threading.Tasks.Task Titled<T>(T value) => Done(Journal.Add("Titled", value));
                private static System.Threading.Tasks.Task<T> Done<T>(T value) => System.Threading.Tasks.Task.FromResult(value);
            }
        }
        """;
}
