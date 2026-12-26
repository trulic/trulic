using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Z3;
using Trulic.Verification.Smt.Ir;
using BoolExpr = Trulic.Verification.Smt.Ir.BoolExpr;
using Expr = Trulic.Verification.Smt.Ir.Expr;
using FuncDecl = Trulic.Verification.Smt.Ir.FuncDecl;
using IntNum = Trulic.Verification.Smt.Ir.IntNum;
using RatNum = Trulic.Verification.Smt.Ir.RatNum;
using Sort = Trulic.Verification.Smt.Ir.Sort;
using UninterpretedSort = Trulic.Verification.Smt.Ir.UninterpretedSort;

namespace Trulic.Verification.Smt.Internal;

internal static class InternalSolverStats
{
    private static long _internalSat;
    private static long _internalUnsat;
    private static long _fallbackByFeature;
    private static long _fallbackByBudget;
    private static long _fallbackByOther;
    private static long _crossCheckAgreed;
    private static long _crossCheckInconclusive;
    private static long _crossCheckDisagreed;

    public static long InternalSat => Volatile.Read(ref _internalSat);
    public static long InternalUnsat => Volatile.Read(ref _internalUnsat);
    public static long FallbackByFeature => Volatile.Read(ref _fallbackByFeature);
    public static long FallbackByBudget => Volatile.Read(ref _fallbackByBudget);
    public static long FallbackByOther => Volatile.Read(ref _fallbackByOther);
    public static long CrossCheckAgreed => Volatile.Read(ref _crossCheckAgreed);
    public static long CrossCheckInconclusive => Volatile.Read(ref _crossCheckInconclusive);
    public static long CrossCheckDisagreed => Volatile.Read(ref _crossCheckDisagreed);

    public static void Reset()
    {
        Volatile.Write(ref _internalSat, 0);
        Volatile.Write(ref _internalUnsat, 0);
        Volatile.Write(ref _fallbackByFeature, 0);
        Volatile.Write(ref _fallbackByBudget, 0);
        Volatile.Write(ref _fallbackByOther, 0);
        Volatile.Write(ref _crossCheckAgreed, 0);
        Volatile.Write(ref _crossCheckInconclusive, 0);
        Volatile.Write(ref _crossCheckDisagreed, 0);
    }

    internal static void RecordSat() => Interlocked.Increment(ref _internalSat);
    internal static void RecordUnsat() => Interlocked.Increment(ref _internalUnsat);
    internal static void RecordFallbackFeature() => Interlocked.Increment(ref _fallbackByFeature);
    internal static void RecordFallbackBudget() => Interlocked.Increment(ref _fallbackByBudget);
    internal static void RecordFallbackOther() => Interlocked.Increment(ref _fallbackByOther);
    internal static void RecordCrossCheckAgreed() => Interlocked.Increment(ref _crossCheckAgreed);
    internal static void RecordCrossCheckInconclusive() => Interlocked.Increment(ref _crossCheckInconclusive);
    internal static void RecordCrossCheckDisagreed() => Interlocked.Increment(ref _crossCheckDisagreed);
}

/// <summary>
/// Fast, pure-C# internal solver for Trulic's "easy" SMT fragments:
/// QF_BOOL, QF_LIA, QF_LRA, mixed Int/Real, ITEs, Trulic's native <c>HeldExactly</c> Decimal
/// domain, ground UF Ackermannization, and uninterpreted-sort equalities/distincts.
///
/// Decision path cost: a single O(1) bitwise check on <see cref="TermFeatures"/>.
/// Soundness: every SAT model is self-validated against the original assertions; any unsupported
/// construct, negated <c>HeldExactly</c>, or budget limit returns <c>null</c> for seamless Z3 fallback.
/// </summary>
internal static class InternalSmtSolver
{
    internal const TermFeatures UnsupportedFeatures =
        TermFeatures.HasNonLinear
        | TermFeatures.HasDivModFloor
        | TermFeatures.HasSeq
        | TermFeatures.HasIsInt
        | TermFeatures.HasQuantifier;

    private const int MaxDecisions = 512;
    private const int MaxConflicts = 256;
    private const int MaxAckermannTuplesPerFunc = 6;
    private const int MaxClauses = 4096;

    private static readonly Dictionary<string, string> EmptyEvalDict = new(0, StringComparer.Ordinal);
    private static readonly SmtWorkerResponse SharedUnsatResponse = new(
        Status.UNSATISFIABLE,
        null,
        EmptyEvalDict,
        Array.Empty<SmtModelBinding>(),
        Array.Empty<string>(),
        Array.Empty<string>());

    /// <summary>
    /// Attempts to solve the assertion set internally in pure C#.
    /// Returns a complete <see cref="SmtWorkerResponse"/> on <see cref="Status.SATISFIABLE"/> or
    /// <see cref="Status.UNSATISFIABLE"/>, or <c>null</c> to fall back to Z3.
    /// </summary>
    public static SmtWorkerResponse? TrySolve(
        IReadOnlyList<BoolExpr> assertions,
        IReadOnlyList<Expr> evaluations,
        bool needBindings,
        CancellationToken cancellationToken)
    {
        // O(1) feature gate: single bitwise OR across top-level assertions.
        var features = TermFeatures.None;
        for (var i = 0; i < assertions.Count; i++)
            features |= assertions[i].Features;

        if ((features & UnsupportedFeatures) != 0)
        {
            InternalSolverStats.RecordFallbackFeature();
            return null;
        }

        var runner = new SolveSession(assertions, evaluations, needBindings, features, cancellationToken);
        return runner.Run();
    }

    [InlineArray(4)]
    private struct Term4
    {
        private (int Var, BigRational Coeff) _element0;
    }

    /// <summary>
    /// Stack-friendly accumulator for linear combinations; stays allocation-free for up to 4 variables
    /// (the overwhelming majority of Trulic linear atoms) and spills to a list only when needed.
    /// </summary>
    private struct SmallLinearTerms
    {
        public Term4 Inline;
        public List<(int Var, BigRational Coeff)>? Overflow;
        public int Count;

        public void Add(int varId, BigRational delta)
        {
            if (delta.IsZero) return;
            if (Overflow is not null)
            {
                for (var i = 0; i < Overflow.Count; i++)
                {
                    if (Overflow[i].Var == varId)
                    {
                        var sum = Overflow[i].Coeff + delta;
                        if (sum.IsZero)
                        {
                            Overflow.RemoveAt(i);
                            Count--;
                        }
                        else
                        {
                            Overflow[i] = (varId, sum);
                        }
                        return;
                    }
                }
                Overflow.Add((varId, delta));
                Count++;
                return;
            }

            Span<(int Var, BigRational Coeff)> span = Inline;
            for (var i = 0; i < Count; i++)
            {
                if (span[i].Var == varId)
                {
                    var sum = span[i].Coeff + delta;
                    if (sum.IsZero)
                    {
                        Count--;
                        if (i < Count) span[i] = span[Count];
                    }
                    else
                    {
                        span[i] = (varId, sum);
                    }
                    return;
                }
            }

            if (Count < 4)
            {
                span[Count++] = (varId, delta);
                return;
            }

            Overflow = new List<(int Var, BigRational Coeff)>(8)
            {
                span[0], span[1], span[2], span[3], (varId, delta),
            };
            Count = 5;
        }

        public (int Var, BigRational Coeff)[] ToArray()
        {
            if (Overflow is not null)
                return Overflow.ToArray();
            return ((ReadOnlySpan<(int Var, BigRational Coeff)>)Inline)[..Count].ToArray();
        }

        public void SortAndCanonicalize(
            ref BigRational rhsVal,
            ref ExprKind op,
            List<bool> arithIsInt,
            out bool allInt)
        {
            var span = Overflow is not null
                ? CollectionsMarshal.AsSpan(Overflow)
                : ((Span<(int Var, BigRational Coeff)>)Inline)[..Count];
            // Insertion sort (tiny spans, typically 1-4 elements).
            for (var i = 1; i < span.Length; i++)
            {
                var key = span[i];
                var j = i - 1;
                while (j >= 0 && span[j].Var > key.Var)
                {
                    span[j + 1] = span[j];
                    j--;
                }
                span[j + 1] = key;
            }

            allInt = true;
            for (var i = 0; i < span.Length; i++)
            {
                if (!arithIsInt[span[i].Var] || !span[i].Coeff.IsInteger)
                {
                    allInt = false;
                    break;
                }
            }

            // Canonicalize sign of leading coefficient to positive so identical linear sums share one slack.
            if (span[0].Coeff.Sign < 0)
            {
                for (var i = 0; i < span.Length; i++)
                    span[i] = (span[i].Var, -span[i].Coeff);
                rhsVal = -rhsVal;
                op = op switch
                {
                    ExprKind.Lt => ExprKind.Gt,
                    ExprKind.Le => ExprKind.Ge,
                    ExprKind.Gt => ExprKind.Lt,
                    _ => ExprKind.Le,
                };
            }
        }
    }

    private sealed class SolveSession
    {
        private readonly IReadOnlyList<BoolExpr> _originalAssertions;
        private readonly IReadOnlyList<Expr> _evaluations;
        private readonly bool _needBindings;
        private readonly TermFeatures _features;
        private readonly CancellationToken _cancellationToken;

        // Top-level flattened conjuncts and lazily allocated positive HeldExactly terms.
        private readonly List<Expr> _conjuncts;
        private List<Expr>? _positiveHeldExactly;

        // Scalar variable tables (lazily allocated per feature so simple queries avoid unused dictionaries):
        // Bool vars: 1-based SAT variable IDs (1.._boolVarCount).
        // Arith vars (Int, Real, and Int-encoded UninterpretedSort): 0-based indices (0.._arithVarCount-1).
        private int _boolVarCount;
        private Dictionary<uint, int>? _exprToBoolVar;
        private Dictionary<string, int>? _constNameToBoolVar;

        private int _arithVarCount;
        private List<bool>? _arithIsInt;
        private List<bool>? _arithIsDecimal;
        private Dictionary<uint, int>? _exprToArithVar;
        private Dictionary<(string Name, Sort Sort), int>? _constNameToArithVar;

        // Ackermannization map (allocated only when UFs exist).
        private Dictionary<uint, int>? _appToBoolVar;
        private Dictionary<uint, int>? _appToArithVar;
        private Dictionary<uint, List<(Expr App, Expr[] Args)>>? _ufCallsByFunc;

        // Lifted ITEs & congruence extras (allocated only when needed).
        private Dictionary<uint, int>? _iteToArithVar;
        private List<Expr>? _extraConstraints;

        // Arithmetic atoms mapped to SAT variables.
        // Positive literal +satVar => bound holds; negative literal -satVar => complementary bound holds.
        private readonly record struct LinearBound(
            int SlackVar,
            bool IsUpper,
            DeltaRational Bound,
            bool CompIsUpper,
            DeltaRational CompBound);

        private readonly record struct PendingAtom(
            int SatVar,
            (int Var, BigRational Coeff)[] Terms,
            bool IsUpper,
            DeltaRational Bound,
            bool CompIsUpper,
            DeltaRational CompBound);

        private List<PendingAtom>? _pendingAtoms;

        // Split CNF storage: unit and binary clauses live in flat lists without per-clause int[] allocations.
        private List<int>? _unitClauses;
        private List<(int A, int B)>? _binaryClauses;
        private List<int[]>? _longClauses;
        private int _clauseCount;

        // All constant declarations seen in assertions + evaluations (populated only on SAT when _needBindings is true).
        private Dictionary<string, Expr>? _allConsts;

        // Unit substitutions collected in Tier 0 (lazily allocated).
        private Dictionary<uint, bool>? _unitBools;
        private Dictionary<uint, BigRational>? _unitArith;

        private bool _bailout;
        private bool _budgetHit;
        private bool _hasUnderApproxHeldExactly;

        public SolveSession(
            IReadOnlyList<BoolExpr> assertions,
            IReadOnlyList<Expr> evaluations,
            bool needBindings,
            TermFeatures features,
            CancellationToken cancellationToken)
        {
            _originalAssertions = assertions;
            _evaluations = evaluations;
            _needBindings = needBindings;
            _features = features;
            _cancellationToken = cancellationToken;
            _conjuncts = new List<Expr>(assertions.Count);
        }

        public SmtWorkerResponse? Run()
        {
            // Step 1: Flatten top-level conjunctions and extract positive HeldExactly terms.
            for (var i = 0; i < _originalAssertions.Count; i++)
            {
                if (!FlattenTopLevel(_originalAssertions[i], positive: true))
                    return UnsatResponse();
            }

            // Step 2: Tier-0 Unit Substitution + Sound Conjunct Pruning.
            // Eliminates pinned decision-table arms immediately before any encoding or search.
            var tier0 = TryUnitSubstitutionAndPrune();
            if (tier0 is not null)
                return tier0;

            // Step 3: Tier-0.5 Direct Pure-Linear Conjunction Fast Path.
            // Bypasses CNF encoding and DPLL(T) whenever all remaining conjuncts are linear comparisons/equalities.
            var pureLinear = TryPureLinearConjunctionFastPath();
            if (pureLinear is not null)
                return pureLinear;
            if (_bailout) return Fallback();

            // Step 4: Collect constants & UF applications across remaining conjuncts (+ HeldExactly terms).
            CollectSymbolsAndUfs();
            if (_bailout) return Fallback();
            var primaryBoolVarCount = _boolVarCount;

            // Step 5: Emit Ackermann congruence constraints for any UF called with >1 distinct argument tuple.
            if (_ufCallsByFunc is not null)
            {
                EmitCongruenceConstraints();
                if (_bailout) return Fallback();
            }

            // Step 6: Encode all conjuncts + congruence constraints into Tseitin CNF + linear atoms.
            for (var i = 0; i < _conjuncts.Count; i++)
            {
                var lit = EncodeBool(_conjuncts[i]);
                if (_bailout) return Fallback();
                if (lit == FalseLit) return _hasUnderApproxHeldExactly ? FallbackFeature() : UnsatResponse();
                if (lit != TrueLit) AddClause1(lit);
            }
            if (_extraConstraints is not null)
            {
                for (var i = 0; i < _extraConstraints.Count; i++)
                {
                    var lit = EncodeBool(_extraConstraints[i]);
                    if (_bailout) return Fallback();
                    if (lit == FalseLit) return _hasUnderApproxHeldExactly ? FallbackFeature() : UnsatResponse();
                    if (lit != TrueLit) AddClause1(lit);
                }
            }
            if (_clauseCount > MaxClauses)
            {
                _budgetHit = true;
                return Fallback();
            }

            // Mark variables whose HeldExactly must hold (direct Const or Ackermannized App).
            if (_positiveHeldExactly is not null && _arithIsDecimal is not null)
            {
                for (var i = 0; i < _positiveHeldExactly.Count; i++)
                {
                    if (TryGetArithVarId(_positiveHeldExactly[i], out var vid))
                        _arithIsDecimal[vid] = true;
                }
            }

            // Step 7: Build LinearSimplex + compact satVar->bound index table (only if there are arithmetic atoms).
            LinearSimplex? simplex = null;
            LinearBound[]? bounds = null;
            int[]? varToBoundIdx = null;
            if (_pendingAtoms is { Count: > 0 })
            {
                simplex = new LinearSimplex(_arithVarCount, _arithIsInt!.ToArray(), _arithIsDecimal!.ToArray());
                bounds = new LinearBound[_pendingAtoms.Count];
                varToBoundIdx = new int[_boolVarCount + 1];
                Array.Fill(varToBoundIdx, -1);
                for (var i = 0; i < _pendingAtoms.Count; i++)
                {
                    var atom = _pendingAtoms[i];
                    var varId = simplex.RegisterLinearExpr(atom.Terms, out var scale);
                    if (scale.IsOne)
                    {
                        bounds[i] = new LinearBound(
                            varId, atom.IsUpper, atom.Bound, atom.CompIsUpper, atom.CompBound);
                    }
                    else
                    {
                        var (isUpper, bound) = ScaleBound(atom.IsUpper, atom.Bound, scale);
                        var (cIsUpper, cBound) = ScaleBound(atom.CompIsUpper, atom.CompBound, scale);
                        bounds[i] = new LinearBound(varId, isUpper, bound, cIsUpper, cBound);
                    }
                    varToBoundIdx[atom.SatVar] = i;
                }
            }

            // Step 8: Run DPLL(T) search!
            var dpll = new DpllEngine(
                _boolVarCount,
                primaryBoolVarCount,
                _unitClauses,
                _binaryClauses,
                _longClauses,
                simplex,
                bounds,
                varToBoundIdx,
                _cancellationToken);
            var (status, boolModel, arithModel, hitBudget) = dpll.Solve(MaxDecisions, MaxConflicts);
            if (status == Status.UNSATISFIABLE)
                return _hasUnderApproxHeldExactly ? FallbackFeature() : UnsatResponse();
            if (status != Status.SATISFIABLE)
            {
                if (hitBudget) _budgetHit = true;
                return Fallback();
            }

            // Step 9: Build & self-verify the concrete model against EVERY original assertion!
            return BuildVerifiedSatResponse(boolModel!, arithModel);
        }

        private const int TrueLit = int.MaxValue;
        private const int FalseLit = -int.MaxValue;

        private static int Neg(int lit) => -lit;

        private static (bool IsUpper, DeltaRational Bound) ScaleBound(bool isUpper, DeltaRational bound, BigRational scale)
        {
            var inv = BigRational.One / scale;
            if (scale.Sign > 0)
                return (isUpper, inv * bound);
            return (!isUpper, inv * bound);
        }

        private bool FlattenTopLevel(Expr expr, bool positive)
        {
            if (positive)
            {
                switch (expr.Kind)
                {
                    case ExprKind.True:
                        return true;
                    case ExprKind.False:
                        return false;
                    case ExprKind.HeldExactly:
                        (_positiveHeldExactly ??= new List<Expr>(4)).Add(expr.Args[0]);
                        return true;
                    case ExprKind.And:
                        for (var i = 0; i < expr.Args.Length; i++)
                            if (!FlattenTopLevel(expr.Args[i], true)) return false;
                        return true;
                    case ExprKind.Not:
                        return FlattenTopLevel(expr.Args[0], false);
                    default:
                        _conjuncts.Add(expr);
                        return true;
                }
            }
            else
            {
                switch (expr.Kind)
                {
                    case ExprKind.True:
                        return false;
                    case ExprKind.False:
                        return true;
                    case ExprKind.Not:
                        return FlattenTopLevel(expr.Args[0], true);
                    case ExprKind.Or:
                        for (var i = 0; i < expr.Args.Length; i++)
                            if (!FlattenTopLevel(expr.Args[i], false)) return false;
                        return true;
                    case ExprKind.Implies:
                        // not(A => B)  <==>  A and not(B)
                        return FlattenTopLevel(expr.Args[0], true) && FlattenTopLevel(expr.Args[1], false);
                    default:
                        // Keep as (not expr)
                        _conjuncts.Add(new BoolExpr(0, ExprKind.Not, [expr], expr.Features));
                        return true;
                }
            }
        }

        /// <summary>
        /// Tier-0 fast path: extracts unit equalities (<c>x = c</c>, <c>b</c>, <c>not b</c>),
        /// evaluates remaining conjuncts by direct substitution, solves immediately when decided,
        /// and otherwise drops every non-unit conjunct already satisfied under the unit assignments.
        /// </summary>
        private SmtWorkerResponse? TryUnitSubstitutionAndPrune()
        {
            if (_conjuncts.Count == 0 && (_positiveHeldExactly is null || _positiveHeldExactly.Count == 0))
                return BuildFastSatResponse();

            // Collect top-level unit assignments for Const nodes.
            for (var i = 0; i < _conjuncts.Count; i++)
            {
                var c = _conjuncts[i];
                if (c.Kind == ExprKind.Const && c.IsBool)
                {
                    _unitBools ??= new Dictionary<uint, bool>(4);
                    if (_unitBools.TryGetValue(c.Id, out var prev) && !prev) return UnsatResponse();
                    _unitBools[c.Id] = true;
                }
                else if (c.Kind == ExprKind.Not && c.Args[0].Kind == ExprKind.Const && c.Args[0].IsBool)
                {
                    var id = c.Args[0].Id;
                    _unitBools ??= new Dictionary<uint, bool>(4);
                    if (_unitBools.TryGetValue(id, out var prev) && prev) return UnsatResponse();
                    _unitBools[id] = false;
                }
                else if (c.Kind is ExprKind.Eq or ExprKind.Iff)
                {
                    if (!TryRecordUnitEq(c.Args[0], c.Args[1]))
                        return UnsatResponse();
                }
            }

            if (_unitBools is null && _unitArith is null)
                return null;

            // Evaluate every conjunct under unit assignments:
            // - false => immediate UNSAT
            // - true (on a non-unit conjunct) => guaranteed satisfied by every extension, safe to drop!
            var allTrue = true;
            var write = 0;
            for (var i = 0; i < _conjuncts.Count; i++)
            {
                var c = _conjuncts[i];
                var val = PartialEvalBool(c);
                if (val == false) return UnsatResponse();
                if (val is null)
                {
                    allTrue = false;
                    _conjuncts[write++] = c;
                }
                else if (IsUnitDefiningConjunct(c))
                {
                    // Retain the unit assignment itself so downstream solvers keep the variable pinned.
                    _conjuncts[write++] = c;
                }
            }

            if (allTrue)
            {
                var decOk = true;
                if (_positiveHeldExactly is not null)
                {
                    for (var i = 0; i < _positiveHeldExactly.Count; i++)
                    {
                        var v = PartialEvalArith(_positiveHeldExactly[i]);
                        if (v is null || !v.Value.IsExactDecimal()) { decOk = false; break; }
                    }
                }
                if (decOk)
                {
                    var resp = BuildFastSatResponse();
                    if (resp is not null) return resp;
                }
            }

            if (write < _conjuncts.Count)
                _conjuncts.RemoveRange(write, _conjuncts.Count - write);

            return null;
        }

        private static bool IsUnitDefiningConjunct(Expr c)
        {
            if (c.Kind == ExprKind.Const && c.IsBool) return true;
            if (c.Kind == ExprKind.Not && c.Args[0].Kind == ExprKind.Const && c.Args[0].IsBool) return true;
            if (c.Kind is ExprKind.Eq or ExprKind.Iff)
            {
                var a = c.Args[0];
                var b = c.Args[1];
                if (a.Kind == ExprKind.Const && (TryGetLiteralArith(b, out _) || (a.IsBool && (b.IsTrue || b.IsFalse))))
                    return true;
                if (b.Kind == ExprKind.Const && (TryGetLiteralArith(a, out _) || (b.IsBool && (a.IsTrue || a.IsFalse))))
                    return true;
            }
            return false;
        }

        private bool TryRecordUnitEq(Expr a, Expr b)
        {
            if (a.Kind == ExprKind.Const && TryGetLiteralArith(b, out var valB))
            {
                if (a.IsInt && !valB.IsInteger) return false;
                _unitArith ??= new Dictionary<uint, BigRational>(4);
                if (_unitArith.TryGetValue(a.Id, out var prev) && prev != valB) return false;
                _unitArith[a.Id] = valB;
                return true;
            }
            if (b.Kind == ExprKind.Const && TryGetLiteralArith(a, out var valA))
            {
                if (b.IsInt && !valA.IsInteger) return false;
                _unitArith ??= new Dictionary<uint, BigRational>(4);
                if (_unitArith.TryGetValue(b.Id, out var prev) && prev != valA) return false;
                _unitArith[b.Id] = valA;
                return true;
            }
            if (a.Kind == ExprKind.Const && a.IsBool && (b.IsTrue || b.IsFalse))
            {
                var bv = b.IsTrue;
                _unitBools ??= new Dictionary<uint, bool>(4);
                if (_unitBools.TryGetValue(a.Id, out var prev) && prev != bv) return false;
                _unitBools[a.Id] = bv;
                return true;
            }
            if (b.Kind == ExprKind.Const && b.IsBool && (a.IsTrue || a.IsFalse))
            {
                var bv = a.IsTrue;
                _unitBools ??= new Dictionary<uint, bool>(4);
                if (_unitBools.TryGetValue(b.Id, out var prev) && prev != bv) return false;
                _unitBools[b.Id] = bv;
                return true;
            }
            return true;
        }

        /// <summary>
        /// Tier-0.5 fast path: when every remaining conjunct is a direct linear comparison or
        /// arithmetic equality with no ITEs or multi-call UF congruence, bypasses CNF and DPLL(T)
        /// completely and asserts bounds directly into <see cref="LinearSimplex"/>.
        /// </summary>
        private SmtWorkerResponse? TryPureLinearConjunctionFastPath()
        {
            if ((_features & (TermFeatures.HasIte | TermFeatures.HasDistinct)) != 0)
                return null;
            if (_conjuncts.Count == 0)
                return null;

            // Quick O(n) check that every remaining conjunct is a linear comparison or arithmetic equality.
            for (var i = 0; i < _conjuncts.Count; i++)
            {
                if (!IsPureLinearAtom(_conjuncts[i]))
                    return null;
            }

            // Collect arithmetic variables directly from remaining conjuncts (+ HeldExactly) without HashSet/Stack.
            // If any UF function has >1 distinct call, bail back to the full Ackermann DPLL(T) path.
            var hasUf = (_features & TermFeatures.HasUninterpApp) != 0;
            Dictionary<uint, Expr>? seenUfByFunc = hasUf ? new Dictionary<uint, Expr>(4) : null;

            bool CollectArithAtoms(Expr e)
            {
                switch (e.Kind)
                {
                    case ExprKind.IntNum:
                    case ExprKind.RatNum:
                        return true;
                    case ExprKind.Const when e.FuncDecl.IsUninterpreted:
                        if (!(e.IsInt || e.IsReal || e.Sort is UninterpretedSort)) return false;
                        EnsureArithConstVar(e);
                        return true;
                    case ExprKind.App when e.FuncDecl.IsUninterpreted:
                        if (!(e.IsInt || e.IsReal || e.Sort is UninterpretedSort)) return false;
                        if (seenUfByFunc!.TryGetValue(e.FuncDecl.Id, out var prev))
                        {
                            // Different call to the same UF requires Ackermann congruence => use full path.
                            if (prev.Id != e.Id) return false;
                        }
                        else
                        {
                            seenUfByFunc[e.FuncDecl.Id] = e;
                        }
                        EnsureAppVar(e);
                        // Also ensure argument constants exist if needed for model evaluation.
                        return true;
                    case ExprKind.Int2Real:
                    case ExprKind.UnaryMinus:
                        return CollectArithAtoms(e.Args[0]);
                    case ExprKind.Add:
                    case ExprKind.Sub:
                    case ExprKind.Mul:
                        for (var i = 0; i < e.Args.Length; i++)
                            if (!CollectArithAtoms(e.Args[i])) return false;
                        return true;
                    case ExprKind.Div when e.IsReal:
                        return CollectArithAtoms(e.Args[0]) && CollectArithAtoms(e.Args[1]);
                    default:
                        return false;
                }
            }

            for (var i = 0; i < _conjuncts.Count; i++)
            {
                var c = _conjuncts[i];
                var inner = c.Kind == ExprKind.Not ? c.Args[0] : c;
                if (!CollectArithAtoms(inner.Args[0]) || !CollectArithAtoms(inner.Args[1]))
                {
                    ResetArithTablesForFallback();
                    return null;
                }
            }

            if (_positiveHeldExactly is not null)
            {
                for (var i = 0; i < _positiveHeldExactly.Count; i++)
                {
                    var decTerm = _positiveHeldExactly[i];
                    if (CollectArithAtoms(decTerm) && TryGetArithVarId(decTerm, out var vid))
                        _arithIsDecimal![vid] = true;
                }
            }

            var simplex = _arithVarCount > 0
                ? new LinearSimplex(_arithVarCount, _arithIsInt!.ToArray(), _arithIsDecimal!.ToArray())
                : null;

            for (var i = 0; i < _conjuncts.Count; i++)
            {
                var c = _conjuncts[i];
                var negated = c.Kind == ExprKind.Not;
                var atom = negated ? c.Args[0] : c;
                var op = atom.Kind;
                if (negated)
                {
                    op = op switch
                    {
                        ExprKind.Lt => ExprKind.Ge,
                        ExprKind.Le => ExprKind.Gt,
                        ExprKind.Gt => ExprKind.Le,
                        _ => ExprKind.Lt,
                    };
                }

                var terms = new SmallLinearTerms();
                var constant = BigRational.Zero;
                if (!AccumulateLinearDirect(atom.Args[0], BigRational.One, ref terms, ref constant)
                    || !AccumulateLinearDirect(atom.Args[1], BigRational.MinusOne, ref terms, ref constant))
                {
                    ResetArithTablesForFallback();
                    return null;
                }

                if (terms.Count == 0)
                {
                    var holds = op switch
                    {
                        ExprKind.Eq => constant.IsZero,
                        ExprKind.Lt => constant.Sign < 0,
                        ExprKind.Le => constant.Sign <= 0,
                        ExprKind.Gt => constant.Sign > 0,
                        _ => constant.Sign >= 0,
                    };
                    if (!holds) return UnsatResponse();
                    continue;
                }

                var rhsVal = -constant;
                var canonOp = op == ExprKind.Eq ? ExprKind.Le : op;
                terms.SortAndCanonicalize(ref rhsVal, ref canonOp, _arithIsInt!, out var allInt);

                ReadOnlySpan<(int Var, BigRational Coeff)> span = terms.Overflow is not null
                    ? CollectionsMarshal.AsSpan(terms.Overflow)
                    : ((ReadOnlySpan<(int Var, BigRational Coeff)>)terms.Inline)[..terms.Count];
                var varId = simplex!.RegisterLinearExpr(span, out var scale);

                if (op == ExprKind.Eq)
                {
                    if (allInt && !rhsVal.IsInteger)
                        return UnsatResponse();
                    var eqBound = new DeltaRational(rhsVal);
                    if (!AssertDirectBound(simplex, varId, scale, isUpper: true, eqBound)
                        || !AssertDirectBound(simplex, varId, scale, isUpper: false, eqBound))
                        return UnsatResponse();
                }
                else
                {
                    ComputeBounds(canonOp, rhsVal, allInt, out var isUpper, out var bound, out _, out _);
                    if (!AssertDirectBound(simplex, varId, scale, isUpper, bound))
                        return UnsatResponse();
                }
            }

            BigRational[]? arithModel = null;
            if (simplex is not null)
            {
                var status = simplex.CheckFull(out arithModel);
                if (status == SimplexStatus.Unsat) return UnsatResponse();
                if (status != SimplexStatus.Sat)
                {
                    _budgetHit = true;
                    return Fallback();
                }
            }

            return BuildVerifiedSatResponse(null, arithModel);
        }

        private static bool IsPureLinearAtom(Expr c)
        {
            switch (c.Kind)
            {
                case ExprKind.Lt:
                case ExprKind.Le:
                case ExprKind.Gt:
                case ExprKind.Ge:
                    return true;
                case ExprKind.Eq:
                    return !c.Args[0].IsBool;
                case ExprKind.Not:
                    return c.Args[0].Kind is ExprKind.Lt or ExprKind.Le or ExprKind.Gt or ExprKind.Ge;
                default:
                    return false;
            }
        }

        private static bool AssertDirectBound(LinearSimplex simplex, int varId, BigRational scale, bool isUpper, DeltaRational bound)
        {
            if (scale.IsOne)
                return simplex.AssertBound(varId, isUpper, bound);
            var (sUpper, sBound) = ScaleBound(isUpper, bound, scale);
            return simplex.AssertBound(varId, sUpper, sBound);
        }

        private void ResetArithTablesForFallback()
        {
            _arithVarCount = 0;
            _arithIsInt?.Clear();
            _arithIsDecimal?.Clear();
            _exprToArithVar?.Clear();
            _constNameToArithVar?.Clear();
            _appToArithVar?.Clear();
        }

        private bool AccumulateLinearDirect(Expr expr, BigRational scale, ref SmallLinearTerms coeffs, ref BigRational constant)
        {
            if (scale.IsZero) return true;
            switch (expr.Kind)
            {
                case ExprKind.IntNum:
                    constant += scale * ((IntNum)expr).Value;
                    return true;
                case ExprKind.RatNum:
                    constant += scale * ((RatNum)expr).Value;
                    return true;
                case ExprKind.Const:
                    if (_exprToArithVar is null || !_exprToArithVar.TryGetValue(expr.Id, out var cv)) return false;
                    coeffs.Add(cv, scale);
                    return true;
                case ExprKind.App:
                    if (_appToArithVar is null || !_appToArithVar.TryGetValue(expr.Id, out var av)) return false;
                    coeffs.Add(av, scale);
                    return true;
                case ExprKind.Int2Real:
                    return AccumulateLinearDirect(expr.Args[0], scale, ref coeffs, ref constant);
                case ExprKind.UnaryMinus:
                    return AccumulateLinearDirect(expr.Args[0], -scale, ref coeffs, ref constant);
                case ExprKind.Add:
                    for (var i = 0; i < expr.Args.Length; i++)
                        if (!AccumulateLinearDirect(expr.Args[i], scale, ref coeffs, ref constant)) return false;
                    return true;
                case ExprKind.Sub:
                    if (expr.Args.Length == 0) return false;
                    if (!AccumulateLinearDirect(expr.Args[0], scale, ref coeffs, ref constant)) return false;
                    for (var i = 1; i < expr.Args.Length; i++)
                        if (!AccumulateLinearDirect(expr.Args[i], -scale, ref coeffs, ref constant)) return false;
                    return true;
                case ExprKind.Mul:
                {
                    var factor = scale;
                    Expr? nonConst = null;
                    for (var i = 0; i < expr.Args.Length; i++)
                    {
                        if (TryEvalConstantArith(expr.Args[i], out var cval))
                            factor *= cval;
                        else if (nonConst is null)
                            nonConst = expr.Args[i];
                        else
                            return false;
                    }
                    if (nonConst is null)
                    {
                        constant += factor;
                        return true;
                    }
                    return AccumulateLinearDirect(nonConst, factor, ref coeffs, ref constant);
                }
                case ExprKind.Div when expr.IsReal:
                {
                    if (!TryEvalConstantArith(expr.Args[1], out var divVal) || divVal.IsZero)
                        return false;
                    return AccumulateLinearDirect(expr.Args[0], scale / divVal, ref coeffs, ref constant);
                }
                default:
                    return false;
            }
        }

        private static bool TryGetLiteralArith(Expr e, out BigRational value)
        {
            if (e is IntNum i) { value = i.Value; return true; }
            if (e is RatNum r) { value = r.Value; return true; }
            if (e.Kind == ExprKind.UnaryMinus && TryGetLiteralArith(e.Args[0], out var inner))
            {
                value = -inner;
                return true;
            }
            value = BigRational.Zero;
            return false;
        }

        private bool? PartialEvalBool(Expr e)
        {
            switch (e.Kind)
            {
                case ExprKind.True: return true;
                case ExprKind.False: return false;
                case ExprKind.Const:
                    return _unitBools is not null && _unitBools.TryGetValue(e.Id, out var bv) ? bv : null;
                case ExprKind.Not:
                    return PartialEvalBool(e.Args[0]) is { } nb ? !nb : null;
                case ExprKind.And:
                {
                    bool? acc = true;
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        var v = PartialEvalBool(e.Args[i]);
                        if (v == false) return false;
                        if (v is null) acc = null;
                    }
                    return acc;
                }
                case ExprKind.Or:
                {
                    bool? acc = false;
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        var v = PartialEvalBool(e.Args[i]);
                        if (v == true) return true;
                        if (v is null) acc = null;
                    }
                    return acc;
                }
                case ExprKind.Implies:
                {
                    var l = PartialEvalBool(e.Args[0]);
                    if (l == false) return true;
                    var r = PartialEvalBool(e.Args[1]);
                    if (r == true) return true;
                    if (l == true && r == false) return false;
                    return null;
                }
                case ExprKind.Iff:
                case ExprKind.Eq when e.Args[0].IsBool:
                {
                    if (ReferenceEquals(e.Args[0], e.Args[1])) return true;
                    var l = PartialEvalBool(e.Args[0]);
                    var r = PartialEvalBool(e.Args[1]);
                    return l is not null && r is not null ? l.Value == r.Value : null;
                }
                case ExprKind.Eq when e.Args[0].IsInt || e.Args[0].IsReal:
                {
                    if (ReferenceEquals(e.Args[0], e.Args[1])) return true;
                    var l = PartialEvalArith(e.Args[0]);
                    var r = PartialEvalArith(e.Args[1]);
                    return l is not null && r is not null ? l.Value == r.Value : null;
                }
                case ExprKind.Eq:
                {
                    if (ReferenceEquals(e.Args[0], e.Args[1])) return true;
                    return null;
                }
                case ExprKind.Lt:
                case ExprKind.Le:
                case ExprKind.Gt:
                case ExprKind.Ge:
                {
                    var l = PartialEvalArith(e.Args[0]);
                    var r = PartialEvalArith(e.Args[1]);
                    if (l is null || r is null) return null;
                    return e.Kind switch
                    {
                        ExprKind.Lt => l.Value < r.Value,
                        ExprKind.Le => l.Value <= r.Value,
                        ExprKind.Gt => l.Value > r.Value,
                        _ => l.Value >= r.Value,
                    };
                }
                case ExprKind.Ite:
                {
                    var c = PartialEvalBool(e.Args[0]);
                    if (c == true) return PartialEvalBool(e.Args[1]);
                    if (c == false) return PartialEvalBool(e.Args[2]);
                    return null;
                }
                default:
                    return null;
            }
        }

        private BigRational? PartialEvalArith(Expr e)
        {
            switch (e.Kind)
            {
                case ExprKind.IntNum: return ((IntNum)e).Value;
                case ExprKind.RatNum: return ((RatNum)e).Value;
                case ExprKind.Const:
                    return _unitArith is not null && _unitArith.TryGetValue(e.Id, out var av) ? av : null;
                case ExprKind.Int2Real:
                    return PartialEvalArith(e.Args[0]);
                case ExprKind.UnaryMinus:
                    return PartialEvalArith(e.Args[0]) is { } u ? -u : null;
                case ExprKind.Add:
                {
                    var sum = BigRational.Zero;
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        var v = PartialEvalArith(e.Args[i]);
                        if (v is null) return null;
                        sum += v.Value;
                    }
                    return sum;
                }
                case ExprKind.Sub:
                {
                    var acc = PartialEvalArith(e.Args[0]);
                    if (acc is null) return null;
                    for (var i = 1; i < e.Args.Length; i++)
                    {
                        var v = PartialEvalArith(e.Args[i]);
                        if (v is null) return null;
                        acc = acc.Value - v.Value;
                    }
                    return acc;
                }
                case ExprKind.Mul:
                {
                    var prod = BigRational.One;
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        var v = PartialEvalArith(e.Args[i]);
                        if (v is null) return null;
                        prod *= v.Value;
                    }
                    return prod;
                }
                case ExprKind.Div when e.IsReal:
                {
                    var l = PartialEvalArith(e.Args[0]);
                    var r = PartialEvalArith(e.Args[1]);
                    if (l is null || r is null || r.Value.IsZero) return null;
                    return l.Value / r.Value;
                }
                case ExprKind.Ite:
                {
                    var c = PartialEvalBool(e.Args[0]);
                    if (c == true) return PartialEvalArith(e.Args[1]);
                    if (c == false) return PartialEvalArith(e.Args[2]);
                    return null;
                }
                default:
                    return null;
            }
        }

        private SmtWorkerResponse? BuildFastSatResponse()
        {
            // Validate ALL original assertions with unit values (defaulting free vars to 0 / false / val!0).
            var eval = new DirectModelEvaluator(_unitBools, _unitArith, null, null, null, null, null, null);
            for (var i = 0; i < _originalAssertions.Count; i++)
            {
                if (eval.EvalBool(_originalAssertions[i]) != true)
                    return null;
            }
            return FinishSatResponse(eval);
        }

        private static bool MarkVisited(uint id, Span<uint> small, ref int smallCount, ref HashSet<uint>? overflow)
        {
            if (id == 0) return true;
            if (overflow is not null)
                return overflow.Add(id);
            for (var i = 0; i < smallCount; i++)
            {
                if (small[i] == id) return false;
            }
            if (smallCount < small.Length)
            {
                small[smallCount++] = id;
                return true;
            }
            overflow = new HashSet<uint>(small.Length * 2);
            for (var i = 0; i < small.Length; i++)
                overflow.Add(small[i]);
            return overflow.Add(id);
        }

        private void CollectAllConstsForBindings()
        {
            _allConsts ??= new Dictionary<string, Expr>(4, StringComparer.Ordinal);
            Span<uint> smallVisited = stackalloc uint[32];
            var smallCount = 0;
            HashSet<uint>? overflow = null;

            void Scan(Expr n, int depth, Span<uint> small)
            {
                var args = n.Args;
                if (args.Length == 0)
                {
                    if (n.Kind == ExprKind.Const && n.FuncDecl.IsUninterpreted)
                        _allConsts.TryAdd(n.FuncDecl.Name.Name, n);
                    return;
                }
                if (!MarkVisited(n.Id, small, ref smallCount, ref overflow))
                    return;
                if (depth < 64)
                {
                    for (var i = 0; i < args.Length; i++)
                        Scan(args[i], depth + 1, small);
                    return;
                }
                var stack = new Stack<Expr>();
                for (var i = 0; i < args.Length; i++) stack.Push(args[i]);
                while (stack.Count > 0)
                {
                    var cur = stack.Pop();
                    var curArgs = cur.Args;
                    if (curArgs.Length == 0)
                    {
                        if (cur.Kind == ExprKind.Const && cur.FuncDecl.IsUninterpreted)
                            _allConsts.TryAdd(cur.FuncDecl.Name.Name, cur);
                        continue;
                    }
                    if (!MarkVisited(cur.Id, small, ref smallCount, ref overflow)) continue;
                    for (var i = 0; i < curArgs.Length; i++) stack.Push(curArgs[i]);
                }
            }

            for (var i = 0; i < _originalAssertions.Count; i++) Scan(_originalAssertions[i], 0, smallVisited);
            for (var i = 0; i < _evaluations.Count; i++) Scan(_evaluations[i], 0, smallVisited);
        }

        private void CollectSymbolsAndUfs()
        {
            var hasUf = (_features & TermFeatures.HasUninterpApp) != 0;
            Span<uint> smallVisited = stackalloc uint[32];
            var smallCount = 0;
            HashSet<uint>? overflow = null;
            Dictionary<(uint FnId, uint Arg0Id), Expr>? unaryApps = hasUf ? new Dictionary<(uint, uint), Expr>() : null;
            Dictionary<string, Expr>? appByCanonicalKey = null;

            void VisitNode(Expr n)
            {
                if (n.Kind == ExprKind.Const && n.FuncDecl.IsUninterpreted)
                {
                    EnsureConstVar(n);
                }
                else if (hasUf && n.Kind == ExprKind.App && n.FuncDecl.IsUninterpreted)
                {
                    var fnId = n.FuncDecl.Id;
                    _ufCallsByFunc ??= new Dictionary<uint, List<(Expr, Expr[])>>();
                    if (!_ufCallsByFunc.TryGetValue(fnId, out var list))
                    {
                        list = new List<(Expr, Expr[])>();
                        _ufCallsByFunc[fnId] = list;
                    }
                    Expr? canonical;
                    if (n.Args.Length == 1 && n.Args[0].Id != 0)
                    {
                        var ukey = (fnId, n.Args[0].Id);
                        if (!unaryApps!.TryGetValue(ukey, out canonical))
                            unaryApps[ukey] = n;
                    }
                    else
                    {
                        appByCanonicalKey ??= new Dictionary<string, Expr>(StringComparer.Ordinal);
                        var key = $"{fnId}:{SmtLib2Emitter.EmitExpr(n)}";
                        if (!appByCanonicalKey.TryGetValue(key, out canonical))
                            appByCanonicalKey[key] = n;
                    }

                    if (canonical is null)
                    {
                        list.Add((n, n.Args));
                        EnsureAppVar(n);
                    }
                    else
                    {
                        if (_appToBoolVar is not null && _appToBoolVar.TryGetValue(canonical.Id, out var bv))
                            _appToBoolVar[n.Id] = bv;
                        else if (_appToArithVar is not null && _appToArithVar.TryGetValue(canonical.Id, out var av))
                            _appToArithVar[n.Id] = av;
                    }
                }
            }

            void Walk(Expr n, int depth, Span<uint> small)
            {
                var args = n.Args;
                if (args.Length == 0)
                {
                    VisitNode(n);
                    return;
                }
                if (!MarkVisited(n.Id, small, ref smallCount, ref overflow))
                    return;
                VisitNode(n);
                if (depth < 64)
                {
                    for (var i = 0; i < args.Length; i++)
                        Walk(args[i], depth + 1, small);
                    return;
                }
                var stack = new Stack<Expr>();
                for (var i = 0; i < args.Length; i++) stack.Push(args[i]);
                while (stack.Count > 0)
                {
                    var cur = stack.Pop();
                    var curArgs = cur.Args;
                    if (curArgs.Length == 0)
                    {
                        VisitNode(cur);
                        continue;
                    }
                    if (!MarkVisited(cur.Id, small, ref smallCount, ref overflow)) continue;
                    VisitNode(cur);
                    for (var i = 0; i < curArgs.Length; i++) stack.Push(curArgs[i]);
                }
            }

            for (var i = 0; i < _conjuncts.Count; i++) Walk(_conjuncts[i], 0, smallVisited);
            if (_positiveHeldExactly is not null)
            {
                for (var i = 0; i < _positiveHeldExactly.Count; i++) Walk(_positiveHeldExactly[i], 0, smallVisited);
            }
            for (var i = 0; i < _evaluations.Count; i++) Walk(_evaluations[i], 0, smallVisited);
        }

        private void EnsureConstVar(Expr c)
        {
            if (c.IsBool)
            {
                var name = c.FuncDecl.Name.Name;
                _constNameToBoolVar ??= new Dictionary<string, int>(StringComparer.Ordinal);
                _exprToBoolVar ??= new Dictionary<uint, int>();
                if (!_constNameToBoolVar.TryGetValue(name, out var v))
                {
                    v = ++_boolVarCount;
                    _constNameToBoolVar[name] = v;
                }
                _exprToBoolVar[c.Id] = v;
            }
            else if (c.IsInt || c.IsReal || c.Sort is UninterpretedSort)
            {
                EnsureArithConstVar(c);
            }
            else
            {
                _bailout = true;
            }
        }

        private void EnsureArithConstVar(Expr c)
        {
            _exprToArithVar ??= new Dictionary<uint, int>(4);
            if (_exprToArithVar.ContainsKey(c.Id)) return;
            var key = (c.FuncDecl.Name.Name, c.Sort);
            _constNameToArithVar ??= new Dictionary<(string Name, Sort Sort), int>(4);
            if (!_constNameToArithVar.TryGetValue(key, out var v))
            {
                v = AllocateArithVar(isInt: c.IsInt || c.Sort is UninterpretedSort);
                _constNameToArithVar[key] = v;
            }
            _exprToArithVar[c.Id] = v;
        }

        private void EnsureAppVar(Expr app)
        {
            if (app.IsBool)
            {
                _appToBoolVar ??= new Dictionary<uint, int>();
                if (!_appToBoolVar.ContainsKey(app.Id))
                    _appToBoolVar[app.Id] = ++_boolVarCount;
            }
            else if (app.IsInt || app.IsReal || app.Sort is UninterpretedSort)
            {
                _appToArithVar ??= new Dictionary<uint, int>(4);
                if (!_appToArithVar.ContainsKey(app.Id))
                    _appToArithVar[app.Id] = AllocateArithVar(isInt: app.IsInt || app.Sort is UninterpretedSort);
            }
            else
            {
                _bailout = true;
            }
        }

        private int AllocateArithVar(bool isInt)
        {
            var id = _arithVarCount++;
            (_arithIsInt ??= new List<bool>(4)).Add(isInt);
            (_arithIsDecimal ??= new List<bool>(4)).Add(false);
            return id;
        }

        private void EmitCongruenceConstraints()
        {
            foreach (var (_, calls) in _ufCallsByFunc!)
            {
                if (calls.Count <= 1) continue;
                if (calls.Count > MaxAckermannTuplesPerFunc)
                {
                    _bailout = true;
                    return;
                }
                _extraConstraints ??= new List<Expr>();
                for (var i = 0; i < calls.Count; i++)
                {
                    for (var j = i + 1; j < calls.Count; j++)
                    {
                        var (appA, argsA) = calls[i];
                        var (appB, argsB) = calls[j];
                        if (argsA.Length != argsB.Length) continue;
                        var eqArgs = new Expr[argsA.Length];
                        for (var k = 0; k < argsA.Length; k++)
                            eqArgs[k] = new BoolExpr(0, ExprKind.Eq, [argsA[k], argsB[k]], argsA[k].Features | argsB[k].Features);
                        var lhs = eqArgs.Length == 1
                            ? (BoolExpr)eqArgs[0]
                            : new BoolExpr(0, ExprKind.And, eqArgs, TermFeatures.HasBool);
                        var rhs = new BoolExpr(0, ExprKind.Eq, [appA, appB], appA.Features | appB.Features);
                        _extraConstraints.Add(new BoolExpr(0, ExprKind.Implies, [lhs, rhs], TermFeatures.HasBool));
                    }
                }
            }
        }

        private bool TryGetArithVarId(Expr e, out int varId)
        {
            if (e.Kind == ExprKind.Const && _exprToArithVar is not null && _exprToArithVar.TryGetValue(e.Id, out varId)) return true;
            if (e.Kind == ExprKind.App && _appToArithVar is not null && _appToArithVar.TryGetValue(e.Id, out varId)) return true;
            varId = -1;
            return false;
        }

        private void AddClause1(int a)
        {
            if (a == TrueLit) return;
            if (a == FalseLit)
            {
                (_longClauses ??= new List<int[]>()).Add(Array.Empty<int>());
                _clauseCount++;
                return;
            }
            (_unitClauses ??= new List<int>(4)).Add(a);
            _clauseCount++;
        }

        private void AddClause2(int a, int b)
        {
            if (a == TrueLit || b == TrueLit || a == -b) return;
            if (a == FalseLit) { AddClause1(b); return; }
            if (b == FalseLit || a == b) { AddClause1(a); return; }
            (_binaryClauses ??= new List<(int, int)>(8)).Add((a, b));
            _clauseCount++;
        }

        private void AddClause3(int a, int b, int c)
        {
            if (a == TrueLit || b == TrueLit || c == TrueLit) return;
            if (a == -b || a == -c || b == -c) return;
            if (a == FalseLit) { AddClause2(b, c); return; }
            if (b == FalseLit || b == a) { AddClause2(a, c); return; }
            if (c == FalseLit || c == a || c == b) { AddClause2(a, b); return; }
            (_longClauses ??= new List<int[]>()).Add([a, b, c]);
            _clauseCount++;
        }

        private void AddClauseN(int[] lits)
        {
            // Filter FalseLit and drop tautologies (TrueLit or x and -x).
            var count = 0;
            for (var i = 0; i < lits.Length; i++)
            {
                var l = lits[i];
                if (l == TrueLit) return;
                if (l == FalseLit) continue;
                var dup = false;
                for (var j = 0; j < count; j++)
                {
                    if (lits[j] == -l) return;
                    if (lits[j] == l) { dup = true; break; }
                }
                if (!dup) lits[count++] = l;
            }
            if (count == 1) { AddClause1(lits[0]); return; }
            if (count == 2) { AddClause2(lits[0], lits[1]); return; }
            if (count == lits.Length)
                (_longClauses ??= new List<int[]>()).Add(lits);
            else
                (_longClauses ??= new List<int[]>()).Add(lits[..count]);
            _clauseCount++;
        }

        private int EncodeBool(Expr e)
        {
            if (_bailout) return TrueLit;
            switch (e.Kind)
            {
                case ExprKind.True:
                    return TrueLit;
                case ExprKind.False:
                    return FalseLit;
                case ExprKind.Const:
                    return _exprToBoolVar![e.Id];
                case ExprKind.App:
                    return _appToBoolVar![e.Id];
                case ExprKind.Not:
                    return Neg(EncodeBool(e.Args[0]));
                case ExprKind.And:
                {
                    var kids = new List<int>(e.Args.Length);
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        var l = EncodeBool(e.Args[i]);
                        if (_bailout) return TrueLit;
                        if (l == FalseLit) return FalseLit;
                        if (l != TrueLit) kids.Add(l);
                    }
                    if (kids.Count == 0) return TrueLit;
                    if (kids.Count == 1) return kids[0];
                    var v = ++_boolVarCount;
                    for (var i = 0; i < kids.Count; i++) AddClause2(-v, kids[i]);
                    if (kids.Count == 2)
                    {
                        AddClause3(-kids[0], -kids[1], v);
                    }
                    else
                    {
                        var back = new int[kids.Count + 1];
                        for (var i = 0; i < kids.Count; i++) back[i] = -kids[i];
                        back[kids.Count] = v;
                        AddClauseN(back);
                    }
                    return v;
                }
                case ExprKind.Or:
                {
                    var kids = new List<int>(e.Args.Length);
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        var l = EncodeBool(e.Args[i]);
                        if (_bailout) return TrueLit;
                        if (l == TrueLit) return TrueLit;
                        if (l != FalseLit) kids.Add(l);
                    }
                    if (kids.Count == 0) return FalseLit;
                    if (kids.Count == 1) return kids[0];
                    var v = ++_boolVarCount;
                    for (var i = 0; i < kids.Count; i++) AddClause2(-kids[i], v);
                    if (kids.Count == 2)
                    {
                        AddClause3(kids[0], kids[1], -v);
                    }
                    else
                    {
                        var fwd = new int[kids.Count + 1];
                        for (var i = 0; i < kids.Count; i++) fwd[i] = kids[i];
                        fwd[kids.Count] = -v;
                        AddClauseN(fwd);
                    }
                    return v;
                }
                case ExprKind.Implies:
                {
                    var a = EncodeBool(e.Args[0]);
                    var b = EncodeBool(e.Args[1]);
                    if (_bailout) return TrueLit;
                    if (a == FalseLit || b == TrueLit) return TrueLit;
                    if (a == TrueLit) return b;
                    if (b == FalseLit) return Neg(a);
                    var v = ++_boolVarCount;
                    AddClause3(-v, -a, b);
                    AddClause2(a, v);
                    AddClause2(-b, v);
                    return v;
                }
                case ExprKind.Iff:
                case ExprKind.Eq when e.Args[0].IsBool:
                {
                    var a = EncodeBool(e.Args[0]);
                    var b = EncodeBool(e.Args[1]);
                    if (_bailout) return TrueLit;
                    if (a == TrueLit) return b;
                    if (b == TrueLit) return a;
                    if (a == FalseLit) return Neg(b);
                    if (b == FalseLit) return Neg(a);
                    if (a == b) return TrueLit;
                    if (a == -b) return FalseLit;
                    var v = ++_boolVarCount;
                    AddClause3(-v, -a, b);
                    AddClause3(-v, a, -b);
                    AddClause3(v, -a, -b);
                    AddClause3(v, a, b);
                    return v;
                }
                case ExprKind.Ite when e.IsBool:
                {
                    var c = EncodeBool(e.Args[0]);
                    var t = EncodeBool(e.Args[1]);
                    var f = EncodeBool(e.Args[2]);
                    if (_bailout) return TrueLit;
                    if (c == TrueLit) return t;
                    if (c == FalseLit) return f;
                    if (t == f) return t;
                    var v = ++_boolVarCount;
                    AddClause3(-c, -v, t);
                    AddClause3(-c, v, -t);
                    AddClause3(c, -v, f);
                    AddClause3(c, v, -f);
                    return v;
                }
                case ExprKind.Eq:
                    return EncodeLinearEq(e.Args[0], e.Args[1]);
                case ExprKind.Distinct:
                {
                    if (e.Args.Length <= 1) return TrueLit;
                    if (e.Args.Length > 12) { _bailout = true; return TrueLit; }
                    var pairs = new List<int>();
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        for (var j = i + 1; j < e.Args.Length; j++)
                        {
                            var eq = e.Args[i].IsBool
                                ? EncodeBool(new BoolExpr(0, ExprKind.Iff, [e.Args[i], e.Args[j]], TermFeatures.HasBool))
                                : EncodeLinearEq(e.Args[i], e.Args[j]);
                            if (_bailout) return TrueLit;
                            var neq = Neg(eq);
                            if (neq == FalseLit) return FalseLit;
                            if (neq != TrueLit) pairs.Add(neq);
                        }
                    }
                    if (pairs.Count == 0) return TrueLit;
                    if (pairs.Count == 1) return pairs[0];
                    var v = ++_boolVarCount;
                    for (var i = 0; i < pairs.Count; i++) AddClause2(-v, pairs[i]);
                    var back = new int[pairs.Count + 1];
                    for (var i = 0; i < pairs.Count; i++) back[i] = -pairs[i];
                    back[pairs.Count] = v;
                    AddClauseN(back);
                    return v;
                }
                case ExprKind.Lt:
                case ExprKind.Le:
                case ExprKind.Gt:
                case ExprKind.Ge:
                    return EncodeLinearComparison(e.Kind, e.Args[0], e.Args[1]);
                case ExprKind.HeldExactly:
                    // Replace non-top-level HeldExactly with True so range violations in
                    // not(and(inRange, HeldExactly(e))) are found in microseconds; UNSAT falls back to Z3.
                    _hasUnderApproxHeldExactly = true;
                    return TrueLit;
                default:
                    _bailout = true;
                    return TrueLit;
            }
        }

        private int EncodeLinearEq(Expr lhs, Expr rhs)
        {
            var le = EncodeLinearComparison(ExprKind.Le, lhs, rhs);
            if (_bailout) return TrueLit;
            if (le == FalseLit) return FalseLit;
            var ge = EncodeLinearComparison(ExprKind.Ge, lhs, rhs);
            if (_bailout) return TrueLit;
            if (ge == FalseLit) return FalseLit;
            if (le == TrueLit) return ge;
            if (ge == TrueLit) return le;
            var v = ++_boolVarCount;
            AddClause2(-v, le);
            AddClause2(-v, ge);
            AddClause3(-le, -ge, v);
            return v;
        }

        private int EncodeLinearComparison(ExprKind op, Expr lhs, Expr rhs)
        {
            var terms = new SmallLinearTerms();
            var constant = BigRational.Zero;
            if (!AccumulateLinear(lhs, BigRational.One, ref terms, ref constant)
                || !AccumulateLinear(rhs, BigRational.MinusOne, ref terms, ref constant))
            {
                _bailout = true;
                return TrueLit;
            }
            return RegisterLinearConstraint(op, ref terms, constant);
        }

        private int RegisterLinearConstraint(ExprKind op, ref SmallLinearTerms terms, BigRational constant)
        {
            if (terms.Count == 0)
            {
                var holds = op switch
                {
                    ExprKind.Lt => constant.Sign < 0,
                    ExprKind.Le => constant.Sign <= 0,
                    ExprKind.Gt => constant.Sign > 0,
                    _ => constant.Sign >= 0,
                };
                return holds ? TrueLit : FalseLit;
            }

            var rhsVal = -constant;
            terms.SortAndCanonicalize(ref rhsVal, ref op, _arithIsInt!, out var allInt);
            ComputeBounds(op, rhsVal, allInt, out var isUpper, out var bound, out var compIsUpper, out var compBound);

            var satVar = ++_boolVarCount;
            (_pendingAtoms ??= new List<PendingAtom>(8)).Add(
                new PendingAtom(satVar, terms.ToArray(), isUpper, bound, compIsUpper, compBound));
            return satVar;
        }

        private static void ComputeBounds(
            ExprKind op,
            BigRational rhsVal,
            bool allInt,
            out bool isUpper,
            out DeltaRational bound,
            out bool compIsUpper,
            out DeltaRational compBound)
        {
            // Integer tightening: if sum(c_i * x_i) is guaranteed integer:
            //   sum < rhs  <==> sum <= ceil(rhs) - 1
            //   sum > rhs  <==> sum >= floor(rhs) + 1
            //   sum <= rhs <==> sum <= floor(rhs)
            //   sum >= rhs <==> sum >= ceil(rhs)
            if (allInt)
            {
                switch (op)
                {
                    case ExprKind.Le:
                    {
                        var fl = rhsVal.FloorRational();
                        isUpper = true;
                        bound = new DeltaRational(fl);
                        compIsUpper = false;
                        compBound = new DeltaRational(fl + BigRational.One);
                        break;
                    }
                    case ExprKind.Lt:
                    {
                        var upperInt = rhsVal.CeilingRational() - BigRational.One;
                        isUpper = true;
                        bound = new DeltaRational(upperInt);
                        compIsUpper = false;
                        compBound = new DeltaRational(upperInt + BigRational.One);
                        break;
                    }
                    case ExprKind.Ge:
                    {
                        var cl = rhsVal.CeilingRational();
                        isUpper = false;
                        bound = new DeltaRational(cl);
                        compIsUpper = true;
                        compBound = new DeltaRational(cl - BigRational.One);
                        break;
                    }
                    default: // Gt
                    {
                        var lowerInt = rhsVal.FloorRational() + BigRational.One;
                        isUpper = false;
                        bound = new DeltaRational(lowerInt);
                        compIsUpper = true;
                        compBound = new DeltaRational(lowerInt - BigRational.One);
                        break;
                    }
                }
            }
            else
            {
                switch (op)
                {
                    case ExprKind.Le:
                        isUpper = true;
                        bound = new DeltaRational(rhsVal);
                        compIsUpper = false;
                        compBound = DeltaRational.StrictLower(rhsVal);
                        break;
                    case ExprKind.Lt:
                        isUpper = true;
                        bound = DeltaRational.StrictUpper(rhsVal);
                        compIsUpper = false;
                        compBound = new DeltaRational(rhsVal);
                        break;
                    case ExprKind.Ge:
                        isUpper = false;
                        bound = new DeltaRational(rhsVal);
                        compIsUpper = true;
                        compBound = DeltaRational.StrictUpper(rhsVal);
                        break;
                    default: // Gt
                        isUpper = false;
                        bound = DeltaRational.StrictLower(rhsVal);
                        compIsUpper = true;
                        compBound = new DeltaRational(rhsVal);
                        break;
                }
            }
        }

        private bool AccumulateLinear(Expr expr, BigRational scale, ref SmallLinearTerms coeffs, ref BigRational constant)
        {
            if (scale.IsZero) return true;
            switch (expr.Kind)
            {
                case ExprKind.IntNum:
                    constant += scale * ((IntNum)expr).Value;
                    return true;
                case ExprKind.RatNum:
                    constant += scale * ((RatNum)expr).Value;
                    return true;
                case ExprKind.Const:
                    if (_exprToArithVar is null || !_exprToArithVar.TryGetValue(expr.Id, out var cv)) return false;
                    coeffs.Add(cv, scale);
                    return true;
                case ExprKind.App:
                    if (_appToArithVar is null || !_appToArithVar.TryGetValue(expr.Id, out var av)) return false;
                    coeffs.Add(av, scale);
                    return true;
                case ExprKind.Int2Real:
                    return AccumulateLinear(expr.Args[0], scale, ref coeffs, ref constant);
                case ExprKind.UnaryMinus:
                    return AccumulateLinear(expr.Args[0], -scale, ref coeffs, ref constant);
                case ExprKind.Add:
                    for (var i = 0; i < expr.Args.Length; i++)
                        if (!AccumulateLinear(expr.Args[i], scale, ref coeffs, ref constant)) return false;
                    return true;
                case ExprKind.Sub:
                    if (expr.Args.Length == 0) return false;
                    if (!AccumulateLinear(expr.Args[0], scale, ref coeffs, ref constant)) return false;
                    for (var i = 1; i < expr.Args.Length; i++)
                        if (!AccumulateLinear(expr.Args[i], -scale, ref coeffs, ref constant)) return false;
                    return true;
                case ExprKind.Mul:
                {
                    var factor = scale;
                    Expr? nonConst = null;
                    for (var i = 0; i < expr.Args.Length; i++)
                    {
                        if (TryEvalConstantArith(expr.Args[i], out var cval))
                            factor *= cval;
                        else if (nonConst is null)
                            nonConst = expr.Args[i];
                        else
                            return false;
                    }
                    if (nonConst is null)
                    {
                        constant += factor;
                        return true;
                    }
                    return AccumulateLinear(nonConst, factor, ref coeffs, ref constant);
                }
                case ExprKind.Div when expr.IsReal:
                {
                    if (!TryEvalConstantArith(expr.Args[1], out var divVal) || divVal.IsZero)
                        return false;
                    return AccumulateLinear(expr.Args[0], scale / divVal, ref coeffs, ref constant);
                }
                case ExprKind.Ite:
                {
                    _iteToArithVar ??= new Dictionary<uint, int>(4);
                    if (!_iteToArithVar.TryGetValue(expr.Id, out var iteVar))
                    {
                        iteVar = AllocateArithVar(isInt: expr.IsInt || expr.Sort is UninterpretedSort);
                        _iteToArithVar[expr.Id] = iteVar;

                        // Lift directly into binary implications (no extra Tseitin eq vars needed):
                        // cond => (iteVar <= thenExpr) & (iteVar >= thenExpr)
                        // !cond => (iteVar <= elseExpr) & (iteVar >= elseExpr)
                        var condLit = EncodeBool(expr.Args[0]);
                        if (_bailout) return false;
                        if (condLit != FalseLit)
                        {
                            EmitImpliedVarEqualsExpr(Neg(condLit), iteVar, expr.Args[1]);
                            if (_bailout) return false;
                        }
                        if (condLit != TrueLit)
                        {
                            EmitImpliedVarEqualsExpr(condLit, iteVar, expr.Args[2]);
                            if (_bailout) return false;
                        }
                    }
                    coeffs.Add(iteVar, scale);
                    return true;
                }
                default:
                    return false;
            }
        }

        private void EmitImpliedVarEqualsExpr(int guardLit, int varId, Expr target)
        {
            var terms = new SmallLinearTerms();
            terms.Add(varId, BigRational.One);
            var constant = BigRational.Zero;
            if (!AccumulateLinear(target, BigRational.MinusOne, ref terms, ref constant))
            {
                _bailout = true;
                return;
            }
            if (terms.Count == 0)
            {
                if (!constant.IsZero) AddClause1(guardLit);
                return;
            }

            // Canonicalize once and emit both <= and >= sharing the exact same term array!
            var rhsVal = -constant;
            var opLe = ExprKind.Le;
            terms.SortAndCanonicalize(ref rhsVal, ref opLe, _arithIsInt!, out var allInt);
            var opGe = opLe == ExprKind.Le ? ExprKind.Ge : ExprKind.Le;

            if (allInt && !rhsVal.IsInteger)
            {
                AddClause1(guardLit);
                return;
            }

            var termArray = terms.ToArray();
            ComputeBounds(opLe, rhsVal, allInt, out var u1, out var b1, out var cu1, out var cb1);
            var leVar = ++_boolVarCount;
            (_pendingAtoms ??= new List<PendingAtom>(8)).Add(new PendingAtom(leVar, termArray, u1, b1, cu1, cb1));

            ComputeBounds(opGe, rhsVal, allInt, out var u2, out var b2, out var cu2, out var cb2);
            var geVar = ++_boolVarCount;
            _pendingAtoms.Add(new PendingAtom(geVar, termArray, u2, b2, cu2, cb2));

            AddClause2(guardLit, leVar);
            AddClause2(guardLit, geVar);
        }

        private static bool TryEvalConstantArith(Expr e, out BigRational val)
        {
            switch (e.Kind)
            {
                case ExprKind.IntNum: val = ((IntNum)e).Value; return true;
                case ExprKind.RatNum: val = ((RatNum)e).Value; return true;
                case ExprKind.Int2Real: return TryEvalConstantArith(e.Args[0], out val);
                case ExprKind.UnaryMinus:
                    if (TryEvalConstantArith(e.Args[0], out var u)) { val = -u; return true; }
                    break;
                case ExprKind.Add:
                {
                    var s = BigRational.Zero;
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        if (!TryEvalConstantArith(e.Args[i], out var a)) { val = BigRational.Zero; return false; }
                        s += a;
                    }
                    val = s;
                    return true;
                }
                case ExprKind.Sub when e.Args.Length > 0:
                {
                    if (!TryEvalConstantArith(e.Args[0], out var s)) { val = BigRational.Zero; return false; }
                    for (var i = 1; i < e.Args.Length; i++)
                    {
                        if (!TryEvalConstantArith(e.Args[i], out var a)) { val = BigRational.Zero; return false; }
                        s -= a;
                    }
                    val = s;
                    return true;
                }
                case ExprKind.Mul:
                {
                    var p = BigRational.One;
                    for (var i = 0; i < e.Args.Length; i++)
                    {
                        if (!TryEvalConstantArith(e.Args[i], out var a)) { val = BigRational.Zero; return false; }
                        p *= a;
                    }
                    val = p;
                    return true;
                }
                case ExprKind.Div when e.IsReal:
                {
                    if (TryEvalConstantArith(e.Args[0], out var l) && TryEvalConstantArith(e.Args[1], out var r) && !r.IsZero)
                    {
                        val = l / r;
                        return true;
                    }
                    break;
                }
            }
            val = BigRational.Zero;
            return false;
        }

        private SmtWorkerResponse? BuildVerifiedSatResponse(bool[]? boolModel, BigRational[]? arithModel)
        {
            var eval = new DirectModelEvaluator(
                null, null,
                _exprToBoolVar, _exprToArithVar,
                _appToBoolVar, _appToArithVar,
                boolModel, arithModel);

            // Mandatory soundness gate: every original top-level assertion MUST evaluate to true!
            for (var i = 0; i < _originalAssertions.Count; i++)
            {
                if (eval.EvalBool(_originalAssertions[i]) != true)
                {
                    InternalSolverStats.RecordFallbackOther();
                    return null;
                }
            }
            // Also verify every positive HeldExactly term evaluates to an exact C# decimal!
            if (_positiveHeldExactly is not null)
            {
                for (var i = 0; i < _positiveHeldExactly.Count; i++)
                {
                    var v = eval.EvalArith(_positiveHeldExactly[i]);
                    if (v is null || !v.Value.IsExactDecimal())
                    {
                        InternalSolverStats.RecordFallbackOther();
                        return null;
                    }
                }
            }

            return FinishSatResponse(eval);
        }

        private SmtWorkerResponse? FinishSatResponse(DirectModelEvaluator eval)
        {
            Dictionary<string, string> evalDict;
            if (_evaluations.Count == 0)
            {
                evalDict = EmptyEvalDict;
            }
            else
            {
                evalDict = new Dictionary<string, string>(_evaluations.Count, StringComparer.Ordinal);
                for (var i = 0; i < _evaluations.Count; i++)
                {
                    var expr = _evaluations[i];
                    var key = expr.ToString();
                    if (evalDict.ContainsKey(key)) continue;
                    var rendered = eval.EvalToString(expr);
                    if (rendered is null)
                    {
                        InternalSolverStats.RecordFallbackOther();
                        return null;
                    }
                    evalDict[key] = rendered;
                }
            }

            IReadOnlyList<SmtModelBinding> bindings;
            if (_needBindings)
            {
                if (_allConsts is null)
                    CollectAllConstsForBindings();

                if (_allConsts!.Count == 0)
                {
                    bindings = Array.Empty<SmtModelBinding>();
                }
                else
                {
                    var list = new List<SmtModelBinding>(_allConsts.Count);
                    foreach (var (name, c) in _allConsts)
                    {
                        var rendered = eval.EvalToString(c);
                        if (rendered is null)
                        {
                            InternalSolverStats.RecordFallbackOther();
                            return null;
                        }
                        list.Add(new SmtModelBinding(name, rendered, false));
                    }
                    bindings = list;
                }
            }
            else
            {
                bindings = Array.Empty<SmtModelBinding>();
            }

            InternalSolverStats.RecordSat();
            return new SmtWorkerResponse(
                Status.SATISFIABLE,
                null,
                evalDict,
                bindings,
                Array.Empty<string>(),
                Array.Empty<string>());
        }

        private static SmtWorkerResponse UnsatResponse()
        {
            InternalSolverStats.RecordUnsat();
            return SharedUnsatResponse;
        }

        private static SmtWorkerResponse? FallbackFeature()
        {
            InternalSolverStats.RecordFallbackFeature();
            return null;
        }

        private SmtWorkerResponse? Fallback()
        {
            if (_budgetHit) InternalSolverStats.RecordFallbackBudget();
            else InternalSolverStats.RecordFallbackOther();
            return null;
        }

        private sealed class DpllEngine
        {
            private readonly int _varCount;
            private readonly int _primaryBoolVarCount;
            private readonly List<int>? _unitClauses;
            private readonly List<(int A, int B)>? _binaryClauses;
            private readonly List<int[]>? _longClauses;
            private readonly LinearSimplex? _simplex;
            private readonly LinearBound[]? _bounds;
            private readonly int[]? _varToBoundIdx;
            private readonly CancellationToken _ct;

            // Assignment: 0 = unassigned, 1 = true, -1 = false.
            private readonly sbyte[] _assign;
            private readonly List<int> _trail;

            private int _decisions;
            private int _conflicts;
            private bool _anyUnknown;
            private bool _hitBudget;
            private BigRational[]? _solutionArith;

            public DpllEngine(
                int varCount,
                int primaryBoolVarCount,
                List<int>? unitClauses,
                List<(int A, int B)>? binaryClauses,
                List<int[]>? longClauses,
                LinearSimplex? simplex,
                LinearBound[]? bounds,
                int[]? varToBoundIdx,
                CancellationToken ct)
            {
                _varCount = varCount;
                _primaryBoolVarCount = primaryBoolVarCount;
                _unitClauses = unitClauses;
                _binaryClauses = binaryClauses;
                _longClauses = longClauses;
                _simplex = simplex;
                _bounds = bounds;
                _varToBoundIdx = varToBoundIdx;
                _ct = ct;
                _assign = new sbyte[varCount + 1];
                _trail = new List<int>(varCount);
            }

            public (Status Status, bool[]? BoolModel, BigRational[]? ArithModel, bool HitBudget) Solve(int maxDecisions, int maxConflicts)
            {
                // Assert all root unit clauses once; they stay fixed for the entire search.
                if (_unitClauses is not null)
                {
                    for (var i = 0; i < _unitClauses.Count; i++)
                    {
                        if (!Assign(_unitClauses[i]))
                            return (Status.UNSATISFIABLE, null, null, false);
                    }
                }

                var ok = Search(maxDecisions, maxConflicts);
                if (ok)
                {
                    var bools = new bool[_varCount + 1];
                    for (var v = 1; v <= _varCount; v++)
                        bools[v] = _assign[v] == 1;
                    return (Status.SATISFIABLE, bools, _solutionArith, false);
                }
                if (_anyUnknown || _hitBudget)
                    return (Status.UNKNOWN, null, null, _hitBudget);
                return (Status.UNSATISFIABLE, null, null, false);
            }

            private bool Search(int maxDecisions, int maxConflicts)
            {
                _ct.ThrowIfCancellationRequested();
                if (!Propagate())
                {
                    _conflicts++;
                    if (_conflicts > maxConflicts) _hitBudget = true;
                    return false;
                }

                // Check linear relaxation on current partial assignment to prune dead branches early.
                if (_simplex is not null)
                {
                    var rel = _simplex.CheckRelaxation();
                    if (rel == SimplexStatus.Unsat)
                    {
                        _conflicts++;
                        if (_conflicts > maxConflicts) _hitBudget = true;
                        return false;
                    }
                    if (rel == SimplexStatus.Unknown)
                    {
                        _anyUnknown = true;
                        _hitBudget = true;
                        return false;
                    }
                }

                // Pick next unassigned variable appearing in an unsatisfied clause.
                var branchLit = PickBranchLiteral();
                if (branchLit == 0)
                {
                    // All clauses satisfied! Run full integer/decimal check.
                    if (_simplex is null)
                    {
                        _solutionArith = null;
                        return true;
                    }
                    var full = _simplex.CheckFull(out _solutionArith);
                    if (full == SimplexStatus.Sat) return true;
                    if (full == SimplexStatus.Unknown) _anyUnknown = true;
                    return false;
                }

                if (++_decisions > maxDecisions)
                {
                    _hitBudget = true;
                    return false;
                }

                // Try branchLit, then -branchLit.
                var mark = _trail.Count;
                _simplex?.Push();
                if (Assign(branchLit) && Search(maxDecisions, maxConflicts))
                    return true;
                _simplex?.Pop();
                UndoTo(mark);
                if (_hitBudget) return false;

                _simplex?.Push();
                if (Assign(-branchLit) && Search(maxDecisions, maxConflicts))
                    return true;
                _simplex?.Pop();
                UndoTo(mark);
                return false;
            }

            private bool Propagate()
            {
                bool changed;
                do
                {
                    changed = false;
                    if (_binaryClauses is not null)
                    {
                        var binSpan = CollectionsMarshal.AsSpan(_binaryClauses);
                        for (var i = 0; i < binSpan.Length; i++)
                        {
                            var (a, b) = binSpan[i];
                            var va = EvalLit(a);
                            if (va == 1) continue;
                            var vb = EvalLit(b);
                            if (vb == 1) continue;
                            if (va == -1 && vb == -1) return false;
                            if (va == -1)
                            {
                                if (!Assign(b)) return false;
                                changed = true;
                            }
                            else if (vb == -1)
                            {
                                if (!Assign(a)) return false;
                                changed = true;
                            }
                        }
                    }

                    if (_longClauses is not null)
                    {
                        for (var i = 0; i < _longClauses.Count; i++)
                        {
                            var clause = _longClauses[i];
                            var sat = false;
                            var unassignedCount = 0;
                            var lastUnassigned = 0;
                            for (var j = 0; j < clause.Length; j++)
                            {
                                var lit = clause[j];
                                var val = EvalLit(lit);
                                if (val == 1) { sat = true; break; }
                                if (val == 0) { unassignedCount++; lastUnassigned = lit; }
                            }
                            if (sat) continue;
                            if (unassignedCount == 0) return false;
                            if (unassignedCount == 1)
                            {
                                if (!Assign(lastUnassigned)) return false;
                                changed = true;
                            }
                        }
                    }
                } while (changed);
                return true;
            }

            private int PickBranchLiteral()
            {
                // Prefer primary Boolean variables (original bool consts and UF recognizers) over
                // Tseitin auxiliaries so union/enum case splits collapse nested ITEs immediately.
                var fallbackLit = 0;
                if (_binaryClauses is not null)
                {
                    var binSpan = CollectionsMarshal.AsSpan(_binaryClauses);
                    for (var i = 0; i < binSpan.Length; i++)
                    {
                        var (a, b) = binSpan[i];
                        if (EvalLit(a) == 0 && EvalLit(b) == 0)
                        {
                            if (_primaryBoolVarCount > 0)
                            {
                                if (Math.Abs(a) <= _primaryBoolVarCount) return a;
                                if (Math.Abs(b) <= _primaryBoolVarCount) return b;
                            }
                            if (fallbackLit == 0)
                                fallbackLit = a;
                            if (_primaryBoolVarCount == 0)
                                return fallbackLit;
                        }
                    }
                }

                if (_longClauses is null) return fallbackLit;

                var bestLen = int.MaxValue;
                var bestLit = 0;
                var bestPrimaryLen = int.MaxValue;
                var bestPrimaryLit = 0;
                for (var i = 0; i < _longClauses.Count; i++)
                {
                    var clause = _longClauses[i];
                    var sat = false;
                    var unassigned = 0;
                    var first = 0;
                    var firstPrimary = 0;
                    for (var j = 0; j < clause.Length; j++)
                    {
                        var lit = clause[j];
                        var v = EvalLit(lit);
                        if (v == 1) { sat = true; break; }
                        if (v == 0)
                        {
                            if (first == 0) first = lit;
                            if (firstPrimary == 0 && Math.Abs(lit) <= _primaryBoolVarCount) firstPrimary = lit;
                            unassigned++;
                        }
                    }
                    if (!sat && unassigned > 0)
                    {
                        if (firstPrimary != 0 && unassigned < bestPrimaryLen)
                        {
                            bestPrimaryLen = unassigned;
                            bestPrimaryLit = firstPrimary;
                            if (bestPrimaryLen == 2) return bestPrimaryLit;
                        }
                        if (unassigned < bestLen)
                        {
                            bestLen = unassigned;
                            bestLit = first;
                        }
                    }
                }
                if (bestPrimaryLit != 0) return bestPrimaryLit;
                return fallbackLit != 0 ? fallbackLit : bestLit;
            }

            private bool Assign(int lit)
            {
                var v = lit > 0 ? lit : -lit;
                var sign = (sbyte)(lit > 0 ? 1 : -1);
                var prev = _assign[v];
                if (prev != 0) return prev == sign;
                _assign[v] = sign;
                _trail.Add(v);
                if (_simplex is not null)
                {
                    var bIdx = _varToBoundIdx![v];
                    if (bIdx >= 0)
                    {
                        var b = _bounds![bIdx];
                        return lit > 0
                            ? _simplex.AssertBound(b.SlackVar, b.IsUpper, b.Bound)
                            : _simplex.AssertBound(b.SlackVar, b.CompIsUpper, b.CompBound);
                    }
                }
                return true;
            }

            private void UndoTo(int mark)
            {
                for (var i = _trail.Count - 1; i >= mark; i--)
                    _assign[_trail[i]] = 0;
                _trail.RemoveRange(mark, _trail.Count - mark);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private sbyte EvalLit(int lit)
            {
                var v = _assign[lit > 0 ? lit : -lit];
                return lit > 0 ? v : (sbyte)-v;
            }
        }

        private sealed class DirectModelEvaluator
        {
            private readonly Dictionary<uint, bool>? _unitBools;
            private readonly Dictionary<uint, BigRational>? _unitArith;
            private readonly Dictionary<uint, int>? _exprToBool;
            private readonly Dictionary<uint, int>? _exprToArith;
            private readonly Dictionary<uint, int>? _appToBool;
            private readonly Dictionary<uint, int>? _appToArith;
            private readonly bool[]? _boolModel;
            private readonly BigRational[]? _arithModel;

            // Terms share their parts: a `match` arm that binds its subject uses the subject twice. So each part is
            // evaluated once, or the work doubles with each level of such a `match`.
            private readonly Dictionary<uint, bool?> _bools = [];
            private readonly Dictionary<uint, BigRational?> _ariths = [];

            public DirectModelEvaluator(
                Dictionary<uint, bool>? unitBools,
                Dictionary<uint, BigRational>? unitArith,
                Dictionary<uint, int>? exprToBool,
                Dictionary<uint, int>? exprToArith,
                Dictionary<uint, int>? appToBool,
                Dictionary<uint, int>? appToArith,
                bool[]? boolModel,
                BigRational[]? arithModel)
            {
                _unitBools = unitBools;
                _unitArith = unitArith;
                _exprToBool = exprToBool;
                _exprToArith = exprToArith;
                _appToBool = appToBool;
                _appToArith = appToArith;
                _boolModel = boolModel;
                _arithModel = arithModel;
            }

            public string? EvalToString(Expr e)
            {
                if (e.IsBool)
                    return EvalBool(e) is { } b ? (b ? "true" : "false") : null;
                if (e.IsInt || e.IsReal)
                    return EvalArith(e) is { } r ? r.ToModelString() : null;
                if (e.Sort is UninterpretedSort u)
                {
                    var id = EvalArith(e) ?? BigRational.Zero;
                    if (id.TryGetInt64(out var small))
                        return string.Create(CultureInfo.InvariantCulture, $"{u.Name.Name}!val!{small}");
                    return $"{u.Name.Name}!val!{id.Floor().ToString(CultureInfo.InvariantCulture)}";
                }
                return null;
            }

            public bool? EvalBool(Expr e)
            {
                if (e.Args.Length == 0) return ComputeBool(e);
                if (!_bools.TryGetValue(e.Id, out var value))
                    _bools[e.Id] = value = ComputeBool(e);
                return value;
            }

            public BigRational? EvalArith(Expr e)
            {
                if (e.Args.Length == 0) return ComputeArith(e);
                if (!_ariths.TryGetValue(e.Id, out var value))
                    _ariths[e.Id] = value = ComputeArith(e);
                return value;
            }

            private bool? ComputeBool(Expr e)
            {
                switch (e.Kind)
                {
                    case ExprKind.True: return true;
                    case ExprKind.False: return false;
                    case ExprKind.Const:
                        if (_unitBools is not null)
                            return _unitBools.TryGetValue(e.Id, out var ub) && ub;
                        if (_exprToBool is not null && _boolModel is not null && _exprToBool.TryGetValue(e.Id, out var bv))
                            return _boolModel[bv];
                        return false;
                    case ExprKind.App:
                        if (_appToBool is not null && _boolModel is not null && _appToBool.TryGetValue(e.Id, out var abv))
                            return _boolModel[abv];
                        return null;
                    case ExprKind.Not:
                        return EvalBool(e.Args[0]) is { } nb ? !nb : null;
                    case ExprKind.And:
                        for (var i = 0; i < e.Args.Length; i++)
                        {
                            var v = EvalBool(e.Args[i]);
                            if (v is null) return null;
                            if (!v.Value) return false;
                        }
                        return true;
                    case ExprKind.Or:
                        for (var i = 0; i < e.Args.Length; i++)
                        {
                            var v = EvalBool(e.Args[i]);
                            if (v is null) return null;
                            if (v.Value) return true;
                        }
                        return false;
                    case ExprKind.Implies:
                    {
                        var l = EvalBool(e.Args[0]);
                        var r = EvalBool(e.Args[1]);
                        return l is not null && r is not null ? (!l.Value || r.Value) : null;
                    }
                    case ExprKind.Iff:
                    case ExprKind.Eq when e.Args[0].IsBool:
                    {
                        var l = EvalBool(e.Args[0]);
                        var r = EvalBool(e.Args[1]);
                        return l is not null && r is not null ? l.Value == r.Value : null;
                    }
                    case ExprKind.Eq:
                    {
                        var l = EvalArith(e.Args[0]);
                        var r = EvalArith(e.Args[1]);
                        return l is not null && r is not null ? l.Value == r.Value : null;
                    }
                    case ExprKind.Distinct:
                    {
                        if (e.Args.Length <= 1) return true;
                        if (e.Args[0].IsBool)
                        {
                            var seen = new HashSet<bool>();
                            for (var i = 0; i < e.Args.Length; i++)
                            {
                                var v = EvalBool(e.Args[i]);
                                if (v is null) return null;
                                if (!seen.Add(v.Value)) return false;
                            }
                            return true;
                        }
                        var seenArith = new HashSet<BigRational>();
                        for (var i = 0; i < e.Args.Length; i++)
                        {
                            var v = EvalArith(e.Args[i]);
                            if (v is null) return null;
                            if (!seenArith.Add(v.Value)) return false;
                        }
                        return true;
                    }
                    case ExprKind.Lt:
                    case ExprKind.Le:
                    case ExprKind.Gt:
                    case ExprKind.Ge:
                    {
                        var l = EvalArith(e.Args[0]);
                        var r = EvalArith(e.Args[1]);
                        if (l is null || r is null) return null;
                        return e.Kind switch
                        {
                            ExprKind.Lt => l.Value < r.Value,
                            ExprKind.Le => l.Value <= r.Value,
                            ExprKind.Gt => l.Value > r.Value,
                            _ => l.Value >= r.Value,
                        };
                    }
                    case ExprKind.Ite:
                    {
                        var c = EvalBool(e.Args[0]);
                        if (c is null) return null;
                        return c.Value ? EvalBool(e.Args[1]) : EvalBool(e.Args[2]);
                    }
                    case ExprKind.HeldExactly:
                    {
                        var v = EvalArith(e.Args[0]);
                        return v is not null ? v.Value.IsExactDecimal() : null;
                    }
                    default:
                        return null;
                }
            }

            private BigRational? ComputeArith(Expr e)
            {
                switch (e.Kind)
                {
                    case ExprKind.IntNum: return ((IntNum)e).Value;
                    case ExprKind.RatNum: return ((RatNum)e).Value;
                    case ExprKind.Const:
                        if (_unitArith is not null)
                            return _unitArith.TryGetValue(e.Id, out var ua) ? ua : BigRational.Zero;
                        if (_exprToArith is not null && _exprToArith.TryGetValue(e.Id, out var av))
                            return _arithModel is not null && av < _arithModel.Length ? _arithModel[av] : BigRational.Zero;
                        return BigRational.Zero;
                    case ExprKind.App:
                        if (_appToArith is not null && _appToArith.TryGetValue(e.Id, out var aav))
                            return _arithModel is not null && aav < _arithModel.Length ? _arithModel[aav] : BigRational.Zero;
                        return null;
                    case ExprKind.Int2Real:
                        return EvalArith(e.Args[0]);
                    case ExprKind.UnaryMinus:
                        return EvalArith(e.Args[0]) is { } u ? -u : null;
                    case ExprKind.Add:
                    {
                        var sum = BigRational.Zero;
                        for (var i = 0; i < e.Args.Length; i++)
                        {
                            var v = EvalArith(e.Args[i]);
                            if (v is null) return null;
                            sum += v.Value;
                        }
                        return sum;
                    }
                    case ExprKind.Sub:
                    {
                        var acc = EvalArith(e.Args[0]);
                        if (acc is null) return null;
                        for (var i = 1; i < e.Args.Length; i++)
                        {
                            var v = EvalArith(e.Args[i]);
                            if (v is null) return null;
                            acc = acc.Value - v.Value;
                        }
                        return acc;
                    }
                    case ExprKind.Mul:
                    {
                        var prod = BigRational.One;
                        for (var i = 0; i < e.Args.Length; i++)
                        {
                            var v = EvalArith(e.Args[i]);
                            if (v is null) return null;
                            prod *= v.Value;
                        }
                        return prod;
                    }
                    case ExprKind.Div when e.IsReal:
                    {
                        var l = EvalArith(e.Args[0]);
                        var r = EvalArith(e.Args[1]);
                        if (l is null || r is null || r.Value.IsZero) return null;
                        return l.Value / r.Value;
                    }
                    case ExprKind.Ite:
                    {
                        var c = EvalBool(e.Args[0]);
                        if (c is null) return null;
                        return c.Value ? EvalArith(e.Args[1]) : EvalArith(e.Args[2]);
                    }
                    default:
                        return null;
                }
            }
        }
    }
}
