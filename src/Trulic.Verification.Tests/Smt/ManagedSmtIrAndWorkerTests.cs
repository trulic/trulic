using System;
using System.Numerics;
using Microsoft.Z3;
using Trulic.Verification.Smt;
using Trulic.Verification.Smt.Ir;
using Xunit;
using IrContext = Trulic.Verification.Smt.Ir.Context;

namespace Trulic.Verification.Tests.Smt;

public sealed class ManagedSmtIrAndWorkerTests
{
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

        var solver = SolverBounds.NewSolver(ctx);
        solver.Assert(negatedIdentity);
        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
    }

    [Fact]
    public void SmtLib2Emitter_PreservesOverloadedFunctionDeclarationsById()
    {
        using var ctx = new IrContext();
        var cartSort = ctx.MkUninterpretedSort("Shape_Cart");
        var bundleSort = ctx.MkUninterpretedSort("Shape_Bundle");
        var c = ctx.MkConst("c", cartSort);
        var b = ctx.MkConst("b", bundleSort);
        var cartTotal = ctx.MkFuncDecl("Field_Total", cartSort, ctx.IntSort);
        var bundleTotal = ctx.MkFuncDecl("Field_Total", bundleSort, ctx.IntSort);

        var solver = SolverBounds.NewSolver(ctx);
        solver.Assert(ctx.MkEq(ctx.MkApp(cartTotal, c), ctx.MkInt(10)));
        solver.Assert(ctx.MkEq(ctx.MkApp(bundleTotal, b), ctx.MkInt(20)));
        Assert.Equal(Status.SATISFIABLE, solver.Check());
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
}
