using Xunit;

namespace Raun.Coverage.Instrumentation.Test;

/// <summary>Every snippet must behave and compile the same with and without probes.</summary>
public sealed class RewriteEquivalenceTests
{
    private const string Usings = "using System; using System.Collections.Generic; using System.Linq; using System.Linq.Expressions; using System.Runtime.CompilerServices; using System.Threading.Tasks;\n";

    /// <summary>Snippets that get probes: a name and the members of a static class.</summary>
    public static TheoryData<string, string> Rewritten => new()
    {
        {
            "out variables with one name in several switch arms",
            """
            static string F(int o, string s) => o switch { 1 => int.TryParse(s, out var n) ? n.ToString() : "x", 2 => long.TryParse(s, out var n) ? n.ToString() : "y", _ => "z" };
            public static string Run() => F(1, "5") + F(1, "a") + F(2, "7") + F(2, "b") + F(3, "");
            """
        },
        {
            "pattern variables with one name in several switch arms",
            """
            record A(string? N); record B(string? N);
            static string F(object o) => o switch { A a => a.N is { } n ? n : "x", B b => b.N is { } n ? n : "y", _ => "z" };
            public static string Run() => F(new A("p")) + F(new A(null)) + F(new B("q")) + F(new B(null)) + F(1);
            """
        },
        {
            "several coalescing switch arms",
            """
            record A(string? N); record B(string? N);
            static string? F(object o) => o switch { A a => a.N ?? null, B b => b.N ?? G(), _ => "z" };
            static string? G() => "g";
            public static string Run() => F(new A(null)) + F(new A("a")) + F(new B(null)) + F(new B("b")) + F(1);
            """
        },
        {
            "switch patterns of every form",
            """
            static string Name(DayOfWeek d) => d switch { DayOfWeek.Monday => "m", DayOfWeek.Sunday or DayOfWeek.Saturday => "w", _ => "o" };
            static string Long(long v) => v switch { 1 => "one", _ => "x" };
            static string Obj(object? v) => v switch { 1 => "int", 1L => "long", null => "null", "" => "empty", string => "text", int[] and [_, .. var rest] => "list" + rest.Length, _ => "x" };
            static string Number(double v) => v switch { double.NaN => "nan", < 0 => "neg", _ => "x" };
            static string Pair(int x) => (x, 1) switch { (7, 1) => "seven", var (p, q) when p > q => "gt", _ => "d" };
            static string Nested(int x) => x switch { > 1 and < 5 when (x % 2 == 0 ? true : false) => "even", (3) => "three", _ => throw new InvalidOperationException() };
            public static string Run() => Name(DayOfWeek.Sunday) + Long(1) + Obj(1L) + Obj(null) + Obj("") + Obj("t") + Obj(new[] { 1, 2 }) + Number(double.NaN) + Number(-1) + Pair(7) + Pair(9) + Pair(0) + Nested(2) + Nested(3);
            """
        },
        {
            "out variable of a condition used after the declaration",
            """
            static string F(string s) { var r = int.TryParse(s, out var n) ? "ok" : "bad"; return r + n; }
            public static string Run() => F("4") + F("x");
            """
        },
        {
            "out variable of a coalesced value used after the declaration",
            """
            static string? G(out int n) { n = 4; return "g"; }
            static string F() { var r = G(out var n) ?? throw new InvalidOperationException(); return r + n; }
            public static string Run() => F();
            """
        },
        {
            "out variable that stays in its arm",
            """
            static string G(out int n) { n = 4; return "g"; }
            static string F(bool b) { int n; var r = b ? G(out n) : G(out n); var q = b ? "a" : G(out var z) + z; return r + n + q; }
            public static string Run() => F(true) + F(false);
            """
        },
        {
            "evaluation order of nested operators",
            """
            static readonly List<string> Log = [];
            static bool T(string n) { Log.Add(n); return true; }
            static bool N(string n) { Log.Add(n); return false; }
            public static string Run()
            {
                var r = (T("a") && N("b") || T("c") && (N("d") || T("e"))) && !(N("f") || N("g") && T("h"));
                if (N("i") || T("j") && N("k") || T("l")) { Log.Add("m"); }
                for (var i = 0; i < 3 && T("n"); i++) { }
                do { Log.Add("o"); } while (T("p") && N("q"));
                while (N("r") || N("s")) { }
                return string.Concat(Log) + r;
            }
            """
        },
        {
            "flow analysis through operators",
            """
            static int F(object? o, string? s)
            {
                if (o is string t && t.Length > 0 || s != null && s.Length > 1) { return s?.Length ?? 0; }
                if (!(o is int k && k > 1)) return -1;
                return k;
            }
            static bool H(object? o, out int z) { z = 0; return o is int q && (z = q) > 0; }
            public static string Run() { H(3, out var z); return F(5, null) + "," + F("x", null) + "," + F(null, "abc") + z; }
            """
        },
        {
            "ifs that share an end and a dangling else",
            """
            static int F(bool a, bool b)
            {
                if (a) if (b) return 1;
                if (a) if (b) return 2; else return 3;
                if (a || b) return 4; else if (a && b) return 5;
                return 6;
            }
            public static string Run() => "" + F(false, false) + F(true, false) + F(true, true) + F(false, true);
            """
        },
        {
            "checked arithmetic",
            """
            static int F(bool b, int x) { checked { return b ? x + 1 : x - 1; } }
            static int G(bool b, int x) => unchecked(x + 1) < 0 && b ? unchecked(x + 1) : checked(x + 0);
            public static string Run() { try { F(true, int.MaxValue); return "wrapped"; } catch (OverflowException) { return F(false, 1) + "overflow" + G(true, int.MaxValue); } }
            """
        },
        {
            "argument checks",
            """
            static string Try(Action a) { try { a(); return "ok;"; } catch (ArgumentException e) { return e.GetType().Name + ":" + e.ParamName + ":" + e.Message.ReplaceLineEndings("|") + ";"; } }
            static int Null(string? s) { ArgumentNullException.ThrowIfNull(s); return s.Length; }
            static int Empty(string? s) { ArgumentException.ThrowIfNullOrEmpty(s, "named"); return s.Length; }
            static void Negative(int count) { ArgumentOutOfRangeException.ThrowIfNegative(count + 1); }
            public static string Run() => Try(() => Null(null)) + Try(() => Null("a")) + Try(() => Empty("")) + Try(() => Empty(null)) + Try(() => Negative(-5)) + Try(() => Negative(0));
            """
        },
        {
            "coalesce and throw",
            """
            static string F(string? s) { var x = s ?? throw new InvalidOperationException("missing"); x = null; return x ?? s; }
            static string G(string? s) => s ?? throw new InvalidOperationException("none");
            static string Try(Func<string?, string> f, string? s) { try { return f(s); } catch (InvalidOperationException e) { return e.Message; } }
            public static string Run() => Try(F, "a") + Try(F, null) + Try(G, "b") + Try(G, null);
            """
        },
        {
            "using declaration lifetime",
            """
            sealed class U(List<string> log) : IDisposable, IAsyncDisposable { public void Dispose() => log.Add("d"); public ValueTask DisposeAsync() { log.Add("a"); return default; } }
            static async Task F(bool b, List<string> log) { using var u = b ? new U(log) : null; await using var v = b ? null : new U(log); log.Add("body"); await Task.Yield(); }
            public static string Run() { var log = new List<string>(); F(true, log).Wait(); F(false, log).Wait(); return string.Concat(log); }
            """
        },
        {
            "async returns",
            """
            static async Task<string?> F(bool b) => b ? await Task.FromResult("x") : null;
            static async ValueTask<string> G(Task<string?> t) => await t ?? "fallback";
            public static string Run() => F(true).Result + F(false).Result + G(Task.FromResult<string?>(null)).AsTask().Result;
            """
        },
        {
            "exception filters",
            """
            static string F(int x, bool b)
            {
                try { if (x > 0) throw new InvalidOperationException("m"); return "none"; }
                catch (InvalidOperationException e) when (b && e.Message == "m") { return "filtered"; }
                catch (InvalidOperationException) { return b || x > 1 ? "big" : "small"; }
            }
            public static string Run() => F(0, true) + F(1, true) + F(1, false) + F(2, false);
            """
        },
        {
            "caller line numbers",
            """
            static int Line([CallerLineNumber] int n = 0) => n;
            static int F(bool b) => b
                ? Line()
                : Line() +
                  Line();
            public static string Run() { if (F(true) > 0 && Line() > 0) { return F(true) + "," + F(false) + "," + Line(); } return ""; }
            """
        },
        {
            "nullable contexts",
            """
            #nullable disable
            static string F(bool b, string s) { var x = b ? s : null; return x; }
            #nullable restore
            static string G(bool b, string? s) { var x = b ? s : null; return x ?? "n"; }
            public static string Run() => F(true, "a") + G(false, "b");
            """
        },
        {
            "warnings the source already has",
            """
            static string F(bool b, string? s) { var x = b ? s : "y"; return x; }
            static string G(bool b, string? s) => b ? s : "z";
            public static string Run() => F(true, "a") + G(false, null);
            """
        },
    };

    /// <summary>Snippets where a probe would change the meaning, so there must be none.</summary>
    public static TheoryData<string, string> Untouched => new()
    {
        {
            "out variable of one arm used in the other and later",
            """
            static string G(out int n) { n = 4; return "g"; }
            static string F(bool b) { var x = b ? G(out var q) : G(out q); return x + q; }
            public static string Run() => F(true) + F(false);
            """
        },
        {
            "out variable of one returned arm used in the other",
            """
            static string G(out int n) { n = 4; return "g"; }
            static string F(bool b) => b ? G(out var q) : G(out q);
            public static string Run() => F(true) + F(false);
            """
        },
        {
            "if in a lambda in an interpolated string",
            """
            static int R(Func<int> f) => f();
            static string F(bool a) => $"v={R(() => { if (a) { return 1; } return 2; })}";
            public static string Run() => F(true) + F(false);
            """
        },
        {
            "captured lambda",
            """
            static string C(Action f, [CallerArgumentExpression("f")] string s = "") { f(); return s; }
            public static string Run() { var a = DateTime.Now.Year > 1; return C(() => { if (a) { GC.KeepAlive(a); } }); }
            """
        },
        {
            "captured argument of a method, constructor, indexer and delegate",
            """
            delegate string D(bool b, [CallerArgumentExpression("b")] string s = "");
            class C(bool b, [CallerArgumentExpression("b")] string s = "") { public string S => b + s; public string this[bool i, [CallerArgumentExpression("i")] string t = ""] => t; }
            static string M(bool b, [CallerArgumentExpression("b")] string s = "") => s;
            public static string Run() { var p = DateTime.Now.Year > 1; var q = !p; D d = M; return M(p && q) + new C(p || q).S + new C(p)[q || p] + d(q && p); }
            """
        },
        {
            "captured argument of a constructor initializer",
            """
            class B(bool b, [CallerArgumentExpression("b")] string s = "") { public string S => b + s; }
            class C : B { public C(bool p, bool q) : base(new Func<bool>(() => p && q)()) { } }
            class E(bool p, bool q) : B(new Func<bool>(() => p || q)());
            public static string Run() => new C(true, false).S + new E(true, false).S;
            """
        },
        {
            "captured element of a collection initializer",
            """
            class L : List<string> { public void Add(bool b, [CallerArgumentExpression("b")] string s = "") => base.Add(b + s); }
            public static string Run() { var p = DateTime.Now.Year > 1; var q = !p; return string.Concat(new L { p && q, p || q }); }
            """
        },
        {
            "expression trees",
            """
            public static string Run()
            {
                Expression<Func<bool, bool, bool>> typed = (a, b) => a && b;
                Expression natural = (bool a, bool b) => a || b;
                LambdaExpression lambda = (bool a, bool b) => a && b;
                var query = from x in new[] { 1, 2 }.AsQueryable() where x > 0 && x < 2 select x;
                return typed + "," + natural + "," + lambda + "," + query.Expression;
            }
            """
        },
        {
            "constants and overloaded operators",
            """
            struct B(bool v) { public static bool operator true(B b) => b.V; public static bool operator false(B b) => !b.V; public static B operator &(B a, B b) => new(a.V & b.V); bool V => v; public override string ToString() => v.ToString(); }
            const bool K = true && false;
            public static string Run() => "" + K + (new B(true) && new B(false));
            """
        },
    };

    /// <summary>Extension methods need a class of their own, so these are whole files.</summary>
    public static TheoryData<string, string> CapturedReceivers => new()
    {
        {
            "extension method",
            """
            static class E { public static string Text(this bool b, [CallerArgumentExpression("b")] string s = "") => s; }
            public static class P { public static string Run() { var p = DateTime.Now.Year > 1; var q = !p; return (p && q).Text() + (p || q).Text(); } }
            """
        },
        {
            "extension block member",
            """
            static class E { extension(bool b) { public string Text([CallerArgumentExpression("b")] string s = "") => s; } }
            public static class P { public static string Run() { var p = DateTime.Now.Year > 1; var q = !p; return (p && q).Text() + (p || q).Text(); } }
            """
        },
    };

    [Theory]
    [MemberData(nameof(Rewritten))]
    public void Probes_do_not_change_behaviour(string name, string members)
        => Assert.True(AssertEquivalent(Usings + "public static class P {\n" + members + "\n}"), $"No probes for: {name}.");

    [Theory]
    [MemberData(nameof(Untouched))]
    public void Source_that_probes_would_change_is_left_alone(string name, string members)
        => Assert.False(AssertEquivalent(Usings + "public static class P {\n" + members + "\n}"), $"Probes for: {name}.");

    [Theory]
    [MemberData(nameof(CapturedReceivers))]
    public void A_captured_receiver_is_left_alone(string name, string source)
        => Assert.False(AssertEquivalent(Usings + source), $"Probes for: {name}.");

    /// <summary>Returns whether the source got probes.</summary>
    private static bool AssertEquivalent(string source)
    {
        var plain = Snippet.Compile(("Snippet.cs", source));
        var result = BranchRewriter.Rewrite(plain);
        // The safety net must not be what makes a snippet pass.
        Assert.Empty(result.Rejected);
        var rewritten = Snippet.Apply(plain, result);
        Assert.Equal(Snippet.Diagnostics(plain), Snippet.Diagnostics(rewritten));
        Assert.Equal(Snippet.Run(plain), Snippet.Run(rewritten));
        return result.Files.Count > 0;
    }
}
