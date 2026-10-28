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

/// <summary>
/// The bound the Z3 tier assumes for the host's rounding of a <c>Decimal</c>
/// result (#751, R2.11): <c>|rnd(t) − t| ≤ max(|t|·10^-28, 10^-28)</c>, where
/// <c>t</c> is the exact result and <c>rnd(t)</c> what <c>System.Decimal</c>
/// returns. The argument: a result that needs fewer digits is exact; one
/// rounded at scale 28 moves by at most half of <c>10^-28</c>; one rounded
/// to fit the 96-bit mantissa keeps a mantissa of at least about
/// <c>7.9·10^27</c>, so half a unit in its last place is at most about
/// <c>6.3·10^-29·|t|</c>. This test does not trust the argument: it runs the
/// host's <c>+ - * /</c> on operands chosen to round, and compares each
/// result with the exact rational one. The encoder also keeps the older
/// bound of one whole unit, which is the tighter of the two past
/// <c>10^28</c>; the test checks it too.
/// </summary>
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
    public void TheHostsDecimalArithmetic_StaysWithinTheBoundTheZ3TierAssumes()
    {
        var random = new Sample(751);
        var operands = new List<decimal>(HardOperands(random));
        var one = new Q(1, 1);
        var checkedCount = 0;
        var rounded = 0;
        var violations = new List<string>();
        foreach (var a in operands)
        {
            foreach (var b in operands)
            {
                foreach (var op in "+-*/")
                {
                    if (op == '/' && b == 0m)
                        continue;
                    decimal host;
                    try
                    {
                        host = op switch
                        {
                            '+' => a + b,
                            '-' => a - b,
                            '*' => a * b,
                            _ => a / b,
                        };
                    }
                    catch (OverflowException)
                    {
                        continue; // past the range the host throws: no result to bound
                    }
                    var (qa, qb) = (Q.Of(a), Q.Of(b));
                    var exact = op switch
                    {
                        '+' => qa + qb,
                        '-' => qa - qb,
                        '*' => qa * qb,
                        _ => qa / qb,
                    };
                    var error = (Q.Of(host) - exact).Abs();
                    var magnitude = exact.Abs();
                    var scaled = Q.AtMost(magnitude, one) ? one : magnitude;
                    // |rnd(t) − t| · 10^28 ≤ max(|t|, 1)
                    var bound = new Q(scaled.Num, scaled.Den * Scale28);
                    checkedCount++;
                    if (error.Num != 0)
                        rounded++;
                    if ((!Q.AtMost(error, bound) || !Q.AtMost(error, one)) && violations.Count < 10)
                        violations.Add($"{a} {op} {b} = {host}");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join("; ", violations));
        // The sample is not vacuous: most of it rounds.
        Assert.True(checkedCount > 500_000, $"checked {checkedCount}");
        Assert.True(rounded > checkedCount / 4, $"{rounded} of {checkedCount} rounded");
    }

    /// <summary>
    /// The claim the tight bound proves. Each product is at most one in size,
    /// so the host moves it by at most <c>10^-28</c>, and the gap stays far
    /// below <c>0.01</c>. With a step of one whole unit, Z3 could not see
    /// that: each product could move by up to one, and the gap could be large.
    /// </summary>
    [Fact]
    public void TheRelativeBound_ProvesASmallGapBetweenTwoRoundedProducts()
    {
        var module = TrulicParser.Parse(@"
module T

pure Gap(x: Decimal): Decimal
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
