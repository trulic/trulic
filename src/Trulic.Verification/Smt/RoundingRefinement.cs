using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Reads a model over rounded values (R2.11, #751). Z3 knows only what
/// <see cref="SmtExprEncoder.Rounding"/> states about a rounding, so a model
/// can give a rounded value the host would not compute. Each such model is
/// checked against the host's rounding: where it disagrees on a value the
/// host holds, the true rounding of that value is added as a fact and Z3 asks
/// again; where it leans on a value the host cannot hold (more than 28 places
/// or 96 bits), the answer is not the host's, and the caller refuses it.
/// <para>
/// Every <c>Decimal</c> a rounded value is computed from (an input, a field, a
/// call's result) is one the host holds. Z3 reads them as reals, so a model
/// can pick one the host cannot hold; such a value is excluded, first by its
/// scale (<c>x × 10²⁸</c> is whole) and then, if the model still needs it, by
/// <see cref="SmtExprEncoder.HeldExactly"/>, and Z3 asks again. Stating these
/// facts only for a model that needs them keeps the integer reasoning out of
/// every query that never reaches one.
/// </para>
/// </summary>
internal static class RoundingRefinement
{
    /// <summary>How many times a model is corrected before the answer is
    /// refused.</summary>
    private const int MaxRounds = 8;

    private static readonly BigInteger Mantissa = BigInteger.Pow(2, 96) - 1;

    /// <summary>The outcome of a check over rounded values. <see cref="Leans"/>
    /// is true when a satisfying model depends on a value the host rounds in
    /// a way this check cannot follow, so it is no counterexample.</summary>
    internal readonly record struct Answer(Status Status, bool Leans);

    /// <summary>Check <paramref name="solver"/>, correcting each model that
    /// disagrees with the host's rounding.
    /// <para>
    /// A model can lean on a result the host cannot hold (<c>1000000 +
    /// 0.0000000000000000000000000001</c>) where another model would not
    /// (<c>1000000 + 1000000</c>). Before refusing, the check steers: it asks
    /// for a model whose result the host holds, in a scope it drops before it
    /// answers. A steered model the host agrees with is a counterexample; a
    /// steered query with no model leaves the first answer, which leans.
    /// </para></summary>
    public static Answer Check(
        Context ctx, BoundedSolver solver, SmtExprEncoder encoder, IReadOnlyList<Expr> evaluations)
    {
        var roundings = encoder.Roundings.ToList();
        var leaves = Leaves(roundings);
        var asked = evaluations
            .Concat(roundings.SelectMany(r => new Expr[] { r.Exact, r.Rounded }))
            .Concat(leaves)
            .ToArray();
        var first = solver.Check(asked);
        if (first != Status.SATISFIABLE || roundings.Count == 0 || Agrees(solver.Model, leaves, roundings))
            return new Answer(first, false);
        // A model over inputs of two places is read against the host without
        // the integer reasoning a 28-place input needs, and reads well in a
        // counterexample. Only a model found there answers; without one, the
        // check goes on over every value the host holds.
        if (leaves.Count > 0)
        {
            solver.Push();
            foreach (var leaf in leaves)
                solver.Assert(ctx.MkIsInteger((RealExpr)ctx.MkMul(leaf, ctx.MkReal(100))));
            var few = Refine(ctx, solver, encoder, asked, leaves, roundings);
            solver.Pop();
            if (few is { Status: Status.SATISFIABLE, Leans: false })
                return few;
        }
        return Refine(ctx, solver, encoder, asked, leaves, roundings);
    }

    /// <summary>Whether the host computes every rounded value the model gives,
    /// from inputs it holds.</summary>
    private static bool Agrees(
        RemoteModel model, List<ArithExpr> leaves, List<SmtExprEncoder.Rounding> roundings)
    {
        foreach (var leaf in leaves)
            if (Z3Values.Rational(model.Eval(leaf)) is not { } value || !HeldExactly(value))
                return false;
        foreach (var rounding in roundings)
        {
            if (Z3Values.Rational(model.Eval(rounding.Exact)) is not { } exact
                || Z3Values.Rational(model.Eval(rounding.Rounded)) is not { } rounded
                || Expected(exact, rounding) is not { } expected
                || expected != rounded)
                return false;
        }
        return true;
    }

    private static Answer Refine(
        Context ctx, BoundedSolver solver, SmtExprEncoder encoder, Expr[] asked,
        List<ArithExpr> leaves, List<SmtExprEncoder.Rounding> roundings)
    {
        var scaled = new HashSet<uint>();
        var held = new HashSet<uint>();
        var kept = new HashSet<uint>();
        var steeredTo = new HashSet<uint>();
        var steered = false;
        for (var round = 0; round < MaxRounds; round++)
        {
            var status = solver.Check(asked);
            if (steered && status != Status.SATISFIABLE)
                return Done(new Answer(Status.SATISFIABLE, true));
            // A query the corrections made undecidable answers as the model
            // before them did: one that leans on a value the host rounds.
            if (status == Status.UNKNOWN && round > 0)
                return Done(new Answer(Status.SATISFIABLE, true));
            if (status != Status.SATISFIABLE || roundings.Count == 0)
                return Done(new Answer(status, false));
            var model = solver.Model;
            var corrected = false;
            foreach (var leaf in leaves)
            {
                if (Z3Values.Rational(model.Eval(leaf)) is { } value && HeldExactly(value))
                    continue;
                if (scaled.Add(leaf.Id))
                    solver.Assert(ctx.MkIsInteger((RealExpr)ctx.MkMul(leaf, ctx.MkReal(Ten28))));
                else if (held.Add(leaf.Id))
                    solver.Assert(encoder.HeldExactly(leaf));
                else
                    return Done(new Answer(status, true));
                corrected = true;
            }
            if (corrected)
                continue;
            foreach (var rounding in roundings)
            {
                if (Z3Values.Rational(model.Eval(rounding.Exact)) is not { } exact
                    || Z3Values.Rational(model.Eval(rounding.Rounded)) is not { } rounded)
                    return Done(new Answer(status, true));
                if (Expected(exact, rounding) is not { } expected)
                {
                    // The model leans on a result the host cannot hold: steer
                    // to one it holds, once per rounding.
                    if (!steeredTo.Add(rounding.Rounded.Id))
                        return Done(new Answer(status, true));
                    if (!steered)
                    {
                        solver.Push();
                        steered = true;
                    }
                    solver.Assert(encoder.HeldExactly(rounding.Exact));
                    corrected = true;
                    continue;
                }
                if (expected == rounded)
                    continue;
                if (rounding.Places is null && kept.Add(rounding.Rounded.Id))
                {
                    // The host keeps every value it holds: HeldExactly(t) ⇒ rnd(t) = t.
                    solver.Assert(ctx.MkImplies(
                        encoder.HeldExactly(rounding.Exact), ctx.MkEq(rounding.Rounded, rounding.Exact)));
                }
                else
                {
                    solver.Assert(ctx.MkImplies(
                        ctx.MkEq(rounding.Exact, Numeral(ctx, exact)),
                        ctx.MkEq(rounding.Rounded, Numeral(ctx, expected))));
                }
                corrected = true;
            }
            if (!corrected)
                return Done(new Answer(status, false));
        }
        return Done(new Answer(Status.SATISFIABLE, true));

        // The steering scope is dropped before the answer; the model read
        // last stays readable, because the solver keeps its last response.
        Answer Done(Answer answer)
        {
            if (steered)
                solver.Pop();
            return answer;
        }
    }

    private static readonly string Ten28 = BigInteger.Pow(10, 28).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The <c>Decimal</c> values the rounded values are computed
    /// from: each real term under an exact result that is not arithmetic, a
    /// constant or another rounding.</summary>
    private static List<ArithExpr> Leaves(IReadOnlyList<SmtExprEncoder.Rounding> roundings)
    {
        var rounded = new HashSet<uint>(roundings.Select(r => r.Rounded.Id));
        var seen = new HashSet<uint>();
        var leaves = new List<ArithExpr>();
        foreach (var rounding in roundings)
            Walk(rounding.Exact);
        return leaves;

        void Walk(Expr e)
        {
            if (!seen.Add(e.Id) || e.IsNumeral || rounded.Contains(e.Id) || e.IsIntToReal)
                return;
            if (e.IsAdd || e.IsSub || e.IsMul || e.IsDiv || e.IsUMinus || e.IsITE)
            {
                foreach (var arg in e.Args)
                    if (arg is ArithExpr { IsReal: true })
                        Walk(arg);
                return;
            }
            if (e is ArithExpr { IsReal: true } leaf)
                leaves.Add(leaf);
        }
    }

    /// <summary>The value the host computes from <paramref name="exact"/>, or
    /// null where this check cannot say: the host's own rounding of a value
    /// it cannot hold.</summary>
    private static (BigInteger Num, BigInteger Den)? Expected(
        (BigInteger Num, BigInteger Den) exact, SmtExprEncoder.Rounding rounding)
    {
        if (rounding.Places is not { } places)
            return HeldExactly(exact) ? exact : null;
        // A `rounded … to N` rounds a value the host holds.
        if (!HeldExactly(exact))
            return null;
        return RoundTo(exact, places, rounding.Mode ?? "HalfUp");
    }

    /// <summary>Whether the numeral <paramref name="z3"/> is a value the
    /// rounding keeps: one the host holds, with at most
    /// <paramref name="places"/> places for a <c>rounded … to N</c>.</summary>
    public static bool Keeps(string z3, int? places) =>
        Z3Values.Rational(z3) is { } value
        && HeldExactly(value)
        && (places is not { } n || Scale(value) <= n);

    /// <summary>Whether a host <c>Decimal</c> holds the rational exactly: a
    /// denominator of 2s and 5s needing at most 28 places, and a mantissa of
    /// at most 96 bits.</summary>
    public static bool HeldExactly((BigInteger Num, BigInteger Den) value)
    {
        var scale = Scale(value);
        if (scale is < 0 or > 28)
            return false;
        var mantissa = BigInteger.Abs(value.Num) * BigInteger.Pow(10, scale) / value.Den;
        return mantissa <= Mantissa;
    }

    /// <summary>The decimal places a rational needs, or -1 for one no number
    /// of places writes.</summary>
    private static int Scale((BigInteger Num, BigInteger Den) value)
    {
        var rest = BigInteger.Abs(value.Den);
        var twos = 0;
        var fives = 0;
        while (!rest.IsZero && rest % 2 == 0) { rest /= 2; twos++; }
        while (!rest.IsZero && rest % 5 == 0) { rest /= 5; fives++; }
        return rest.IsOne ? Math.Max(twos, fives) : -1;
    }

    /// <summary>The rational rounded to <paramref name="places"/> places in a
    /// Trulic rounding mode (<c>Trulic.Runtime.TrulicMath.Round</c>).</summary>
    internal static (BigInteger, BigInteger)? RoundTo((BigInteger Num, BigInteger Den) value, int places, string mode)
    {
        var scale = BigInteger.Pow(10, places);
        var num = value.Num * scale;
        var den = value.Den;
        var floor = BigInteger.Divide(num, den);
        if (num.Sign < 0 && floor * den != num)
            floor -= 1;
        var remainder = num - floor * den;
        if (remainder.IsZero)
            return Normalize(floor, scale);
        var ceiling = floor + 1;
        var twice = remainder * 2;
        var nearest = twice.CompareTo(den);
        var negative = value.Num.Sign < 0;
        var towardZero = negative ? ceiling : floor;
        var awayFromZero = negative ? floor : ceiling;
        BigInteger chosen;
        switch (mode)
        {
            case "Floor": chosen = floor; break;
            case "Ceiling": chosen = ceiling; break;
            case "Truncate": chosen = towardZero; break;
            case "Away": chosen = awayFromZero; break;
            case "HalfUp":
                chosen = nearest == 0 ? awayFromZero : nearest < 0 ? floor : ceiling;
                break;
            case "HalfDown":
                chosen = nearest == 0 ? towardZero : nearest < 0 ? floor : ceiling;
                break;
            case "HalfEven":
                chosen = nearest == 0 ? (floor.IsEven ? floor : ceiling) : nearest < 0 ? floor : ceiling;
                break;
            default:
                return null;
        }
        return Normalize(chosen, scale);
    }

    private static (BigInteger, BigInteger) Normalize(BigInteger num, BigInteger den)
    {
        var gcd = BigInteger.GreatestCommonDivisor(num, den);
        return gcd.IsZero || gcd.IsOne ? (num, den) : (num / gcd, den / gcd);
    }

    private static ArithExpr Numeral(Context ctx, (BigInteger Num, BigInteger Den) value) =>
        value.Den.IsOne
            ? ctx.MkReal(value.Num.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : (ArithExpr)ctx.MkDiv(
                ctx.MkReal(value.Num.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ctx.MkReal(value.Den.ToString(System.Globalization.CultureInfo.InvariantCulture)));
}
