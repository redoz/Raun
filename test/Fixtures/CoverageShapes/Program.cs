using Microsoft.Testing.Extensions;
using Raun.Mtp;

// Calls every shape with inputs that take its first path, its second path, or both. CoverageShapeTests runs this
// under Microsoft's collector and checks what Raun concludes. It holds no scenarios: the collector needs a host.
var paths = Environment.GetEnvironmentVariable("RAUN_SHAPE_PATHS") ?? "";
void Both(Action<bool> call)
{
    if (paths is "first" or "both") { Try(() => call(true)); }
    if (paths is "second" or "both") { Try(() => call(false)); }
}
static void Try(Action call)
{
    try { call(); }
    catch (Exception) { }
}
Both(b => PathShapes.IfNoElse(b)); Both(b => PathShapes.IfElse(b)); Both(b => PathShapes.EarlyReturn(b)); Both(b => PathShapes.GuardThrow(b)); Both(b => PathShapes.Ternary(b)); Both(b => PathShapes.TernaryConst(b));
Both(b => PathShapes.TernaryLocal(b)); Both(b => PathShapes.TernaryArg(b)); Both(b => PathShapes.And(b, true)); Both(b => PathShapes.Or(!b, true)); Both(b => PathShapes.IfAnd(b, true)); Both(b => PathShapes.IfOr(!b, true));
Both(b => PathShapes.Coalesce(b ? "a" : null)); Both(b => PathShapes.CoalesceCall(b ? "a" : null)); Both(b => PathShapes.CoalesceLocal(b ? "a" : null)); Both(b => PathShapes.CoalesceThrow(b ? "a" : null));
Both(b => PathShapes.Nullable(b ? 1 : null)); Both(b => PathShapes.NullCond(b ? "a" : null)); Both(b => PathShapes.NullCondStatement(b ? [] : null)); Both(b => PathShapes.While(b ? 2 : 0)); Both(b => PathShapes.For(b ? 2 : 0)); Both(b => PathShapes.ForEach(b ? [1] : []));
Both(b => PathShapes.PatternOr(b ? 1 : 3)); Both(b => PathShapes.PatternRange(b ? 5 : 0)); Both(b => PathShapes.SwitchStatement(b ? 1 : 7)); Both(b => PathShapes.SwitchExpression(b ? 1 : 7));
Both(b => PathShapes.AsyncTernary(b).Wait()); Both(b => PathShapes.AsyncAwaitArm(Task.FromResult(b)).Wait()); Both(b => PathShapes.Lambda(b ? [1] : [0])); Both(b => PathShapes.LambdaAndTernary(b, [1])); Both(b => PathShapes.Nested(b, true));
Both(b => PathShapes.CompareOnly(b ? 5 : 1)); Both(b => PathShapes.Throws(b)); Both(b => PathShapes.IfNoElseLast(b)); Both(b => PathShapes.IfNoElseVoid(b)); Both(b => PathShapes.IfConst(b));

Both(b => TrickyShapes.Branchless10(b)); Both(b => TrickyShapes.BranchlessPlusPattern(true, b ? 1 : 3)); Both(b => TrickyShapes.BoolConst(b)); Both(b => TrickyShapes.ToAnd(b)); Both(b => TrickyShapes.SameArms(b)); Both(b => TrickyShapes.IsType(b ? new Derived() : new Base()));
Both(b => TrickyShapes.IsNull(b ? null : "x")); Both(b => TrickyShapes.PatternCond(b ? 1 : 3)); Both(b => TrickyShapes.PropertyPattern(b ? "abc" : null)); Both(b => TrickyShapes.Lifted(b ? 5 : null)); Both(b => TrickyShapes.TupleEq(1, b ? 2 : 3));
Both(b => TrickyShapes.AwaitArm(b).Wait()); Both(b => TrickyShapes.AwaitSlowArm(b).Wait()); Both(b => TrickyShapes.AwaitCoalesce(Task.FromResult(b ? "a" : null)).Wait()); Both(b => TrickyShapes.MethodGroup(b, [1])); Both(b => TrickyShapes.ThrowAfter(b)); Both(b => TrickyShapes.TryFinally(b));
Both(b => TrickyShapes.Interpolated(b)); Both(b => TrickyShapes.Generic(b, "a", "b")); Both(b => TrickyShapes.BoxedArms(b, new Base(), new Derived())); Both(b => TrickyShapes.Iterator(b).ToList()); Both(b => TrickyShapes.InLoop(b)); Both(b => TrickyShapes.NullCondField(b ? new Base() : null)); Both(b => TrickyShapes.NullCondValue(b ? new Base() : null));
Both(b => TrickyShapes.AndSimple(b, true)); Both(b => TrickyShapes.AndCompare(b ? 5 : 0)); Both(b => TrickyShapes.AndAssign(b, true)); Both(b => TrickyShapes.TernaryUnused(b)); Both(b => TrickyShapes.RefTernary(b, [1], [2])); Both(b => TrickyShapes.FieldArm(b));

return await RaunTestApplication.RunAsync(args, configure: builder => builder.AddCodeCoverageProvider());
