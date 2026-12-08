using System;
using System.Numerics;
using System.Threading;
using Microsoft.Z3;
using Trulic.Verification.Smt;
using Trulic.Verification.Smt.Internal;
using Trulic.Verification.Smt.Ir;
using Xunit;
using IrArithExpr = Trulic.Verification.Smt.Ir.ArithExpr;
using IrBoolExpr = Trulic.Verification.Smt.Ir.BoolExpr;
using IrContext = Trulic.Verification.Smt.Ir.Context;

namespace Trulic.Verification.Tests.Smt;

public sealed class InternalSmtSolverTests
{
    // ---- BigRational & DeltaRational -----------------------------------------

    [Fact]
    public void BigRational_NormalizesSignsReductionAndBigIntegerOverflow()
    {
        Assert.Equal(BigRational.Create(-3, 4), BigRational.Create(6, -8));
        Assert.Equal(BigRational.Zero, BigRational.Create(0, -99));

        var min = BigRational.FromInt64(long.MinValue);
        Assert.Equal(new BigInteger(long.MinValue), min.Numerator);
        Assert.Equal(BigInteger.One, min.Denominator);
        Assert.Equal(BigRational.FromBigInteger(-new BigInteger(long.MinValue)), -min);

        var bigA = BigRational.FromInt64(long.MaxValue);
        var product = bigA * bigA;
        Assert.Equal(new BigInteger(long.MaxValue) * new BigInteger(long.MaxValue), product.Numerator);
        Assert.Equal(BigInteger.One, product.Denominator);

        var sum = BigRational.Create(1, 3) + BigRational.Create(1, 6);
        Assert.Equal(BigRational.Create(1, 2), sum);
        Assert.Equal("1/2", sum.ToModelString());
        Assert.Equal("5", BigRational.FromInt64(5).ToModelString());
    }

    [Fact]
    public void BigRational_FloorAndCeiling_HandlePositiveAndNegativeFractions()
    {
        Assert.Equal(new BigInteger(2), BigRational.Create(7, 3).Floor());
        Assert.Equal(new BigInteger(3), BigRational.Create(7, 3).Ceiling());
        Assert.Equal(new BigInteger(-3), BigRational.Create(-7, 3).Floor());
        Assert.Equal(new BigInteger(-2), BigRational.Create(-7, 3).Ceiling());
        Assert.Equal(new BigInteger(-2), BigRational.FromInt64(-2).Floor());
        Assert.Equal(new BigInteger(-2), BigRational.FromInt64(-2).Ceiling());
    }

    [Fact]
    public void BigRational_IsExactDecimal_MatchesDotNetDecimalDomain()
    {
        Assert.True(BigRational.Zero.IsExactDecimal());
        Assert.True(BigRational.FromBigInteger(new BigInteger(decimal.MaxValue)).IsExactDecimal());
        Assert.True(BigRational.FromBigInteger(new BigInteger(decimal.MinValue)).IsExactDecimal());
        Assert.False(BigRational.FromBigInteger(new BigInteger(decimal.MaxValue) + 1).IsExactDecimal());
        Assert.False(BigRational.FromBigInteger(new BigInteger(decimal.MinValue) - 1).IsExactDecimal());

        var tenPow28 = BigInteger.Pow(10, 28);
        var tenPow29 = BigInteger.Pow(10, 29);
        Assert.True(BigRational.Create(BigInteger.One, tenPow28).IsExactDecimal());
        Assert.False(BigRational.Create(BigInteger.One, tenPow29).IsExactDecimal());

        Assert.True(BigRational.Create(1, 8).IsExactDecimal());
        Assert.True(BigRational.Create(1, 5).IsExactDecimal());
        Assert.False(BigRational.Create(1, 3).IsExactDecimal());
        Assert.False(BigRational.Create(1, 7).IsExactDecimal());
    }

    // ---- LinearSimplex: pure-interval fast path & Dual Simplex ---------------

    [Fact]
    public void LinearSimplex_PureIntervalFastPath_SolvesWithoutTableauAllocation()
    {
        var simplex = new LinearSimplex(2, [true, false], [false, true]);
        Assert.True(simplex.UsesPureIntervalFastPath);

        // x > 100 (Int) and 0 < y < 1 (Decimal)
        Assert.True(simplex.AssertBound(0, isUpper: false, new DeltaRational(BigRational.FromInt64(100), BigRational.One)));
        Assert.True(simplex.AssertBound(1, isUpper: false, new DeltaRational(BigRational.Zero, BigRational.One)));
        Assert.True(simplex.AssertBound(1, isUpper: true, new DeltaRational(BigRational.One, BigRational.MinusOne)));

        Assert.Equal(SimplexStatus.Sat, simplex.CheckFull(out var model));
        Assert.True(simplex.UsesPureIntervalFastPath);
        Assert.NotNull(model);
        Assert.Equal(BigRational.FromInt64(101), model![0]);
        Assert.True(model[1] > BigRational.Zero && model[1] < BigRational.One);
        Assert.True(model[1].IsExactDecimal());

        // Contradictory integer open interval 0 < x < 1 on a pushed frame -> UNSAT, then Pop recovers SAT.
        simplex.Push();
        Assert.True(simplex.AssertBound(0, isUpper: true, new DeltaRational(BigRational.FromInt64(101), BigRational.MinusOne)));
        Assert.Equal(SimplexStatus.Unsat, simplex.CheckFull(out _));
        simplex.Pop();

        Assert.Equal(SimplexStatus.Sat, simplex.CheckFull(out var recovered));
        Assert.NotNull(recovered);
        Assert.Equal(BigRational.FromInt64(101), recovered![0]);
    }

    [Fact]
    public void LinearSimplex_PureIntervalFastPath_ReturnsUnknownForNonDecimalForcedPoint()
    {
        var simplex = new LinearSimplex(1, [false], [true]);
        var oneThird = new DeltaRational(BigRational.Create(1, 3));
        Assert.True(simplex.AssertBound(0, isUpper: false, oneThird));
        Assert.True(simplex.AssertBound(0, isUpper: true, oneThird));
        Assert.True(simplex.UsesPureIntervalFastPath);
        Assert.Equal(SimplexStatus.Unknown, simplex.CheckFull(out _));
    }

    [Fact]
    public void LinearSimplex_MultiVariableDualSimplex_AndBranchAndBound_EnforceIntegrality()
    {
        // 2*x + 2*y == 3 is SAT over Real, UNSAT over Int.
        var realSimplex = new LinearSimplex(2, [false, false], [false, false]);
        var sReal = realSimplex.RegisterLinearExpr(
            [(0, BigRational.FromInt64(2)), (1, BigRational.FromInt64(2))], out _);
        Assert.False(realSimplex.UsesPureIntervalFastPath);
        Assert.True(realSimplex.AssertBound(sReal, isUpper: false, new DeltaRational(BigRational.FromInt64(3))));
        Assert.True(realSimplex.AssertBound(sReal, isUpper: true, new DeltaRational(BigRational.FromInt64(3))));
        Assert.Equal(SimplexStatus.Sat, realSimplex.CheckFull(out var realModel));
        Assert.Equal(BigRational.FromInt64(3), BigRational.FromInt64(2) * realModel![0] + BigRational.FromInt64(2) * realModel[1]);

        var intSimplex = new LinearSimplex(2, [true, true], [false, false]);
        var sInt = intSimplex.RegisterLinearExpr(
            [(0, BigRational.FromInt64(2)), (1, BigRational.FromInt64(2))], out _);
        Assert.True(intSimplex.AssertBound(0, isUpper: false, new DeltaRational(BigRational.Zero)));
        Assert.True(intSimplex.AssertBound(0, isUpper: true, new DeltaRational(BigRational.FromInt64(2))));
        Assert.True(intSimplex.AssertBound(1, isUpper: false, new DeltaRational(BigRational.Zero)));
        Assert.True(intSimplex.AssertBound(1, isUpper: true, new DeltaRational(BigRational.FromInt64(2))));
        Assert.True(intSimplex.AssertBound(sInt, isUpper: false, new DeltaRational(BigRational.FromInt64(3))));
        Assert.True(intSimplex.AssertBound(sInt, isUpper: true, new DeltaRational(BigRational.FromInt64(3))));
        Assert.Equal(SimplexStatus.Unsat, intSimplex.CheckFull(out _));

        // Respect branch budget: with maxBranchNodes: 0, fractional relaxation returns Unknown instead of guessing.
        Assert.Equal(SimplexStatus.Unknown, intSimplex.CheckFull(out _, maxBranchNodes: 0));

        // Unbounded parity contradiction stops at the branch budget rather than looping.
        var unboundedInt = new LinearSimplex(2, [true, true], [false, false]);
        var sUnbounded = unboundedInt.RegisterLinearExpr(
            [(0, BigRational.FromInt64(2)), (1, BigRational.FromInt64(2))], out _);
        Assert.True(unboundedInt.AssertBound(sUnbounded, isUpper: false, new DeltaRational(BigRational.FromInt64(3))));
        Assert.True(unboundedInt.AssertBound(sUnbounded, isUpper: true, new DeltaRational(BigRational.FromInt64(3))));
        Assert.Equal(SimplexStatus.Unknown, unboundedInt.CheckFull(out _));
    }

    // ---- InternalSmtSolver: supported theories + Z3 differential check -------

    [Fact]
    public void InternalSolver_PureBoolAndUnitSubstitution_MatchZ3()
    {
        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        using var ctx = new IrContext();

        var a = ctx.MkBoolConst("a");
        var b = ctx.MkBoolConst("b");
        var c = ctx.MkBoolConst("c");

        // (a => b) && (b => c) && a && !c is UNSAT.
        var unsatAssertions = new IrBoolExpr[]
        {
            ctx.MkImplies(a, b),
            ctx.MkImplies(b, c),
            a,
            ctx.MkNot(c),
        };
        var internalUnsat = InternalSmtSolver.TrySolve(unsatAssertions, [], needBindings: false, CancellationToken.None);
        Assert.NotNull(internalUnsat);
        Assert.Equal(Status.UNSATISFIABLE, internalUnsat!.Status);

        var solver = SolverBounds.NewSolver(ctx);
        foreach (var expr in unsatAssertions) solver.Assert(expr);
        Assert.Equal(Status.UNSATISFIABLE, solver.Check());

        // Unit arithmetic substitution: x == 5 && y == x + 3 && y == 8 is SAT.
        var x = ctx.MkIntConst("x");
        var y = ctx.MkIntConst("y");
        var satSolver = SolverBounds.NewSolver(ctx);
        satSolver.Assert(ctx.MkEq(x, ctx.MkInt(5)));
        satSolver.Assert(ctx.MkEq(y, ctx.MkAdd(x, ctx.MkInt(3))));
        satSolver.Assert(ctx.MkEq(y, ctx.MkInt(8)));
        Assert.Equal(Status.SATISFIABLE, satSolver.Check(y));
        Assert.Equal("8", satSolver.Model!.Eval(y));
    }

    [Fact]
    public void InternalSolver_LiaLraMixedInt2RealAndIte_MatchZ3()
    {
        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        using var ctx = new IrContext();

        var n = ctx.MkIntConst("n");
        var r = ctx.MkRealConst("r");
        var absN = (Trulic.Verification.Smt.Ir.IntExpr)ctx.MkITE(ctx.MkGe(n, ctx.MkInt(0)), n, ctx.MkUnaryMinus(n));
        var assertions = new IrBoolExpr[]
        {
            ctx.MkEq(r, ctx.MkInt2Real(absN)),
            ctx.MkLt(r, ctx.MkReal(0, 1)),
        };

        var direct = InternalSmtSolver.TrySolve(assertions, [], needBindings: false, CancellationToken.None);
        Assert.NotNull(direct);
        Assert.Equal(Status.UNSATISFIABLE, direct!.Status);

        var solver = SolverBounds.NewSolver(ctx);
        foreach (var expr in assertions) solver.Assert(expr);
        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
    }

    [Fact]
    public void InternalSolver_GroundUfAckermannization_AndOverloadedDecls_MatchZ3()
    {
        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        using var ctx = new IrContext();

        var cartSort = ctx.MkUninterpretedSort("Shape_Cart");
        var bundleSort = ctx.MkUninterpretedSort("Shape_Bundle");
        var c1 = ctx.MkConst("c1", cartSort);
        var c2 = ctx.MkConst("c2", cartSort);
        var b1 = ctx.MkConst("b1", bundleSort);

        // Overloaded UF name with distinct domain sorts (as SmtExprEncoder emits for shared field names).
        var cartTotal = ctx.MkFuncDecl("Field_Total", cartSort, ctx.IntSort);
        var bundleTotal = ctx.MkFuncDecl("Field_Total", bundleSort, ctx.IntSort);

        // c1 == c2 && Field_Total(c1) != Field_Total(c2) is UNSAT by congruence.
        var unsatAssertions = new IrBoolExpr[]
        {
            ctx.MkEq(c1, c2),
            ctx.MkNot(ctx.MkEq(ctx.MkApp(cartTotal, c1), ctx.MkApp(cartTotal, c2))),
        };
        var directUnsat = InternalSmtSolver.TrySolve(unsatAssertions, [], needBindings: false, CancellationToken.None);
        Assert.NotNull(directUnsat);
        Assert.Equal(Status.UNSATISFIABLE, directUnsat!.Status);

        var unsatSolver = SolverBounds.NewSolver(ctx);
        foreach (var e in unsatAssertions) unsatSolver.Assert(e);
        Assert.Equal(Status.UNSATISFIABLE, unsatSolver.Check());

        // Distinct overload on another sort must NOT alias Cart's Field_Total.
        var satAssertions = new IrBoolExpr[]
        {
            ctx.MkEq(ctx.MkApp(cartTotal, c1), ctx.MkInt(10)),
            ctx.MkEq(ctx.MkApp(bundleTotal, b1), ctx.MkInt(20)),
        };
        var directSat = InternalSmtSolver.TrySolve(satAssertions, [], needBindings: false, CancellationToken.None);
        Assert.NotNull(directSat);
        Assert.Equal(Status.SATISFIABLE, directSat!.Status);

        var satSolver = SolverBounds.NewSolver(ctx);
        foreach (var e in satAssertions) satSolver.Assert(e);
        Assert.Equal(Status.SATISFIABLE, satSolver.Check());
    }

    [Fact]
    public void InternalSolver_UfTupleCap_FallsBackCleanlyToZ3()
    {
        using var ctx = new IrContext();
        var f = ctx.MkFuncDecl("f", ctx.IntSort, ctx.IntSort);
        var assertions = new IrBoolExpr[7];
        for (var i = 0; i < 7; i++)
        {
            var x = ctx.MkIntConst($"x{i}");
            assertions[i] = ctx.MkEq(ctx.MkApp(f, x), ctx.MkInt(i));
        }

        // > 6 distinct tuples for one UF exceeds Ackermann cap and returns null for Z3 fallback.
        Assert.Null(InternalSmtSolver.TrySolve(assertions, [], needBindings: false, CancellationToken.None));

        var solver = SolverBounds.NewSolver(ctx);
        foreach (var e in assertions) solver.Assert(e);
        Assert.Equal(Status.SATISFIABLE, solver.Check());
    }

    [Fact]
    public void InternalSolver_HeldExactly_HandlesPositiveExactRangeViolationAndFallback()
    {
        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        using var ctx = new IrContext();

        // 1. Positive HeldExactly with forced non-decimal 3*a == 1 -> internal returns null, Z3 proves UNSAT.
        var a = ctx.MkRealConst("a");
        var nonDecimal = new IrBoolExpr[]
        {
            ctx.MkHeldExactly(a),
            ctx.MkEq(ctx.MkMul(ctx.MkReal(3, 1), a), ctx.MkReal(1, 1)),
        };
        Assert.Null(InternalSmtSolver.TrySolve(nonDecimal, [], needBindings: false, CancellationToken.None));
        var nonDecSolver = SolverBounds.NewSolver(ctx);
        foreach (var e in nonDecimal) nonDecSolver.Assert(e);
        Assert.Equal(Status.UNSATISFIABLE, nonDecSolver.Check());

        // 2. Overflow obligation `not(and(inRange, HeldExactly(sum)))` where unbounded sum violates range ->
        //    internal solves SAT directly via under-approximation and Z3 agrees SAT.
        var x = ctx.MkRealConst("x");
        var y = ctx.MkRealConst("y");
        var sum = ctx.MkAdd(x, y);
        var maxDec = ctx.MkReal("79228162514264337593543950335");
        var minDec = ctx.MkReal("-79228162514264337593543950335");
        var rangeViolation = new IrBoolExpr[]
        {
            ctx.MkHeldExactly(x),
            ctx.MkHeldExactly(y),
            ctx.MkGe(x, minDec),
            ctx.MkLe(x, maxDec),
            ctx.MkGe(y, minDec),
            ctx.MkLe(y, maxDec),
            ctx.MkNot(ctx.MkAnd(ctx.MkGe(sum, minDec), ctx.MkLe(sum, maxDec), ctx.MkHeldExactly(sum))),
        };
        var directOverflow = InternalSmtSolver.TrySolve(rangeViolation, [], needBindings: false, CancellationToken.None);
        Assert.NotNull(directOverflow);
        Assert.Equal(Status.SATISFIABLE, directOverflow!.Status);

        var overflowSolver = SolverBounds.NewSolver(ctx);
        foreach (var e in rangeViolation) overflowSolver.Assert(e);
        Assert.Equal(Status.SATISFIABLE, overflowSolver.Check());

        // 3. In-range safe decimal `not(and(inRange, HeldExactly(x)))` -> under-approx is UNSAT so internal
        //    returns null (sound fallback) and Z3 proves UNSAT.
        var boundedSafe = new IrBoolExpr[]
        {
            ctx.MkHeldExactly(x),
            ctx.MkGe(x, ctx.MkReal(0, 1)),
            ctx.MkLe(x, ctx.MkReal(100, 1)),
            ctx.MkNot(ctx.MkAnd(ctx.MkGe(x, minDec), ctx.MkLe(x, maxDec), ctx.MkHeldExactly(x))),
        };
        Assert.Null(InternalSmtSolver.TrySolve(boundedSafe, [], needBindings: false, CancellationToken.None));

        var safeSolver = SolverBounds.NewSolver(ctx);
        foreach (var e in boundedSafe) safeSolver.Assert(e);
        Assert.Equal(Status.UNSATISFIABLE, safeSolver.Check());

        // 4. In-range precision failure (`x == 1/3`, `not(and(inRange, HeldExactly(x)))`) -> under-approx is UNSAT
        //    so internal returns null (sound fallback) and Z3 finds SAT.
        var precisionFailure = new IrBoolExpr[]
        {
            ctx.MkEq(ctx.MkMul(ctx.MkReal(3, 1), x), ctx.MkReal(1, 1)),
            ctx.MkNot(ctx.MkAnd(ctx.MkGe(x, minDec), ctx.MkLe(x, maxDec), ctx.MkHeldExactly(x))),
        };
        Assert.Null(InternalSmtSolver.TrySolve(precisionFailure, [], needBindings: false, CancellationToken.None));

        var precisionSolver = SolverBounds.NewSolver(ctx);
        foreach (var e in precisionFailure) precisionSolver.Assert(e);
        Assert.Equal(Status.SATISFIABLE, precisionSolver.Check());
    }

    [Fact]
    public void InternalSolver_UnsupportedFeatures_ShortCircuitAtFeatureGateAndFallBackToZ3()
    {
        using var ctx = new IrContext();
        var x = ctx.MkIntConst("x");
        var y = ctx.MkIntConst("y");
        var r = ctx.MkRealConst("r");
        var seqSort = ctx.MkSeqSort(ctx.IntSort);
        var seq = (Trulic.Verification.Smt.Ir.SeqExpr)ctx.MkConst("seq", seqSort);

        var cases = new (IrBoolExpr Assertion, Status Expected)[]
        {
            // HasNonLinear
            (ctx.MkEq(ctx.MkMul(x, y), ctx.MkInt(6)), Status.SATISFIABLE),
            // HasDivModFloor
            (ctx.MkEq(ctx.MkMod(x, ctx.MkInt(3)), ctx.MkInt(1)), Status.SATISFIABLE),
            // HasSeq
            (ctx.MkEq(ctx.MkLength(seq), ctx.MkInt(2)), Status.SATISFIABLE),
            // HasIsInt
            (ctx.MkAnd(ctx.MkIsInteger(r), ctx.MkEq(r, ctx.MkReal(1, 2))), Status.UNSATISFIABLE),
        };

        foreach (var (assertion, expected) in cases)
        {
            Assert.NotEqual(TermFeatures.None, assertion.Features & InternalSmtSolver.UnsupportedFeatures);
            Assert.Null(InternalSmtSolver.TrySolve([assertion], [], needBindings: false, CancellationToken.None));

            var solver = SolverBounds.NewSolver(ctx);
            solver.Assert(assertion);
            Assert.Equal(expected, solver.Check());
        }
    }

    [Fact]
    public void Z3Worker_ReusedContextRecycling_StaysDeterministicAcrossThreshold()
    {
        // Exercise more than 64 unique queries through the Z3 worker path to cross the
        // warm-context recycling boundary and verify zero stale state or rlimit drift.
        using var forceZ3 = SolverBounds.UseInternalSolverDisabledForTests();
        for (var i = 0; i < 72; i++)
        {
            using var ctx = new IrContext();
            var solver = SolverBounds.NewSolver(ctx);
            var x = ctx.MkIntConst("x");
            solver.Assert(ctx.MkGe(x, ctx.MkInt(i + 1)));
            solver.Assert(ctx.MkLt(x, ctx.MkInt(i + 1)));
            Assert.Equal(Status.UNSATISFIABLE, solver.Check());
        }
    }

    [Fact]
    public void SmtIr_DoesNotCollapseReflexiveEqualityToFalse_SoExportedProofQueriesStayFaithful()
    {
        using var ctx = new IrContext();
        var n = ctx.MkIntConst("n");
        var negatedIdentity = ctx.MkNot(ctx.MkEq(n, n));
        var query = SmtLib2Emitter.EmitQuery([negatedIdentity]);
        Assert.Contains("(declare-fun n () Int)", query, StringComparison.Ordinal);
        Assert.Contains("(= n n)", query, StringComparison.Ordinal);
        Assert.DoesNotContain("(assert false)", query, StringComparison.Ordinal);

        // Internal solver still discharges the reflexive contradiction immediately.
        var result = InternalSmtSolver.TrySolve([negatedIdentity], [], needBindings: false, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(Status.UNSATISFIABLE, result!.Status);
    }
}
