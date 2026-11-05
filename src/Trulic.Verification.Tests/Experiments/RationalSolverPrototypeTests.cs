using Microsoft.Z3;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Verification.Tests.Experiments;

// These queries test a proposed encoding directly, not Trulic's VC generation or landing gate.
public class RationalSolverPrototypeTests
{
    private static Solver SolverFor(Context context)
    {
        var solver = context.MkSolver();
        using var parameters = context.MkParams();
        parameters.Add("timeout", 5000u);
        solver.Parameters = parameters;
        return solver;
    }

    private static bool TryReadRational(Expr value, out PrototypeRational rational)
    {
        if (value is RatNum number)
        {
            rational = new(number.Numerator.BigInteger, number.Denominator.BigInteger);
            return true;
        }
        rational = default;
        return false;
    }

    [Fact]
    public void VariableDivisor_ConservesTheUnroundedAmountAndNonnegativity()
    {
        using var context = new Context();
        using var solver = SolverFor(context);
        var amount = context.MkRealConst("amount");
        var count = context.MkRealConst("count");
        var share = context.MkDiv(amount, count);
        solver.Assert(context.MkGe(amount, context.MkReal(0)), context.MkGt(count, context.MkReal(0)));
        solver.Assert(context.MkOr(
            context.MkNot(context.MkEq(context.MkMul(share, count), amount)),
            context.MkLt(share, context.MkReal(0))));
        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
    }

    [Fact]
    public void NonnegativeLanding_HasAProvenAndAGenuinelyFailingCase()
    {
        using var context = new Context();
        using var solver = SolverFor(context);
        var amount = context.MkRealConst("amount");
        var rate = context.MkRealConst("rate");
        solver.Assert(context.MkGe(amount, context.MkReal(0)), context.MkGe(rate, context.MkReal(0)));
        solver.Push();
        solver.Assert(context.MkLt(context.MkMul(amount, rate), context.MkReal(0)));
        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
        solver.Pop();
        solver.Assert(context.MkLt(context.MkSub(context.MkMul(amount, rate), context.MkReal(1)), context.MkReal(0)));
        Assert.Equal(Status.SATISFIABLE, solver.Check());
        using var model = solver.Model;
        Assert.True(TryReadRational(model.Evaluate(amount, true), out var a));
        Assert.True(TryReadRational(model.Evaluate(rate, true), out var r));
        Assert.True(a >= default(PrototypeRational));
        Assert.True(r >= default(PrototypeRational));
        Assert.True(a * r - new PrototypeRational(1) < default(PrototypeRational));
    }

    [Fact]
    public void RealWitnesses_DistinguishRationalReachabilityFromRealOnlyModels()
    {
        using var context = new Context();
        using var solver = SolverFor(context);
        var value = context.MkRealConst("value");
        solver.Assert(context.MkEq(context.MkMul(context.MkReal(3), value), context.MkReal(1)));
        Assert.Equal(Status.SATISFIABLE, solver.Check());
        using (var model = solver.Model)
        {
            Assert.True(TryReadRational(model.Evaluate(value, true), out var rational));
            Assert.Equal(new PrototypeRational(1, 3), rational);
            Assert.Equal(new PrototypeRational(1), rational * new PrototypeRational(3));
        }
        solver.Reset();
        solver.Assert(context.MkEq(context.MkMul(value, value), context.MkReal(2)));
        Assert.Equal(Status.SATISFIABLE, solver.Check());
        using var irrationalModel = solver.Model;
        var irrational = irrationalModel.Evaluate(value, true);
        Assert.IsType<AlgebraicNum>(irrational);
        Assert.False(TryReadRational(irrational, out _));
    }

    [Fact]
    public void ArithmeticVariant_HasAnExactWitnessThatReplays()
    {
        using var context = new Context();
        using var solver = SolverFor(context);
        var input = context.MkRealConst("input");
        solver.Assert(context.MkEq(context.MkMul(input, context.MkReal(3)), context.MkReal(1)));
        solver.Assert(context.MkNot(context.MkEq(
            context.MkMul(input, context.MkReal(3)), context.MkAdd(input, context.MkReal(3)))));
        Assert.Equal(Status.SATISFIABLE, solver.Check());
        using var model = solver.Model;
        Assert.True(TryReadRational(model.Evaluate(input, true), out var witness));
        Assert.Equal(new PrototypeRational(1, 3), witness);
        Assert.Equal(new PrototypeRational(1), witness * new PrototypeRational(3));
        Assert.Equal(new PrototypeRational(10, 3), witness + new PrototypeRational(3));
    }

    [Fact]
    public void EquivalentRewrite_HasNoRealCounterexampleWithinTheMathematicalDomain()
    {
        using var context = new Context();
        using var solver = SolverFor(context);
        var input = context.MkRealConst("input");
        solver.Assert(context.MkNot(context.MkEq(context.MkDiv(input, context.MkReal(3)),
            context.MkMul(input, context.MkReal(1, 3)))));
        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
    }

    [Fact]
    public void DivisionGuard_IsRequiredIndependentlyOfRealArithmetic()
    {
        using var context = new Context();
        using var solver = SolverFor(context);
        var input = context.MkRealConst("input");
        solver.Assert(context.MkNot(context.MkEq(input, context.MkReal(0))),
            context.MkNot(context.MkEq(context.MkDiv(input, input), context.MkReal(1))));
        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
        Assert.Throws<DivideByZeroException>(() => default(PrototypeRational) / default(PrototypeRational));
    }

    [Fact]
    public void RoundingModeVariant_IsKilledAtASignedMidpoint()
    {
        foreach (var sign in new[] { -1, 1 })
        {
            var input = new PrototypeRational(sign, 200);
            Assert.Equal(default, input.Round(new(1, 100), TrulicRounding.HalfEven));
            Assert.Equal(new PrototypeRational(sign, 100), input.Round(new(1, 100), TrulicRounding.HalfUp));
        }
    }
}
