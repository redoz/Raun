// Shapes whose numbers are easy to misread. The comments are explained in PathShapes.cs.
public class Base { public int V = 1; public override string ToString() => "b"; } public sealed class Derived : Base { }
public static class TrickyShapes
{
    static int sink; static void Use(object x) => sink++; static int A() => 1; static int B() => 2; static bool T(bool b) => b; static void Boom(int x) => throw new InvalidOperationException();
    static Task<int> Aa() => Task.FromResult(1); static async Task<int> Slow() { await Task.Delay(5); return 1; }
    public static int Branchless10(bool b) {
        return b ? 1 : 0;                   // Branchless10: PPC ???
    }
    public static int BranchlessPlusPattern(bool b, int n) {
        return (b ? 1 : 0) + Convert.ToInt32(n is 1 or 5); // BranchlessPlusPattern: ??? ???
    }
    public static bool BoolConst(bool b) {
        return T(b) ? true : false;         // BoolConst: PPC ???
    }
    public static bool ToAnd(bool b) {
        return T(b) ? T(true) : false;      // ToAnd: PPC PPC
    }
    public static int SameArms(bool b) {
        return T(b) ? A() : A();            // SameArms: PPC PPC
    }
    public static object IsType(object o) {
        return o is Derived d ? d.V : null; // IsType: ??? ???
    }
    public static int IsNull(object o) {
        return o is null ? A() : B();       // IsNull: PPC PPC
    }
    public static int PatternCond(int n) {
        return n is 1 or 5 ? A() : B();     // PatternCond: ??? ???
    }
    public static int PropertyPattern(string a) {
        return a is { Length: > 2 } ? A() : B(); // PropertyPattern: ??? ???
    }
    public static int Lifted(int? n) {
        return n > 3 ? A() : B();           // Lifted: ??? ???
    }
    public static int TupleEq(int a, int b) {
        return (a, b) == (1, 2) ? A() : B(); // TupleEq: ??? ???
    }
    public static async Task<int> AwaitArm(bool b) {
        return b ? await Aa() : B();        // AwaitArm: ??? ???
    }
    public static async Task<int> AwaitSlowArm(bool b) {
        return b ? await Slow() : B();      // AwaitSlowArm: ??? ???
    }
    public static async Task<string> AwaitCoalesce(Task<string> b) {
        return await b ?? "x";              // AwaitCoalesce: ??? ???
    }
    public static int MethodGroup(bool b, int[] a) {
        return b ? A() : a.Count(IsPositive); // MethodGroup: PP? PP?
    }
    static bool IsPositive(int v) => v > 0;
    public static void ThrowAfter(bool b) {
        Boom(b ? A() : B());                // ThrowAfter: PPC PPC
    }
    public static int TryFinally(bool b) {
        try { return b ? A() : B(); } finally { Use(1); } // TryFinally: PPC PPC
    }
    public static string Interpolated(bool b) {
        return b ? $"a{b}" : "c";           // Interpolated: PPC PPC
    }
    public static T Generic<T>(bool b, T x, T y) {
        return b ? x : y;                   // Generic: PPC PPC
    }
    public static object BoxedArms(bool b, Base x, Derived y) {
        return b ? x : y;                   // BoxedArms: PPC PPC
    }
    public static IEnumerable<int> Iterator(bool b) {
        yield return b ? A() : B();         // Iterator: PP? PP?
    }
    public static int InLoop(bool b) { var r = 0;
        foreach (var i in new[] { 1, 2 })
            r += b ? A() : B();             // InLoop: PPC PPC
        return r; }
    public static string NullCondField(Base a) {
        return a?.ToString();               // NullCondField: PPC PPC
    }
    public static int? NullCondValue(Base a) {
        return a?.V;                        // NullCondValue: PPC PPC
    }
    public static bool AndSimple(bool a, bool b) {
        return a && b;                      // AndSimple: ??? ???
    }
    public static bool AndCompare(int a) {
        return a > 0 && a < 10;             // AndCompare: PPC PPC
    }
    public static void AndAssign(bool a, bool b) {
        var r = T(a) && T(b);               // AndAssign: PPC PPC
        Use(r); }
    public static void TernaryUnused(bool b) {
        _ = b ? A() : B();                  // TernaryUnused: PPC PPC
    }
    public static int RefTernary(bool b, int[] x, int[] y) {
        ref var r = ref (b ? ref x[0] : ref y[0]); // RefTernary: PPC PPC
        return r; }
    static readonly int Once = 3;
    public static int FieldArm(bool b) {
        return b ? Once : sink;             // FieldArm: PPC PPC
    }
}
