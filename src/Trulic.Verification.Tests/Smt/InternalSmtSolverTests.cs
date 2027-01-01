using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Trulic.Verification.Smt.Internal;
using Trulic.Verification.Smt.Ir;
using Xunit;
using IrArithExpr = Trulic.Verification.Smt.Ir.ArithExpr;
using IrBoolExpr = Trulic.Verification.Smt.Ir.BoolExpr;
using IrContext = Trulic.Verification.Smt.Ir.Context;
using CrossCheckOutcome = Trulic.Verification.SolverPolicy.Comparison;
using InternalSolverMode = Trulic.Verification.SolverPolicy.Mode;

namespace Trulic.Verification.Tests.Smt;

public sealed class InternalSmtSolverTests
{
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
    public void InternalSolver_DischargesReflexiveEqualityContradictionDirectly()
    {
        using var ctx = new IrContext();
        var n = ctx.MkIntConst("n");
        var negatedIdentity = ctx.MkNot(ctx.MkEq(n, n));

        var result = InternalSmtSolver.TrySolve([negatedIdentity], [], needBindings: false, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(Status.UNSATISFIABLE, result!.Status);
    }

    [Fact]
    public void LinearSimplex_BoundsAssertedBeforeTableauInit_ClampNonBasicValues()
    {
        // Asserting single-variable bounds before registering a multi-variable row must keep
        // non-basic variable values within their bounds once the tableau initializes.
        var lower = new LinearSimplex(2, [true, true], [false, false]);
        Assert.True(lower.AssertBound(0, isUpper: false, new DeltaRational(BigRational.FromInt64(10))));
        Assert.True(lower.AssertBound(1, isUpper: false, new DeltaRational(BigRational.Zero)));
        var sum = lower.RegisterLinearExpr([(0, BigRational.One), (1, BigRational.One)], out _);
        Assert.True(lower.AssertBound(sum, isUpper: true, new DeltaRational(BigRational.FromInt64(9))));
        Assert.Equal(SimplexStatus.Unsat, lower.CheckRelaxation());
        Assert.Equal(SimplexStatus.Unsat, lower.CheckFull(out _));

        var upper = new LinearSimplex(2, [true, true], [false, false]);
        Assert.True(upper.AssertBound(0, isUpper: true, new DeltaRational(BigRational.FromInt64(-5))));
        Assert.True(upper.AssertBound(1, isUpper: true, new DeltaRational(BigRational.Zero)));
        var sum2 = upper.RegisterLinearExpr([(0, BigRational.One), (1, BigRational.One)], out _);
        Assert.True(upper.AssertBound(sum2, isUpper: false, new DeltaRational(BigRational.FromInt64(-4))));
        Assert.Equal(SimplexStatus.Unsat, upper.CheckRelaxation());
        Assert.Equal(SimplexStatus.Unsat, upper.CheckFull(out _));
    }

    [Fact]
    public void InternalSolver_UnitPruningPureLinearAndIteBranches_MatchZ3()
    {
        using var crossCheck = SolverBounds.UseInternalSolverCrossCheckForTests();
        using var ctx = new IrContext();

        // Decision-table reachability: unit equality tier == 15 prunes 15 prior negated arms,
        // leaving a pure linear interval query with exact model verification.
        var tier = ctx.MkIntConst("tier");
        var amount = ctx.MkIntConst("amount");
        var dtSolver = SolverBounds.NewSolver(ctx);
        for (var i = 0; i < 15; i++)
        {
            dtSolver.Assert(ctx.MkNot(ctx.MkAnd(
                ctx.MkEq(tier, ctx.MkInt(i)),
                ctx.MkGe(amount, ctx.MkInt(100 + i)))));
        }
        dtSolver.Assert(ctx.MkEq(tier, ctx.MkInt(15)));
        dtSolver.Assert(ctx.MkGe(amount, ctx.MkInt(115)));
        Assert.Equal(Status.SATISFIABLE, dtSolver.Check(tier, amount));
        Assert.Equal("15", dtSolver.Model.Eval(tier));
        Assert.True(long.Parse(dtSolver.Model.Eval(amount), System.Globalization.CultureInfo.InvariantCulture) >= 115);

        // Streamlined binary-clause ITE lifting on both SAT and UNSAT branches.
        var x = ctx.MkIntConst("x");
        var k = ctx.MkInt(10);
        var abs = (Trulic.Verification.Smt.Ir.ArithExpr)ctx.MkITE(ctx.MkGe(x, k), ctx.MkSub(x, k), ctx.MkSub(k, x));

        var unsatIte = SolverBounds.NewSolver(ctx);
        unsatIte.Assert(ctx.MkLt(abs, ctx.MkInt(0)));
        Assert.Equal(Status.UNSATISFIABLE, unsatIte.Check());

        var satIte = SolverBounds.NewSolver(ctx);
        satIte.Assert(ctx.MkEq(abs, ctx.MkInt(5)));
        satIte.Assert(ctx.MkLt(x, k));
        Assert.Equal(Status.SATISFIABLE, satIte.Check(x));
        Assert.Equal("5", satIte.Model.Eval(x));
    }

    [Fact]
    public void BigRational_FastPaths_PreserveExactDecimalAndRoundingSemantics()
    {
        Assert.True(BigRational.Zero.IsExactDecimal());
        Assert.True(BigRational.FromInt64(long.MaxValue).IsExactDecimal());
        Assert.True(BigRational.FromInt64(long.MinValue).IsExactDecimal());
        Assert.True(BigRational.Create(3, 8).IsExactDecimal());
        Assert.True(BigRational.Create(-1, 100).IsExactDecimal());
        Assert.False(BigRational.Create(1, 3).IsExactDecimal());
        Assert.False(BigRational.Create(1, 7).IsExactDecimal());
        Assert.False(BigRational.Create(1, 1L << 29).IsExactDecimal());

        var maxDec = BigRational.Parse("79228162514264337593543950335");
        Assert.True(maxDec.IsExactDecimal());
        Assert.False((maxDec + BigRational.One).IsExactDecimal());

        Assert.Equal(BigRational.FromInt64(-2), BigRational.Create(-3, 2).FloorRational());
        Assert.Equal(BigRational.FromInt64(-1), BigRational.Create(-3, 2).CeilingRational());
        Assert.Equal(BigRational.FromInt64(1), BigRational.Create(3, 2).FloorRational());
        Assert.Equal(BigRational.FromInt64(2), BigRational.Create(3, 2).CeilingRational());
    }

    [Fact]
    public void SolverBounds_ResolveSolverMode_MapsAllValuesAndRejectsUnknown()
    {
        Assert.Equal(InternalSolverMode.Default, SolverBounds.ResolveSolverMode(null));
        Assert.Equal(InternalSolverMode.Default, SolverBounds.ResolveSolverMode(""));
        Assert.Equal(InternalSolverMode.Default, SolverBounds.ResolveSolverMode("   "));
        Assert.Equal(InternalSolverMode.Default, SolverBounds.ResolveSolverMode("auto"));
        Assert.Equal(InternalSolverMode.Default, SolverBounds.ResolveSolverMode("default"));
        Assert.Equal(InternalSolverMode.Default, SolverBounds.ResolveSolverMode("internal"));
        Assert.Equal(InternalSolverMode.Z3Only, SolverBounds.ResolveSolverMode("z3"));
        Assert.Equal(InternalSolverMode.Z3Only, SolverBounds.ResolveSolverMode(" Z3 "));
        Assert.Equal(InternalSolverMode.CrossCheck, SolverBounds.ResolveSolverMode("cross-check"));
        Assert.Equal(InternalSolverMode.CrossCheck, SolverBounds.ResolveSolverMode("CrossCheck"));

        var error = Assert.Throws<InvalidOperationException>(() => SolverBounds.ResolveSolverMode("crosschek"));
        Assert.Contains(SolverBounds.SolverModeVariable, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BoundedSolver_CompareCrossCheckStatus_MapsAllStatusPairs()
    {
        Assert.Equal(CrossCheckOutcome.Agreed, BoundedSolver.CompareCrossCheckStatus(Status.SATISFIABLE, Status.SATISFIABLE));
        Assert.Equal(CrossCheckOutcome.Agreed, BoundedSolver.CompareCrossCheckStatus(Status.UNSATISFIABLE, Status.UNSATISFIABLE));
        Assert.Equal(CrossCheckOutcome.Disagreed, BoundedSolver.CompareCrossCheckStatus(Status.SATISFIABLE, Status.UNSATISFIABLE));
        Assert.Equal(CrossCheckOutcome.Disagreed, BoundedSolver.CompareCrossCheckStatus(Status.UNSATISFIABLE, Status.SATISFIABLE));
        Assert.Equal(CrossCheckOutcome.Inconclusive, BoundedSolver.CompareCrossCheckStatus(Status.SATISFIABLE, Status.UNKNOWN));
        Assert.Equal(CrossCheckOutcome.Inconclusive, BoundedSolver.CompareCrossCheckStatus(Status.UNSATISFIABLE, Status.UNKNOWN));
    }

    [Fact]
    public void InternalSolver_CrossCheckMode_VerifiesFocusedCorpusAgainstZ3()
    {
        var source = """
            module CrossCheck.Corpus

            error DomainError {
              OutOfRange
            }

            type NonNegative: Integer
              check value >= 0 rejects DomainError.OutOfRange

            type BoundedScore: Integer
              check value >= 0 && value <= 100 rejects DomainError.OutOfRange

            type UnitPrice: Decimal
              check value >= 0.0 && value <= 1000.0 rejects DomainError.OutOfRange

            shape Order {
              Quantity: NonNegative
              Score: BoundedScore
              Price: UnitPrice
            }

            pure SafeAdjust(score: BoundedScore): BoundedScore
            {
              return score >= 10 ? score - 10 : 0

              verify "concrete" {
                (20) == 10
              }
            }

            pure UnsafeAdjust(score: BoundedScore): BoundedScore
            {
              return score >= 5 ? score - 10 : 0

              verify "concrete" {
                (20) == 10
              }
            }

            pure TierRate(o: Order): Integer
            {
              return o.Score >= 80 && o.Quantity >= 10 ? 3 : (o.Score >= 50 && o.Quantity >= 5 ? 2 : (o.Score >= 20 ? 1 : 0))

              verify "concrete" {
                (Order { Quantity: 10, Score: 90, Price: 12.50 }) == 3
              }
              verify "tier rate lower bound" forall (o) {
                (o) >= 0
              }
              verify "tier rate upper bound" forall (o) {
                (o) <= 3
              }
            }

            pure NonNegativeDiff(a: BoundedScore, b: BoundedScore): BoundedScore
            {
              return a >= b ? a - b : b - a

              verify "concrete" {
                (10, 3) == 7
              }
              verify "difference is non-negative" forall (a, b) {
                (a, b) >= 0
              }
            }
            """;

        var directory = Path.Combine(Path.GetTempPath(), "trulic-crosscheck-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "Corpus.trulic");
            File.WriteAllText(file, source.ReplaceLineEndings("\n"));

            var agreedBefore = InternalSolverStats.CrossCheckAgreed;
            var disagreedBefore = InternalSolverStats.CrossCheckDisagreed;

            VerifyRun run;
            using (SolverBounds.UseInternalSolverCrossCheckForTests())
            {
                run = VerifyRunner.RunFiles([file]);
            }

            Assert.NotEmpty(run.Modules);
            var errors = SemanticAnalyzer.Analyze(run.Modules).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            Assert.True(errors.Count == 0, "Fixture analysis errors:\n" + string.Join("\n", errors));

            Assert.Equal(disagreedBefore, InternalSolverStats.CrossCheckDisagreed);
            Assert.True(
                InternalSolverStats.CrossCheckAgreed > agreedBefore,
                "Expected the focused corpus to exercise and cross-check internal solver queries against Z3.");

            Assert.Contains(run.Results, r => r.EntryName.Contains("SafeAdjust", StringComparison.Ordinal) && r.State == VerificationState.Verified);
            Assert.Contains(run.Results, r => r.EntryName.Contains("NonNegativeDiff", StringComparison.Ordinal) && r.State == VerificationState.Verified);
            Assert.Contains(run.Results, r => r.EntryName.Contains("TierRate", StringComparison.Ordinal) && r.State == VerificationState.Verified);

            // UnsafeAdjust can land at -5 (when score = 5), so its alias landing MUST fail (SAT counterexample).
            Assert.Contains(run.Results, r => r.EntryName.Contains("UnsafeAdjust", StringComparison.Ordinal) && r.State == VerificationState.Failed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A claim that compares an <c>Integer</c> with a <c>Decimal</c> gets the answer that Z3 gives. A
    /// conditional with one branch of each type is a <c>Decimal</c>, and an <c>Integer</c> input takes integer
    /// values only. The false claims fail at one value that sampling does not find.</summary>
    [Theory]
    [InlineData("(member ? fee : 0.5) == 0.5", "(true, 3) == false", "!member && fee > 0 && fee < 1000000", "== (fee + 11 != 4722)", "fee = 4711, member = false")]
    [InlineData("(member ? 0.5 : fee) == 0.5", "(false, 3) == false", "member && fee > 0 && fee < 1000000", "== (fee + 11 != 4722)", "fee = 4711, member = true")]
    [InlineData("(member ? fee : 0.5) / 2 == 0.25", "(true, 3) == false", "!member && fee > 0 && fee < 1000000", "== (fee + 11 != 4722)", "fee = 4711, member = false")]
    [InlineData("(member ? fee : 0.5) == 0.5", "(true, 3) == false", "!member", "== true", null)]
    [InlineData("fee", "(true, 3) == 3", "fee > 0", "!= 0.9999999999999999999999999999", null)]
    [InlineData("fee", "(true, 3) == 3", "fee > 0", "!= 4711.0", "fee = 4711")]
    public void AClaimOverIntegerAndDecimal_GetsTheAnswerOfZ3(
        string value, string row, string domain, string claim, string? counterexample)
    {
        var source = $$"""
            module Shop.Fee

            pure Fee(member: Boolean, fee: Integer): {{(value == "fee" ? "Integer" : "Boolean")}} {
                return {{value}}

                verify "row" {
                    {{row}}
                }

                verify "claim" forall (member, fee) where {{domain}} {
                    (member, fee) {{claim}}
                }
            }
            """;

        foreach (var z3Only in new[] { true, false })
        {
            var result = Claim(source, z3Only);

            Assert.Equal((counterexample is null ? VerificationState.Verified : VerificationState.Failed, z3Only), (result.State, z3Only));
            if (counterexample is not null)
                Assert.Contains(counterexample, result.Message, StringComparison.Ordinal);
        }
    }

    // The one `forall` claim of the source, with the solver that a build uses or with Z3 alone.
    private static VerificationResult Claim(string source, bool z3Only)
    {
        var (module, parseErrors) = Trulic.Compiler.Syntax.TrulicParser.TryParse(source);
        Assert.Empty(parseErrors);
        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        using var solver = z3Only ? SolverBounds.UseInternalSolverDisabledForTests() : null;
        return Assert.Single(ProofConjectureDispatcher.Run(analysis.Modules.ToList(), ["Claim.trulic"]).Results,
            r => r.EntryName.Contains("claim", StringComparison.Ordinal));
    }

    [Fact]
    public void SameNameDifferentSortConstants_DoNotAliasToFalseUnsat()
    {
        using var ctx = new Trulic.Verification.Smt.Ir.Context();
        var xInt = (Trulic.Verification.Smt.Ir.IntExpr)ctx.MkConst("x", ctx.IntSort);
        var xReal = (Trulic.Verification.Smt.Ir.RealExpr)ctx.MkConst("x", ctx.RealSort);

        var assertions = new Trulic.Verification.Smt.Ir.BoolExpr[]
        {
            ctx.MkEq(xInt, ctx.MkInt(1)),
            ctx.MkEq(xReal, ctx.MkReal(5, 2)),
        };

        var response = InternalSmtSolver.TrySolve(
            assertions, [xInt, xReal], needBindings: false, System.Threading.CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal(Microsoft.Z3.Status.SATISFIABLE, response!.Status);
    }
}
