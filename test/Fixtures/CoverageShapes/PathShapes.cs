// Expressions and statements that choose a path. The comment on each gives the outcome of every branch on the line
// after the first path ran, the second, and both: C covered, P partly covered, ? can't tell. Unoptimized, then optimized.
public static class PathShapes
{
    static int sink; static void Use(int x) => sink += x; static int A() => 1; static int B() => 2; static bool T(bool b) => b;
    public static int IfNoElse(bool b) { var r = 0;
        if (b)                              // IfNoElse: ??? ???
        { r = A(); }
        Use(r);
        return r; }
    public static int IfElse(bool b) { int r;
        if (b)                              // IfElse: PPC PPC
        { r = A(); }
        else { r = B(); }
        return r; }
    public static int EarlyReturn(bool b) {
        if (b)                              // EarlyReturn: PPC PPC
        { return A(); }
        return B(); }
    public static int GuardThrow(bool b) {
        if (b)                              // GuardThrow: CPC CPC
        { throw new ArgumentException("x"); }
        return B(); }
    public static int Ternary(bool b) {
        return b ? A() : B();               // Ternary: PPC PPC
    }
    public static int TernaryConst(bool b) {
        return b ? 1 : 2;                   // TernaryConst: PPC PPC
    }
    public static int TernaryLocal(bool b) {
        var r = b ? A() : B();              // TernaryLocal: PPC PPC
        Use(r); return r; }
    public static int TernaryArg(bool b) {
        Use(b ? A() : B());                 // TernaryArg: PPC PPC
        return 0; }
    public static bool And(bool a, bool b) {
        return T(a) && T(b);                // And: PPC PPC
    }
    public static bool Or(bool a, bool b) {
        return T(a) || T(b);                // Or: PPC PPC
    }
    public static int IfAnd(bool a, bool b) {
        if (T(a) && T(b))                   // IfAnd: PPC,??C PPC,???
        { return A(); }
        return B(); }
    public static int IfOr(bool a, bool b) {
        if (T(a) || T(b))                   // IfOr: PPP,??C PPP,???
        { return A(); }
        return B(); }
    public static string Coalesce(string a) {
        return a ?? "x";                    // Coalesce: P?? P??
    }
    public static string CoalesceCall(string a) {
        return a ?? A().ToString();         // CoalesceCall: P?? P??
    }
    public static string CoalesceLocal(string a) {
        var r = a ?? A().ToString();        // CoalesceLocal: P?? P??
        Use(r.Length); return r; }
    public static string CoalesceThrow(string a) {
        return a ?? throw new ArgumentException("x"); // CoalesceThrow: PPC PPC
    }
    public static int Nullable(int? a) {
        return a ?? 5;                      // Nullable: ??? ???
    }
    public static string NullCond(string a) {
        return a?.Trim();                   // NullCond: PPC PPC
    }
    public static void NullCondStatement(List<int> a) {
        a?.Add(1);                          // NullCondStatement: PPC ?P?
    }
    public static int While(int n) {
        while (n > 0) { n--; }              // While
        return n; }
    public static int For(int n) { var r = 0;
        for (var i = 0; i < n; i++) { r += i; } // For
        return r; }
    public static int ForEach(int[] a) { var r = 0;
        foreach (var i in a) { r += i; }    // ForEach
        return r; }
    public static bool PatternOr(int n) {
        return n is 1 or 5;                 // PatternOr
    }
    public static bool PatternRange(int n) {
        return n is > 0 and < 10;           // PatternRange
    }
    public static int SwitchStatement(int n) {
        switch (n)                          // SwitchStatement: PPP PPP
        {
            case 1: return A();
            case 7: return B();
            default: return 3;
        } }
    public static int SwitchExpression(int n) {
        return n switch                     // SwitchExpression: PPP PPP
        { 1 => A(), 7 => B(), _ => 3 }; }
    public static async Task<int> AsyncTernary(bool b) {
        await Task.Yield();
        return b ? A() : B();               // AsyncTernary: PP? PP?
    }
    public static async Task<int> AsyncAwaitArm(Task<bool> b) {
        return await b ? A() : B();         // AsyncAwaitArm: ??? ???
    }
    public static int Lambda(int[] a) {
        return a.Where(v => v > 0).Count(); // Lambda
    }
    public static int LambdaAndTernary(bool b, int[] a) {
        return b ? A() : a.Where(v => v > 2).Count(); // LambdaAndTernary: PP? PP?
    }
    public static int Nested(bool a, bool b) {
        return a ? A() : b ? B() : 3;       // Nested: ???,??? ???,???
    }
    public static bool CompareOnly(int n) {
        return n > 3;                       // CompareOnly
    }
    public static int Throws(bool b) {
        return T(b) && Boom() ? A() : B();  // Throws: ???,??? ???,???
    }
    static bool Boom() => throw new InvalidOperationException();
    public static int IfNoElseLast(bool b) {
        if (b)                              // IfNoElseLast: ??? ???
            Use(1);
        return 0; }
    public static void IfNoElseVoid(bool b) {
        if (b)                              // IfNoElseVoid: ??? ???
        { Use(1); }
    }
    public static int IfConst(bool b) {
        if (b) { return 1; } return 2;      // IfConst: PPC PPC
    }
}
