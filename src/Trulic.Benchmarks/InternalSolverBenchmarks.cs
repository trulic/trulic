using BenchmarkDotNet.Attributes;
using Microsoft.Z3;
using Trulic.Verification.Smt;
using Trulic.Verification.Smt.Internal;
using IrBoolExpr = Trulic.Verification.Smt.Ir.BoolExpr;
using IrContext = Trulic.Verification.Smt.Ir.Context;
using IrExpr = Trulic.Verification.Smt.Ir.Expr;

namespace Trulic.Benchmarks;

/// <summary>
/// Compares the pure-C# internal SMT solver against the improved Z3 worker path on cold (unique)
/// queries across Trulic's primary solver fragments, plus the O(1) feature-gate decision cost
/// when a query routes to Z3.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class InternalSolverBenchmarks
{
    private long _nonce;
    private IrBoolExpr[] _nonLinearAssertions = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Pre-build an unsupported (non-linear) assertion for the zero-overhead decision-gate benchmark.
        var ctx = new IrContext();
        var x = ctx.MkIntConst("x");
        var y = ctx.MkIntConst("y");
        _nonLinearAssertions = [ctx.MkEq(ctx.MkMul(x, y), ctx.MkInt(42))];

        // Validate every benchmark produces its expected status and warm the Z3 worker once.
        AssertStatus(IntLinearProof_Internal(), Status.UNSATISFIABLE);
        AssertStatus(IntLinearProof_Z3(), Status.UNSATISFIABLE);
        AssertStatus(DecimalLinearProof_Internal(), Status.UNSATISFIABLE);
        AssertStatus(DecimalLinearProof_Z3(), Status.UNSATISFIABLE);
        AssertStatus(DecisionTableReachability_Internal(), Status.SATISFIABLE);
        AssertStatus(DecisionTableReachability_Z3(), Status.SATISFIABLE);
        AssertStatus(CheckSatFieldUf_Internal(), Status.SATISFIABLE);
        AssertStatus(CheckSatFieldUf_Z3(), Status.SATISFIABLE);
        AssertStatus(IteAbsProof_Internal(), Status.UNSATISFIABLE);
        AssertStatus(IteAbsProof_Z3(), Status.UNSATISFIABLE);
        if (DecisionGate_UnsupportedNonLinear())
            throw new InvalidOperationException("Non-linear query must route to Z3 (TrySolve returns null).");
    }

    [Benchmark]
    public Status IntLinearProof_Internal() => RunIntLinearProof(useZ3: false);

    [Benchmark]
    public Status IntLinearProof_Z3() => RunIntLinearProof(useZ3: true);

    [Benchmark]
    public Status DecimalLinearProof_Internal() => RunDecimalLinearProof(useZ3: false);

    [Benchmark]
    public Status DecimalLinearProof_Z3() => RunDecimalLinearProof(useZ3: true);

    [Benchmark]
    public Status DecisionTableReachability_Internal() => RunDecisionTable(useZ3: false);

    [Benchmark]
    public Status DecisionTableReachability_Z3() => RunDecisionTable(useZ3: true);

    [Benchmark]
    public Status CheckSatFieldUf_Internal() => RunCheckSatUf(useZ3: false);

    [Benchmark]
    public Status CheckSatFieldUf_Z3() => RunCheckSatUf(useZ3: true);

    [Benchmark]
    public Status IteAbsProof_Internal() => RunIteAbsProof(useZ3: false);

    [Benchmark]
    public Status IteAbsProof_Z3() => RunIteAbsProof(useZ3: true);

    [Benchmark]
    public bool DecisionGate_UnsupportedNonLinear() =>
        InternalSmtSolver.TrySolve(_nonLinearAssertions, [], needBindings: false, CancellationToken.None) is not null;

    private Status RunIntLinearProof(bool useZ3)
    {
        var k = (++_nonce % 100_000) + 1;
        using var scope = useZ3 ? SolverBounds.UseInternalSolverDisabledForTests() : null;
        using var ctx = new IrContext();
        var solver = SolverBounds.NewSolver(ctx);
        var x = ctx.MkIntConst("x");
        var y = ctx.MkIntConst("y");
        solver.Assert(ctx.MkGe(x, ctx.MkInt(k)));
        solver.Assert(ctx.MkGe(y, ctx.MkInt(0)));
        solver.Assert(ctx.MkLt(ctx.MkAdd(x, y), ctx.MkInt(k)));
        return solver.Check();
    }

    private Status RunDecimalLinearProof(bool useZ3)
    {
        var k = (int)((++_nonce % 100_000) + 1);
        using var scope = useZ3 ? SolverBounds.UseInternalSolverDisabledForTests() : null;
        using var ctx = new IrContext();
        var solver = SolverBounds.NewSolver(ctx);
        var a = ctx.MkRealConst("a");
        var b = ctx.MkRealConst("b");
        solver.Assert(ctx.MkHeldExactly(a));
        solver.Assert(ctx.MkHeldExactly(b));
        solver.Assert(ctx.MkGe(a, ctx.MkReal(k, 1)));
        solver.Assert(ctx.MkGe(b, ctx.MkReal(0, 1)));
        solver.Assert(ctx.MkLt(ctx.MkAdd(a, b), ctx.MkReal(k, 1)));
        return solver.Check();
    }

    private Status RunDecisionTable(bool useZ3)
    {
        var offset = (++_nonce % 100_000) * 20;
        using var scope = useZ3 ? SolverBounds.UseInternalSolverDisabledForTests() : null;
        using var ctx = new IrContext();
        var solver = SolverBounds.NewSolver(ctx);
        var tier = ctx.MkIntConst("tier");
        var amount = ctx.MkIntConst("amount");
        for (var i = 0; i < 15; i++)
        {
            solver.Assert(ctx.MkNot(ctx.MkAnd(
                ctx.MkEq(tier, ctx.MkInt(i)),
                ctx.MkGe(amount, ctx.MkInt(offset + i)))));
        }
        solver.Assert(ctx.MkEq(tier, ctx.MkInt(15)));
        solver.Assert(ctx.MkGe(amount, ctx.MkInt(offset + 15)));
        return solver.Check();
    }

    private Status RunCheckSatUf(bool useZ3)
    {
        var k = (++_nonce % 100_000) + 1;
        using var scope = useZ3 ? SolverBounds.UseInternalSolverDisabledForTests() : null;
        using var ctx = new IrContext();
        var solver = SolverBounds.NewSolver(ctx);
        var shapeSort = ctx.MkUninterpretedSort("Shape_Order");
        var order = ctx.MkConst("o", shapeSort);
        var fieldLen = ctx.MkFuncDecl("Field_Length", shapeSort, ctx.IntSort);
        var len = (Trulic.Verification.Smt.Ir.ArithExpr)ctx.MkApp(fieldLen, order);
        solver.Assert(ctx.MkGt(len, ctx.MkInt(k)));
        solver.Assert(ctx.MkLe(len, ctx.MkInt(k + 10)));
        return solver.Check();
    }

    private Status RunIteAbsProof(bool useZ3)
    {
        var k = (++_nonce % 100_000) + 1;
        using var scope = useZ3 ? SolverBounds.UseInternalSolverDisabledForTests() : null;
        using var ctx = new IrContext();
        var solver = SolverBounds.NewSolver(ctx);
        var x = ctx.MkIntConst("x");
        var kExpr = ctx.MkInt(k);
        var abs = (Trulic.Verification.Smt.Ir.ArithExpr)ctx.MkITE(
            ctx.MkGe(x, kExpr),
            ctx.MkSub(x, kExpr),
            ctx.MkSub(kExpr, x));
        solver.Assert(ctx.MkLt(abs, ctx.MkInt(0)));
        return solver.Check();
    }

    private static void AssertStatus(Status actual, Status expected)
    {
        if (actual != expected)
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }
}
