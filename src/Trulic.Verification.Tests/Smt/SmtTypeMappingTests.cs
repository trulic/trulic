using System;
using Microsoft.Z3;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Direct unit tests for <see cref="SmtTypeMapping"/>. Most callers reach
/// this through <see cref="SmtEncoder"/>; covering the mapping in isolation
/// pins each Trulic→Z3 sort decision (and the canonical zero per sort) as
/// part of the contract surface, so a future widening of the table is
/// caught before it slips downstream.
///
/// Z3 contexts are shared across these tests via a <see cref="IClassFixture{T}"/>
/// because spinning up and tearing down many <see cref="Context"/> objects
/// concurrently can race against the native library's process-global state.
/// One context, multiple read-only queries — exactly the SortFor / Zero
/// surface we want to exercise.
/// </summary>
public class SmtTypeMappingTests : IClassFixture<SmtTypeMappingTests.ContextFixture>
{
    private readonly Context _ctx;

    public SmtTypeMappingTests(ContextFixture fx) => _ctx = fx.Ctx;

    [Fact]
    public void SortFor_Integer_IsIntSort()
    {
        Assert.Equal(_ctx.IntSort, SmtTypeMapping.SortFor(_ctx, "Integer"));
    }

    [Fact]
    public void SortFor_Boolean_IsBoolSort()
    {
        Assert.Equal(_ctx.BoolSort, SmtTypeMapping.SortFor(_ctx, "Boolean"));
    }

    [Fact]
    public void SortFor_Decimal_IsRealSort()
    {
        Assert.Equal(_ctx.RealSort, SmtTypeMapping.SortFor(_ctx, "Decimal"));
    }

    [Fact]
    public void SortFor_UndeclaredDomainName_IsUninterpretedSort()
    {
        Assert.IsAssignableFrom<UninterpretedSort>(SmtTypeMapping.SortFor(_ctx, "Money"));
    }

    [Fact]
    public void SortFor_UnknownType_IsUninterpretedSort()
    {
        var sort = SmtTypeMapping.SortFor(_ctx, "OrderShape");
        Assert.IsAssignableFrom<UninterpretedSort>(sort);
        Assert.Equal("__trulic_sort_OrderShape", sort.Name.ToString());
    }

    [Fact]
    public void SortFor_UnknownType_ReturnsDistinctSortsPerName()
    {
        var a = SmtTypeMapping.SortFor(_ctx, "Order");
        var b = SmtTypeMapping.SortFor(_ctx, "Invoice");
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void SortFor_String_UsesARoundTrippableOpaqueName()
    {
        using var source = new Context();
        using var solver = source.MkSolver();
        var value = source.MkConst("value", SmtTypeMapping.SortFor(source, "String"));
        solver.Assert(source.MkEq(value, value));

        using var destination = new Context();
        using var parsed = destination.MkSolver();
        parsed.FromString(solver.ToString());

        Assert.Equal(Status.SATISFIABLE, parsed.Check());
    }

    [Fact]
    public void Zero_OnIntSort_IsIntZero()
    {
        var z = SmtTypeMapping.Zero(_ctx, _ctx.IntSort);
        Assert.Equal(_ctx.MkInt(0), z);
    }

    [Fact]
    public void Zero_OnRealSort_IsRealZero()
    {
        var z = SmtTypeMapping.Zero(_ctx, _ctx.RealSort);
        Assert.Equal(_ctx.MkReal(0), z);
    }

    [Fact]
    public void Zero_OnBoolSort_IsFalse()
    {
        var z = SmtTypeMapping.Zero(_ctx, _ctx.BoolSort);
        Assert.Equal(_ctx.MkFalse(), z);
    }

    [Fact]
    public void Zero_OnUninterpretedSort_Throws()
    {
        var sort = _ctx.MkUninterpretedSort("OrderUninterp");
        Assert.Throws<InvalidOperationException>(() => SmtTypeMapping.Zero(_ctx, sort));
    }

    public sealed class ContextFixture : IDisposable
    {
        public Context Ctx { get; } = new Context();
        public void Dispose() => Ctx.Dispose();
    }
}
