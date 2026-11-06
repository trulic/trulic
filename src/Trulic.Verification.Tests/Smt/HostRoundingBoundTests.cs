using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>Production Rational arithmetic agrees with independent fraction arithmetic over supplied Decimal values.</summary>
public class HostRoundingBoundTests
{
    private static readonly BigInteger Scale28 = BigInteger.Pow(10, 28);

    /// <summary>An exact rational, num/den with den &gt; 0.</summary>
    private readonly record struct Q(BigInteger Num, BigInteger Den)
    {
        public static Q Of(decimal value)
        {
            var bits = decimal.GetBits(value);
            var mantissa = new BigInteger((uint)bits[0])
                | (new BigInteger((uint)bits[1]) << 32)
                | (new BigInteger((uint)bits[2]) << 64);
            var scale = (bits[3] >> 16) & 0xFF;
            if (bits[3] < 0) mantissa = -mantissa;
            return new Q(mantissa, BigInteger.Pow(10, scale));
        }

        public static Q operator +(Q a, Q b) => new(a.Num * b.Den + b.Num * a.Den, a.Den * b.Den);
        public static Q operator -(Q a, Q b) => new(a.Num * b.Den - b.Num * a.Den, a.Den * b.Den);
        public static Q operator *(Q a, Q b) => new(a.Num * b.Num, a.Den * b.Den);
        public static Q operator /(Q a, Q b) =>
            b.Num.Sign < 0 ? new(-a.Num * b.Den, a.Den * -b.Num) : new(a.Num * b.Den, a.Den * b.Num);

        public Q Abs() => new(BigInteger.Abs(Num), Den);

        /// <summary>a ≤ b.</summary>
        public static bool AtMost(Q a, Q b) => a.Num * b.Den <= b.Num * a.Den;
    }

    /// <summary>
    /// A seeded xorshift source, so the sample is the same on every run and
    /// on every runtime.
    /// </summary>
    private sealed class Sample(ulong seed)
    {
        private ulong _state = seed;

        public int Next()
        {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            return (int)(_state >> 33);
        }

        public int Next(int below) => Next() % below;
    }

    private static IEnumerable<decimal> HardOperands(Sample random)
    {
        // Fixed hard cases: the extremes of the mantissa and the scale.
        yield return decimal.MaxValue;
        yield return decimal.MinValue;
        yield return 0.0000000000000000000000000001m;
        yield return 0.6666666666666666666666666667m;
        yield return 0.3333333333333333333333333333m;
        yield return 7.9228162514264337593543950335m;
        yield return 1.0000000000000000000000000001m;
        yield return 9999999999999999999999999999m;
        yield return 0.5m;
        yield return 3m;
        yield return 7m;
        for (var i = 0; i < 400; i++)
        {
            // A full or a short mantissa, at any scale, either sign.
            var full = random.Next(3) != 0;
            var lo = random.Next() ^ (random.Next() << 1);
            var mid = full ? random.Next() ^ (random.Next() << 1) : random.Next(1000);
            var hi = full ? random.Next() ^ (random.Next() << 1) : 0;
            var scale = (byte)random.Next(29);
            yield return new decimal(lo, mid, hi, random.Next(2) == 0, scale);
        }
    }

    [Fact]
    public void ExactRuntimeArithmetic_AgreesAcrossTheWholeOperandCross()
    {
        var operands = new List<decimal>(HardOperands(new Sample(751)));
        var count = 0;
        foreach (var a in operands)
        foreach (var b in operands)
        foreach (var op in "+-*/")
        {
            if (op == '/' && b == 0m) continue;
            var (qa, qb) = (Q.Of(a), Q.Of(b));
            var exact = op switch { '+' => qa + qb, '-' => qa - qb, '*' => qa * qb, _ => qa / qb };
            var (ra, rb) = (Trulic.Runtime.Rational.FromDecimal(a), Trulic.Runtime.Rational.FromDecimal(b));
            var actual = op switch { '+' => ra + rb, '-' => ra - rb, '*' => ra * rb, _ => ra / rb };
            Assert.Equal(exact.Num * actual.Denominator, actual.Numerator * exact.Den);
            count++;
        }
        Assert.Equal(operands.Count * operands.Count * 4 - operands.Count * operands.Count(v => v == 0m), count);
        Assert.True(count > 500000);
    }

    [Fact]
    public void ExactArithmetic_ProvesASmallGapBetweenProducts()
    {
        var module = TrulicParser.Parse(@"
module T

pure Gap(x: Decimal): Rational
  verify ""the gap between the two products stays small"" forall (x) where x >= 0.0 && x <= 1.0 {
    (x) <= 0.01
  }
{
  return x * 0.5000000000000000000000000001 - x * 0.5;
}
");
        // A claim is only worth discharging over a program a build admits; the
        // missing happy-path row is the one error the fixture may carry.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var result = ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, result.Outcome);
    }
}
