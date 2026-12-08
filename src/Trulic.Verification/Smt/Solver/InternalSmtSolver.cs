using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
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

    public static long InternalSat => Volatile.Read(ref _internalSat);
    public static long InternalUnsat => Volatile.Read(ref _internalUnsat);
    public static long FallbackByFeature => Volatile.Read(ref _fallbackByFeature);
    public static long FallbackByBudget => Volatile.Read(ref _fallbackByBudget);
    public static long FallbackByOther => Volatile.Read(ref _fallbackByOther);

    public static void Reset()
    {
        Volatile.Write(ref _internalSat, 0);
        Volatile.Write(ref _internalUnsat, 0);
        Volatile.Write(ref _fallbackByFeature, 0);
        Volatile.Write(ref _fallbackByBudget, 0);
        Volatile.Write(ref _fallbackByOther, 0);
    }

    internal static void RecordSat() => Interlocked.Increment(ref _internalSat);
    internal static void RecordUnsat() => Interlocked.Increment(ref _internalUnsat);
    internal static void RecordFallbackFeature() => Interlocked.Increment(ref _fallbackByFeature);
    internal static void RecordFallbackBudget() => Interlocked.Increment(ref _fallbackByBudget);
    internal static void RecordFallbackOther() => Interlocked.Increment(ref _fallbackByOther);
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

        var runner = new SolveSession(assertions, evaluations, needBindings, cancellationToken);
        return runner.Run();
    }

    private sealed class SolveSession
    {
        private readonly IReadOnlyList<BoolExpr> _originalAssertions;
        private readonly IReadOnlyList<Expr> _evaluations;
        private readonly bool _needBindings;
        private readonly CancellationToken _cancellationToken;

        // Top-level flattened conjuncts and positive HeldExactly terms.
        private readonly List<Expr> _conjuncts = new();
        private readonly List<Expr> _positiveHeldExactly = new();

        // Scalar variable tables:
        // Bool vars: 1-based SAT variable IDs (1.._boolVarCount).
        // Arith vars (Int, Real, and Int-encoded UninterpretedSort): 0-based indices (0.._arithVarCount-1).
        private int _boolVarCount;
        private readonly Dictionary<uint, int> _exprToBoolVar = new();
        private readonly Dictionary<string, int> _constNameToBoolVar = new(StringComparer.Ordinal);

        private int _arithVarCount;
        private readonly List<bool> _arithIsInt = new();
        private readonly List<bool> _arithIsDecimal = new();
        private readonly List<bool> _arithIsUninterp = new();
        private readonly List<string?> _arithUninterpSort = new();
        private readonly Dictionary<uint, int> _exprToArithVar = new();
        private readonly Dictionary<string, int> _constNameToArithVar = new(StringComparer.Ordinal);

        // Ackermannization map: canonical key of UF app -> scalar var (either bool var or arith var).
        private readonly Dictionary<uint, int> _appToBoolVar = new();
        private readonly Dictionary<uint, int> _appToArithVar = new();
        private readonly Dictionary<uint, List<(Expr App, Expr[] Args)>> _ufCallsByFunc = new();

        // Lifted ITEs: expr.Id -> arith var id (for Int/Real/Uninterp ITEs).
        private readonly Dictionary<uint, int> _iteToArithVar = new();
        private readonly List<Expr> _extraConstraints = new();

        // Arithmetic atoms mapped to SAT variables.
        // Positive literal +satVar => bound holds; negative literal -satVar => complementary bound holds.
        private readonly record struct LinearBound(
            int SlackVar,
            bool IsUpper,
            DeltaRational Bound,
            bool CompIsUpper,
            DeltaRational CompBound);

        private readonly Dictionary<int, LinearBound> _satVarToBound = new();
        private readonly List<(int SatVar, List<(int Var, BigRational Coeff)> Terms, bool IsUpper, DeltaRational Bound, bool CompIsUpper, DeltaRational CompBound)> _pendingAtoms = new();

        // CNF clauses: each clause is an array of signed literals (+v for true, -v for false).
        private readonly List<int[]> _clauses = new();

        // All constant declarations seen in assertions + evaluations (for Bindings & evaluation).
        private readonly Dictionary<string, Expr> _allConsts = new(StringComparer.Ordinal);

        // Unit substitutions collected in Tier 0.
        private readonly Dictionary<uint, bool> _unitBools = new();
        private readonly Dictionary<uint, BigRational> _unitArith = new();

        private bool _bailout;
        private bool _budgetHit;
        private bool _hasUnderApproxHeldExactly;

        public SolveSession(
            IReadOnlyList<BoolExpr> assertions,
            IReadOnlyList<Expr> evaluations,
            bool needBindings,
            CancellationToken cancellationToken)
        {
            _originalAssertions = assertions;
            _evaluations = evaluations;
            _needBindings = needBindings;
            _cancellationToken = cancellationToken;
        }

        public SmtWorkerResponse? Run()
        {
            // Step 1: Flatten top-level conjunctions and extract positive HeldExactly terms.
            for (var i = 0; i < _originalAssertions.Count; i++)
            {
                if (!FlattenTopLevel(_originalAssertions[i], positive: true))
                    return UnsatResponse();
            }

            // Step 2: Tier-0 Unit Substitution Fast Path (eliminates pinned table rows & trivial checks in ~1-2 us).
            var tier0 = TryUnitSubstitutionFastPath();
            if (tier0 is not null)
                return tier0;

            // Step 3: Collect constants & UF applications across conjuncts (+ HeldExactly terms).
            CollectSymbolsAndUfs();
            if (_bailout) return Fallback();

            // Step 4: Emit Ackermann congruence constraints for any UF called with >1 distinct argument tuple.
            EmitCongruenceConstraints();
            if (_bailout) return Fallback();

            // Step 5: Encode all conjuncts + congruence constraints into Tseitin CNF + linear atoms.
            for (var i = 0; i < _conjuncts.Count; i++)
            {
                var lit = EncodeBool(_conjuncts[i]);
                if (_bailout) return Fallback();
                if (lit == FalseLit) return _hasUnderApproxHeldExactly ? FallbackFeature() : UnsatResponse();
                if (lit != TrueLit) AddClause(lit);
            }
            for (var i = 0; i < _extraConstraints.Count; i++)
            {
                var lit = EncodeBool(_extraConstraints[i]);
                if (_bailout) return Fallback();
                if (lit == FalseLit) return _hasUnderApproxHeldExactly ? FallbackFeature() : UnsatResponse();
                if (lit != TrueLit) AddClause(lit);
            }
            if (_clauses.Count > MaxClauses)
            {
                _budgetHit = true;
                return Fallback();
            }

            // Mark variables whose HeldExactly must hold (direct Const or Ackermannized App).
            foreach (var decTerm in _positiveHeldExactly)
            {
                if (TryGetArithVarId(decTerm, out var vid))
                    _arithIsDecimal[vid] = true;
            }

            // Step 6: Build LinearSimplex (only if there are arithmetic atoms).
            LinearSimplex? simplex = null;
            if (_pendingAtoms.Count > 0)
            {
                simplex = new LinearSimplex(_arithVarCount, _arithIsInt.ToArray(), _arithIsDecimal.ToArray());
                foreach (var atom in _pendingAtoms)
                {
                    var span = atom.Terms.ToArray();
                    var varId = simplex.RegisterLinearExpr(span, out var scale);
                    if (scale == BigRational.One)
                    {
                        _satVarToBound[atom.SatVar] = new LinearBound(
                            varId, atom.IsUpper, atom.Bound, atom.CompIsUpper, atom.CompBound);
                    }
                    else
                    {
                        // Single variable with coeff != 1: scale the bounds directly!
                        var (isUpper, bound) = ScaleBound(atom.IsUpper, atom.Bound, scale);
                        var (cIsUpper, cBound) = ScaleBound(atom.CompIsUpper, atom.CompBound, scale);
                        _satVarToBound[atom.SatVar] = new LinearBound(varId, isUpper, bound, cIsUpper, cBound);
                    }
                }
            }

            // Step 7: Run DPLL(T) search!
            var dpll = new DpllEngine(_boolVarCount, _clauses, simplex, _satVarToBound, _cancellationToken);
            var (status, boolModel, arithModel, hitBudget) = dpll.Solve(MaxDecisions, MaxConflicts);
            if (status == Status.UNSATISFIABLE)
                return _hasUnderApproxHeldExactly ? FallbackFeature() : UnsatResponse();
            if (status != Status.SATISFIABLE)
            {
                if (hitBudget) _budgetHit = true;
                return Fallback();
            }

            // Step 8: Build & self-verify the concrete model against EVERY original assertion!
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
                        _positiveHeldExactly.Add(expr.Args[0]);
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
        /// Tier-0 fast path: extracts unit equalities (<c>x = c</c>, <c>b</c>, <c>not b</c>) and
        /// evaluates all remaining conjuncts by direct substitution. Solves pinned decision-table
        /// reachability rows and trivial constant/guard checks in ~1-2 microseconds.
        /// </summary>
        private SmtWorkerResponse? TryUnitSubstitutionFastPath()
        {
            if (_conjuncts.Count == 0 && _positiveHeldExactly.Count == 0)
            {
                return BuildFastSatResponse();
            }

            // Collect top-level unit assignments for Const nodes.
            for (var i = 0; i < _conjuncts.Count; i++)
            {
                var c = _conjuncts[i];
                if (c.Kind == ExprKind.Const && c.IsBool)
                {
                    if (_unitBools.TryGetValue(c.Id, out var prev) && !prev) return UnsatResponse();
                    _unitBools[c.Id] = true;
                }
                else if (c.Kind == ExprKind.Not && c.Args[0].Kind == ExprKind.Const && c.Args[0].IsBool)
                {
                    var id = c.Args[0].Id;
                    if (_unitBools.TryGetValue(id, out var prev) && prev) return UnsatResponse();
                    _unitBools[id] = false;
                }
                else if (c.Kind is ExprKind.Eq or ExprKind.Iff)
                {
                    if (!TryRecordUnitEq(c.Args[0], c.Args[1]))
                        return UnsatResponse();
                }
            }

            if (_unitBools.Count == 0 && _unitArith.Count == 0)
                return null;

            // Check if direct evaluation under unit assignments (defaulting unassigned vars to 0/false)
            // already decides SAT or UNSAT!
            var allTrue = true;
            for (var i = 0; i < _conjuncts.Count; i++)
            {
                var val = PartialEvalBool(_conjuncts[i]);
                if (val == false) return UnsatResponse();
                if (val is null) allTrue = false;
            }

            if (allTrue)
            {
                // Check positive HeldExactly terms under the same assignment.
                var decOk = true;
                for (var i = 0; i < _positiveHeldExactly.Count; i++)
                {
                    var v = PartialEvalArith(_positiveHeldExactly[i]);
                    if (v is null || !v.Value.IsExactDecimal()) { decOk = false; break; }
                }
                if (decOk)
                {
                    var resp = BuildFastSatResponse();
                    if (resp is not null) return resp;
                }
            }

            return null;
        }

        private bool TryRecordUnitEq(Expr a, Expr b)
        {
            if (a.Kind == ExprKind.Const && TryGetLiteralArith(b, out var valB))
            {
                if (_unitArith.TryGetValue(a.Id, out var prev) && prev != valB) return false;
                _unitArith[a.Id] = valB;
                return true;
            }
            if (b.Kind == ExprKind.Const && TryGetLiteralArith(a, out var valA))
            {
                if (_unitArith.TryGetValue(b.Id, out var prev) && prev != valA) return false;
                _unitArith[b.Id] = valA;
                return true;
            }
            if (a.Kind == ExprKind.Const && a.IsBool && (b.IsTrue || b.IsFalse))
            {
                var bv = b.IsTrue;
                if (_unitBools.TryGetValue(a.Id, out var prev) && prev != bv) return false;
                _unitBools[a.Id] = bv;
                return true;
            }
            if (b.Kind == ExprKind.Const && b.IsBool && (a.IsTrue || a.IsFalse))
            {
                var bv = a.IsTrue;
                if (_unitBools.TryGetValue(b.Id, out var prev) && prev != bv) return false;
                _unitBools[b.Id] = bv;
                return true;
            }
            return true;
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
                    return _unitBools.TryGetValue(e.Id, out var bv) ? bv : null;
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
                    return _unitArith.TryGetValue(e.Id, out var av) ? av : null;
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
            // Collect all constants from original assertions + evaluations for model valuation.
            var visited = new HashSet<uint>();
            var stack = new Stack<Expr>();
            void Scan(Expr root)
            {
                stack.Push(root);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    if (n.Id != 0 && !visited.Add(n.Id)) continue;
                    if (n.Kind == ExprKind.Const && n.FuncDecl.IsUninterpreted)
                        _allConsts.TryAdd(n.FuncDecl.Name.Name, n);
                    for (var i = 0; i < n.Args.Length; i++) stack.Push(n.Args[i]);
                }
            }
            for (var i = 0; i < _originalAssertions.Count; i++) Scan(_originalAssertions[i]);
            for (var i = 0; i < _evaluations.Count; i++) Scan(_evaluations[i]);

            // Validate ALL original assertions with unit values (defaulting free vars to 0 / false / val!0).
            var eval = new DirectModelEvaluator(_unitBools, _unitArith, null, null, null, null, null, null);
            for (var i = 0; i < _originalAssertions.Count; i++)
            {
                if (eval.EvalBool(_originalAssertions[i]) != true)
                    return null;
            }
            return FinishSatResponse(eval);
        }

        private void CollectSymbolsAndUfs()
        {
            var visited = new HashSet<uint>();
            var stack = new Stack<Expr>();
            var appByCanonicalKey = new Dictionary<string, Expr>(StringComparer.Ordinal);

            void Walk(Expr root)
            {
                stack.Push(root);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    if (n.Id != 0 && !visited.Add(n.Id)) continue;
                    if (n.Kind == ExprKind.Const && n.FuncDecl.IsUninterpreted)
                    {
                        _allConsts.TryAdd(n.FuncDecl.Name.Name, n);
                        EnsureConstVar(n);
                    }
                    else if (n.Kind == ExprKind.App && n.FuncDecl.IsUninterpreted)
                    {
                        var fnId = n.FuncDecl.Id;
                        if (!_ufCallsByFunc.TryGetValue(fnId, out var list))
                        {
                            list = new List<(Expr, Expr[])>();
                            _ufCallsByFunc[fnId] = list;
                        }
                        // Deduplicate identical syntactic applications (including FuncDecl.Id for overloaded names).
                        var key = $"{fnId}:{CanonicalAppKey(n)}";
                        if (!appByCanonicalKey.TryGetValue(key, out var canonical))
                        {
                            appByCanonicalKey[key] = n;
                            list.Add((n, n.Args));
                            EnsureAppVar(n);
                        }
                        else
                        {
                            // Alias this Expr.Id to the canonical app's scalar variable!
                            if (_appToBoolVar.TryGetValue(canonical.Id, out var bv))
                                _appToBoolVar[n.Id] = bv;
                            else if (_appToArithVar.TryGetValue(canonical.Id, out var av))
                                _appToArithVar[n.Id] = av;
                        }
                    }
                    for (var i = 0; i < n.Args.Length; i++)
                        stack.Push(n.Args[i]);
                }
            }

            for (var i = 0; i < _conjuncts.Count; i++) Walk(_conjuncts[i]);
            for (var i = 0; i < _positiveHeldExactly.Count; i++) Walk(_positiveHeldExactly[i]);
            for (var i = 0; i < _evaluations.Count; i++) Walk(_evaluations[i]);
        }

        private static string CanonicalAppKey(Expr app) => SmtLib2Emitter.EmitExpr(app);

        private void EnsureConstVar(Expr c)
        {
            var name = c.FuncDecl.Name.Name;
            if (c.IsBool)
            {
                if (!_constNameToBoolVar.TryGetValue(name, out var v))
                {
                    v = ++_boolVarCount;
                    _constNameToBoolVar[name] = v;
                }
                _exprToBoolVar[c.Id] = v;
            }
            else if (c.IsInt || c.IsReal || c.Sort is UninterpretedSort)
            {
                if (!_constNameToArithVar.TryGetValue(name, out var v))
                {
                    v = AllocateArithVar(isInt: c.IsInt || c.Sort is UninterpretedSort, isUninterp: c.Sort is UninterpretedSort, uninterpSort: c.Sort is UninterpretedSort ? c.Sort.Name.Name : null);
                    _constNameToArithVar[name] = v;
                }
                _exprToArithVar[c.Id] = v;
            }
            else
            {
                _bailout = true;
            }
        }

        private void EnsureAppVar(Expr app)
        {
            if (app.IsBool)
            {
                if (!_appToBoolVar.ContainsKey(app.Id))
                    _appToBoolVar[app.Id] = ++_boolVarCount;
            }
            else if (app.IsInt || app.IsReal || app.Sort is UninterpretedSort)
            {
                if (!_appToArithVar.ContainsKey(app.Id))
                    _appToArithVar[app.Id] = AllocateArithVar(
                        isInt: app.IsInt || app.Sort is UninterpretedSort,
                        isUninterp: app.Sort is UninterpretedSort,
                        uninterpSort: app.Sort is UninterpretedSort ? app.Sort.Name.Name : null);
            }
            else
            {
                _bailout = true;
            }
        }

        private int AllocateArithVar(bool isInt, bool isUninterp = false, string? uninterpSort = null)
        {
            var id = _arithVarCount++;
            _arithIsInt.Add(isInt);
            _arithIsDecimal.Add(false);
            _arithIsUninterp.Add(isUninterp);
            _arithUninterpSort.Add(uninterpSort);
            return id;
        }

        private void EmitCongruenceConstraints()
        {
            foreach (var (_, calls) in _ufCallsByFunc)
            {
                if (calls.Count <= 1) continue;
                if (calls.Count > MaxAckermannTuplesPerFunc)
                {
                    _bailout = true;
                    return;
                }
                for (var i = 0; i < calls.Count; i++)
                {
                    for (var j = i + 1; j < calls.Count; j++)
                    {
                        var (appA, argsA) = calls[i];
                        var (appB, argsB) = calls[j];
                        if (argsA.Length != argsB.Length) continue;
                        // (argA[0] == argB[0] && ...) => (appA == appB)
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
            if (e.Kind == ExprKind.Const && _exprToArithVar.TryGetValue(e.Id, out varId)) return true;
            if (e.Kind == ExprKind.App && _appToArithVar.TryGetValue(e.Id, out varId)) return true;
            varId = -1;
            return false;
        }

        private void AddClause(params int[] lits)
        {
            // Filter FalseLit and drop tautologies (TrueLit or x and -x).
            var filtered = new List<int>(lits.Length);
            for (var i = 0; i < lits.Length; i++)
            {
                var l = lits[i];
                if (l == TrueLit) return;
                if (l == FalseLit) continue;
                if (filtered.Contains(-l)) return;
                if (!filtered.Contains(l)) filtered.Add(l);
            }
            _clauses.Add(filtered.ToArray());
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
                    return _exprToBoolVar[e.Id];
                case ExprKind.App:
                    return _appToBoolVar[e.Id];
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
                    // v => kids[i]  (i.e. -v | kids[i])
                    for (var i = 0; i < kids.Count; i++) AddClause(-v, kids[i]);
                    // (kids[0] & ... & kids[k-1]) => v  (i.e. -kids[0] | ... | v)
                    var back = new int[kids.Count + 1];
                    for (var i = 0; i < kids.Count; i++) back[i] = -kids[i];
                    back[kids.Count] = v;
                    AddClause(back);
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
                    // kids[i] => v
                    for (var i = 0; i < kids.Count; i++) AddClause(-kids[i], v);
                    // v => (kids[0] | ... | kids[k-1])
                    var fwd = new int[kids.Count + 1];
                    for (var i = 0; i < kids.Count; i++) fwd[i] = kids[i];
                    fwd[kids.Count] = -v;
                    AddClause(fwd);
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
                    // v <=> (-a | b)
                    AddClause(-v, -a, b);
                    AddClause(a, v);
                    AddClause(-b, v);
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
                    // v <=> (a <=> b)
                    AddClause(-v, -a, b);
                    AddClause(-v, a, -b);
                    AddClause(v, -a, -b);
                    AddClause(v, a, b);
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
                    // c => (v <=> t)
                    AddClause(-c, -v, t);
                    AddClause(-c, v, -t);
                    // -c => (v <=> f)
                    AddClause(c, -v, f);
                    AddClause(c, v, -f);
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
                    for (var i = 0; i < pairs.Count; i++) AddClause(-v, pairs[i]);
                    var back = new int[pairs.Count + 1];
                    for (var i = 0; i < pairs.Count; i++) back[i] = -pairs[i];
                    back[pairs.Count] = v;
                    AddClause(back);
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
            AddClause(-v, le);
            AddClause(-v, ge);
            AddClause(-le, -ge, v);
            return v;
        }

        private int EncodeLinearComparison(ExprKind op, Expr lhs, Expr rhs)
        {
            var diff = new Dictionary<int, BigRational>();
            var constant = BigRational.Zero;
            if (!AccumulateLinear(lhs, BigRational.One, diff, ref constant)
                || !AccumulateLinear(rhs, BigRational.MinusOne, diff, ref constant))
            {
                _bailout = true;
                return TrueLit;
            }

            // Remove zero coefficients.
            var terms = new List<(int Var, BigRational Coeff)>(diff.Count);
            var allInt = true;
            foreach (var (v, c) in diff)
            {
                if (c.IsZero) continue;
                terms.Add((v, c));
                if (!_arithIsInt[v] || !c.IsInteger) allInt = false;
            }

            // Pure constant comparison: 0 op (-constant), i.e. constant op 0!
            if (terms.Count == 0)
            {
                var holds = op switch
                {
                    ExprKind.Lt => constant < BigRational.Zero,
                    ExprKind.Le => constant <= BigRational.Zero,
                    ExprKind.Gt => constant > BigRational.Zero,
                    _ => constant >= BigRational.Zero,
                };
                return holds ? TrueLit : FalseLit;
            }

            terms.Sort((a, b) => a.Var.CompareTo(b.Var));
            // Canonicalize sign of leading coefficient to positive so identical linear sums share one slack!
            var rhsVal = -constant;
            if (terms[0].Coeff.Sign < 0)
            {
                for (var i = 0; i < terms.Count; i++)
                    terms[i] = (terms[i].Var, -terms[i].Coeff);
                rhsVal = -rhsVal;
                op = op switch
                {
                    ExprKind.Lt => ExprKind.Gt,
                    ExprKind.Le => ExprKind.Ge,
                    ExprKind.Gt => ExprKind.Lt,
                    _ => ExprKind.Le,
                };
            }

            // Integer tightening: if sum(c_i * x_i) is guaranteed integer:
            //   sum < rhs  <==> sum <= ceil(rhs) - 1
            //   sum > rhs  <==> sum >= floor(rhs) + 1
            //   sum <= rhs <==> sum <= floor(rhs)
            //   sum >= rhs <==> sum >= ceil(rhs)
            bool isUpper;
            DeltaRational bound;
            bool compIsUpper;
            DeltaRational compBound;

            if (allInt)
            {
                switch (op)
                {
                    case ExprKind.Le:
                    {
                        var fl = BigRational.FromBigInteger(rhsVal.Floor());
                        isUpper = true;
                        bound = new DeltaRational(fl);
                        compIsUpper = false;
                        compBound = new DeltaRational(fl + BigRational.One);
                        break;
                    }
                    case ExprKind.Lt:
                    {
                        var upperInt = BigRational.FromBigInteger(rhsVal.Ceiling() - BigInteger.One);
                        isUpper = true;
                        bound = new DeltaRational(upperInt);
                        compIsUpper = false;
                        compBound = new DeltaRational(upperInt + BigRational.One);
                        break;
                    }
                    case ExprKind.Ge:
                    {
                        var cl = BigRational.FromBigInteger(rhsVal.Ceiling());
                        isUpper = false;
                        bound = new DeltaRational(cl);
                        compIsUpper = true;
                        compBound = new DeltaRational(cl - BigRational.One);
                        break;
                    }
                    default: // Gt
                    {
                        var lowerInt = BigRational.FromBigInteger(rhsVal.Floor() + BigInteger.One);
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

            var satVar = ++_boolVarCount;
            _pendingAtoms.Add((satVar, terms, isUpper, bound, compIsUpper, compBound));
            return satVar;
        }

        private bool AccumulateLinear(Expr expr, BigRational scale, Dictionary<int, BigRational> coeffs, ref BigRational constant)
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
                    if (!_exprToArithVar.TryGetValue(expr.Id, out var cv)) return false;
                    AddCoeff(coeffs, cv, scale);
                    return true;
                case ExprKind.App:
                    if (!_appToArithVar.TryGetValue(expr.Id, out var av)) return false;
                    AddCoeff(coeffs, av, scale);
                    return true;
                case ExprKind.Int2Real:
                    return AccumulateLinear(expr.Args[0], scale, coeffs, ref constant);
                case ExprKind.UnaryMinus:
                    return AccumulateLinear(expr.Args[0], -scale, coeffs, ref constant);
                case ExprKind.Add:
                    for (var i = 0; i < expr.Args.Length; i++)
                        if (!AccumulateLinear(expr.Args[i], scale, coeffs, ref constant)) return false;
                    return true;
                case ExprKind.Sub:
                    if (expr.Args.Length == 0) return false;
                    if (!AccumulateLinear(expr.Args[0], scale, coeffs, ref constant)) return false;
                    for (var i = 1; i < expr.Args.Length; i++)
                        if (!AccumulateLinear(expr.Args[i], -scale, coeffs, ref constant)) return false;
                    return true;
                case ExprKind.Mul:
                {
                    // Must have at most one non-constant factor!
                    var factor = scale;
                    Expr? nonConst = null;
                    for (var i = 0; i < expr.Args.Length; i++)
                    {
                        if (TryEvalConstantArith(expr.Args[i], out var cval))
                            factor *= cval;
                        else if (nonConst is null)
                            nonConst = expr.Args[i];
                        else
                            return false; // Nonlinear!
                    }
                    if (nonConst is null)
                    {
                        constant += factor;
                        return true;
                    }
                    return AccumulateLinear(nonConst, factor, coeffs, ref constant);
                }
                case ExprKind.Div when expr.IsReal:
                {
                    if (!TryEvalConstantArith(expr.Args[1], out var divVal) || divVal.IsZero)
                        return false;
                    return AccumulateLinear(expr.Args[0], scale / divVal, coeffs, ref constant);
                }
                case ExprKind.Ite:
                {
                    if (!_iteToArithVar.TryGetValue(expr.Id, out var iteVar))
                    {
                        iteVar = AllocateArithVar(
                            isInt: expr.IsInt || expr.Sort is UninterpretedSort,
                            isUninterp: expr.Sort is UninterpretedSort,
                            uninterpSort: expr.Sort is UninterpretedSort ? expr.Sort.Name.Name : null);
                        _iteToArithVar[expr.Id] = iteVar;

                        // Lift: cond => (iteVar == thenExpr) and !cond => (iteVar == elseExpr).
                        var condLit = EncodeBool(expr.Args[0]);
                        if (_bailout) return false;
                        var thenEq = EncodeVarEqualsExpr(iteVar, expr.Args[1]);
                        if (_bailout) return false;
                        var elseEq = EncodeVarEqualsExpr(iteVar, expr.Args[2]);
                        if (_bailout) return false;
                        if (condLit != FalseLit) AddClause(Neg(condLit), thenEq);
                        if (condLit != TrueLit) AddClause(condLit, elseEq);
                    }
                    AddCoeff(coeffs, iteVar, scale);
                    return true;
                }
                default:
                    return false;
            }
        }

        private int EncodeVarEqualsExpr(int varId, Expr target)
        {
            // Synthesize linear comparison (varId - target == 0) using a lightweight synthetic helper.
            var diffLe = new Dictionary<int, BigRational> { [varId] = BigRational.One };
            var constant = BigRational.Zero;
            if (!AccumulateLinear(target, BigRational.MinusOne, diffLe, ref constant))
            {
                _bailout = true;
                return TrueLit;
            }
            var le = RegisterLinearConstraint(ExprKind.Le, diffLe, constant);
            if (le == FalseLit) return FalseLit;
            var ge = RegisterLinearConstraint(ExprKind.Ge, diffLe, constant);
            if (ge == FalseLit) return FalseLit;
            if (le == TrueLit) return ge;
            if (ge == TrueLit) return le;
            var v = ++_boolVarCount;
            AddClause(-v, le);
            AddClause(-v, ge);
            AddClause(-le, -ge, v);
            return v;
        }

        private int RegisterLinearConstraint(ExprKind op, Dictionary<int, BigRational> diff, BigRational constant)
        {
            var terms = new List<(int Var, BigRational Coeff)>(diff.Count);
            var allInt = true;
            foreach (var (v, c) in diff)
            {
                if (c.IsZero) continue;
                terms.Add((v, c));
                if (!_arithIsInt[v] || !c.IsInteger) allInt = false;
            }
            if (terms.Count == 0)
            {
                var holds = op == ExprKind.Le ? constant <= BigRational.Zero : constant >= BigRational.Zero;
                return holds ? TrueLit : FalseLit;
            }
            terms.Sort((a, b) => a.Var.CompareTo(b.Var));
            var rhsVal = -constant;
            if (terms[0].Coeff.Sign < 0)
            {
                for (var i = 0; i < terms.Count; i++)
                    terms[i] = (terms[i].Var, -terms[i].Coeff);
                rhsVal = -rhsVal;
                op = op == ExprKind.Le ? ExprKind.Ge : ExprKind.Le;
            }
            bool isUpper, compIsUpper;
            DeltaRational bound, compBound;
            if (allInt)
            {
                if (op == ExprKind.Le)
                {
                    var fl = BigRational.FromBigInteger(rhsVal.Floor());
                    isUpper = true; bound = new DeltaRational(fl);
                    compIsUpper = false; compBound = new DeltaRational(fl + BigRational.One);
                }
                else
                {
                    var cl = BigRational.FromBigInteger(rhsVal.Ceiling());
                    isUpper = false; bound = new DeltaRational(cl);
                    compIsUpper = true; compBound = new DeltaRational(cl - BigRational.One);
                }
            }
            else
            {
                if (op == ExprKind.Le)
                {
                    isUpper = true; bound = new DeltaRational(rhsVal);
                    compIsUpper = false; compBound = DeltaRational.StrictLower(rhsVal);
                }
                else
                {
                    isUpper = false; bound = new DeltaRational(rhsVal);
                    compIsUpper = true; compBound = DeltaRational.StrictUpper(rhsVal);
                }
            }
            var satVar = ++_boolVarCount;
            _pendingAtoms.Add((satVar, terms, isUpper, bound, compIsUpper, compBound));
            return satVar;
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

        private static void AddCoeff(Dictionary<int, BigRational> coeffs, int varId, BigRational delta)
        {
            if (coeffs.TryGetValue(varId, out var prev))
            {
                var sum = prev + delta;
                if (sum.IsZero) coeffs.Remove(varId);
                else coeffs[varId] = sum;
            }
            else if (!delta.IsZero)
            {
                coeffs[varId] = delta;
            }
        }

        private SmtWorkerResponse? BuildVerifiedSatResponse(bool[] boolModel, BigRational[]? arithModel)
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
            for (var i = 0; i < _positiveHeldExactly.Count; i++)
            {
                var v = eval.EvalArith(_positiveHeldExactly[i]);
                if (v is null || !v.Value.IsExactDecimal())
                {
                    InternalSolverStats.RecordFallbackOther();
                    return null;
                }
            }

            return FinishSatResponse(eval);
        }

        private SmtWorkerResponse? FinishSatResponse(DirectModelEvaluator eval)
        {
            var evalDict = new Dictionary<string, string>(_evaluations.Count, StringComparer.Ordinal);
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

            IReadOnlyList<SmtModelBinding> bindings;
            if (_needBindings)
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
            return new SmtWorkerResponse(
                Status.UNSATISFIABLE,
                null,
                new Dictionary<string, string>(0, StringComparer.Ordinal),
                Array.Empty<SmtModelBinding>(),
                Array.Empty<string>(),
                Array.Empty<string>());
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
            private readonly List<int[]> _clauses;
            private readonly LinearSimplex? _simplex;
            private readonly Dictionary<int, LinearBound> _bounds;
            private readonly CancellationToken _ct;

            // Assignment: 0 = unassigned, 1 = true, -1 = false.
            private readonly sbyte[] _assign;
            private readonly List<int> _trail = new();

            private int _decisions;
            private int _conflicts;
            private bool _anyUnknown;
            private bool _hitBudget;
            private BigRational[]? _solutionArith;

            public DpllEngine(
                int varCount,
                List<int[]> clauses,
                LinearSimplex? simplex,
                Dictionary<int, LinearBound> bounds,
                CancellationToken ct)
            {
                _varCount = varCount;
                _clauses = clauses;
                _simplex = simplex;
                _bounds = bounds;
                _ct = ct;
                _assign = new sbyte[varCount + 1];
            }

            public (Status Status, bool[]? BoolModel, BigRational[]? ArithModel, bool HitBudget) Solve(int maxDecisions, int maxConflicts)
            {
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
                    for (var i = 0; i < _clauses.Count; i++)
                    {
                        var clause = _clauses[i];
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
                } while (changed);
                return true;
            }

            private int PickBranchLiteral()
            {
                // Prefer shortest unsatisfied clause (MOM-style), picking its first unassigned literal.
                var bestLen = int.MaxValue;
                var bestLit = 0;
                for (var i = 0; i < _clauses.Count; i++)
                {
                    var clause = _clauses[i];
                    var sat = false;
                    var unassigned = 0;
                    var first = 0;
                    for (var j = 0; j < clause.Length; j++)
                    {
                        var lit = clause[j];
                        var v = EvalLit(lit);
                        if (v == 1) { sat = true; break; }
                        if (v == 0)
                        {
                            if (first == 0) first = lit;
                            unassigned++;
                        }
                    }
                    if (!sat && unassigned > 0 && unassigned < bestLen)
                    {
                        bestLen = unassigned;
                        bestLit = first;
                        if (bestLen == 2) break;
                    }
                }
                return bestLit;
            }

            private bool Assign(int lit)
            {
                var v = Math.Abs(lit);
                var sign = (sbyte)(lit > 0 ? 1 : -1);
                if (_assign[v] != 0) return _assign[v] == sign;
                _assign[v] = sign;
                _trail.Add(v);
                if (_simplex is not null && _bounds.TryGetValue(v, out var b))
                {
                    return lit > 0
                        ? _simplex.AssertBound(b.SlackVar, b.IsUpper, b.Bound)
                        : _simplex.AssertBound(b.SlackVar, b.CompIsUpper, b.CompBound);
                }
                return true;
            }

            private void UndoTo(int mark)
            {
                for (var i = _trail.Count - 1; i >= mark; i--)
                    _assign[_trail[i]] = 0;
                _trail.RemoveRange(mark, _trail.Count - mark);
            }

            private sbyte EvalLit(int lit)
            {
                var v = _assign[Math.Abs(lit)];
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
                    return $"{u.Name.Name}!val!{id.Floor().ToString(CultureInfo.InvariantCulture)}";
                }
                return null;
            }

            public bool? EvalBool(Expr e)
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

            public BigRational? EvalArith(Expr e)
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
