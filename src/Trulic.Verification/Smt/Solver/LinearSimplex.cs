using System;
using System.Collections.Generic;
using System.Numerics;
using Trulic.Verification.Smt.Ir;

namespace Trulic.Verification.Smt.Internal;

internal enum SimplexStatus
{
    Sat,
    Unsat,
    Unknown,
}

/// <summary>
/// Incremental exact Dual Simplex solver over <see cref="BigRational"/> with infinitesimal
/// <see cref="DeltaRational"/> strict bounds (Dutertre &amp; de Moura 2006), a zero-tableau
/// pure-interval fast path for 1-variable constraints, bounded Branch-and-Bound for <c>Int</c>
/// variables, and native Trulic <c>Decimal</c> (<c>HeldExactly</c>) witness checking.
/// </summary>
internal sealed class LinearSimplex
{
    private const int DefaultMaxPivots = 512;
    private const int DefaultMaxBranchNodes = 64;

    private readonly int _problemVarCount;
    private readonly bool[] _isInt;
    private readonly bool[] _isDecimal;

    // Total variables = problem vars [0.._problemVarCount-1] + slack vars [_problemVarCount.._varCount-1].
    private int _varCount;
    private readonly List<bool> _hasLower;
    private readonly List<DeltaRational> _lower;
    private readonly List<bool> _hasUpper;
    private readonly List<DeltaRational> _upper;
    private readonly List<DeltaRational> _value;
    private readonly List<bool> _isBasic;

    // Lazily allocated only when a multi-variable linear row is registered; stays null on pure-interval queries.
    private Dictionary<int, Dictionary<int, BigRational>>? _rows;
    private Dictionary<int, HashSet<int>>? _colUse;
    private Dictionary<string, int>? _slackByKey;

    // Undo trail for Push/Pop on bounds only (pivots remain valid across Pop).
    private readonly record struct BoundUndo(int Var, bool WasUpper, bool HadOld, DeltaRational OldBound);
    private readonly List<BoundUndo> _trail = new();
    private readonly Stack<int> _trailMarks = new();
    private readonly Stack<bool> _conflictMarks = new();
    private bool _conflict;

    public LinearSimplex(int problemVarCount, bool[] isInt, bool[] isDecimal)
    {
        _problemVarCount = problemVarCount;
        _isInt = isInt;
        _isDecimal = isDecimal;
        _hasLower = new List<bool>(problemVarCount);
        _lower = new List<DeltaRational>(problemVarCount);
        _hasUpper = new List<bool>(problemVarCount);
        _upper = new List<DeltaRational>(problemVarCount);
        _value = new List<DeltaRational>(problemVarCount);
        _isBasic = new List<bool>(problemVarCount);
        for (var i = 0; i < problemVarCount; i++)
            AddVar(isBasic: false);
    }

    internal bool UsesPureIntervalFastPath => _rows is null;

    private void EnsureTableauInitialized()
    {
        if (_rows is not null) return;
        _rows = new Dictionary<int, Dictionary<int, BigRational>>();
        _colUse = new Dictionary<int, HashSet<int>>(_varCount);
        _slackByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < _varCount; i++)
        {
            if (!_isBasic[i])
                _colUse[i] = new HashSet<int>();
        }
    }

    private int AddVar(bool isBasic)
    {
        var id = _varCount++;
        _hasLower.Add(false);
        _lower.Add(DeltaRational.Zero);
        _hasUpper.Add(false);
        _upper.Add(DeltaRational.Zero);
        _value.Add(DeltaRational.Zero);
        _isBasic.Add(isBasic);
        if (!isBasic && _colUse is not null)
            _colUse[id] = new HashSet<int>();
        return id;
    }

    /// <summary>
    /// Registers a linear expression <c>sum(coeff * var)</c> (non-empty, sorted by var id)
    /// and returns a variable id (either the single problem var or a slack var).
    /// </summary>
    public int RegisterLinearExpr(ReadOnlySpan<(int Var, BigRational Coeff)> terms, out BigRational scale)
    {
        if (terms.Length == 1)
        {
            scale = terms[0].Coeff;
            return terms[0].Var;
        }
        scale = BigRational.One;
        EnsureTableauInitialized();
        var key = BuildRowKey(terms);
        if (_slackByKey!.TryGetValue(key, out var existing))
            return existing;

        var slack = AddVar(isBasic: true);
        var row = new Dictionary<int, BigRational>(terms.Length);
        var val = DeltaRational.Zero;
        for (var i = 0; i < terms.Length; i++)
        {
            var (v, c) = terms[i];
            if (c.IsZero) continue;
            if (_isBasic[v])
            {
                foreach (var (nb, nbc) in _rows![v])
                    AddCoeff(row, nb, c * nbc);
            }
            else
            {
                AddCoeff(row, v, c);
            }
        }
        foreach (var (nb, nbc) in row)
        {
            val += nbc * _value[nb];
            _colUse![nb].Add(slack);
        }
        _rows![slack] = row;
        _value[slack] = val;
        _slackByKey[key] = slack;
        return slack;
    }

    public void Push()
    {
        _trailMarks.Push(_trail.Count);
        _conflictMarks.Push(_conflict);
    }

    public void Pop()
    {
        var mark = _trailMarks.Pop();
        _conflict = _conflictMarks.Pop();
        for (var i = _trail.Count - 1; i >= mark; i--)
        {
            var undo = _trail[i];
            if (undo.WasUpper)
            {
                _hasUpper[undo.Var] = undo.HadOld;
                _upper[undo.Var] = undo.OldBound;
            }
            else
            {
                _hasLower[undo.Var] = undo.HadOld;
                _lower[undo.Var] = undo.OldBound;
            }
        }
        _trail.RemoveRange(mark, _trail.Count - mark);
    }

    /// <summary>Asserts <c>var &lt;= bound</c> (or <c>var &gt;= bound</c>). Returns false on immediate contradiction.</summary>
    public bool AssertBound(int varId, bool isUpper, DeltaRational bound)
    {
        if (_conflict) return false;
        if (isUpper)
        {
            if (_hasUpper[varId] && bound >= _upper[varId]) return true;
            if (_hasLower[varId] && bound < _lower[varId])
            {
                _conflict = true;
                return false;
            }
            _trail.Add(new BoundUndo(varId, true, _hasUpper[varId], _upper[varId]));
            _hasUpper[varId] = true;
            _upper[varId] = bound;
            if (_rows is not null && !_isBasic[varId] && _value[varId] > bound)
                UpdateNonBasic(varId, bound);
        }
        else
        {
            if (_hasLower[varId] && bound <= _lower[varId]) return true;
            if (_hasUpper[varId] && bound > _upper[varId])
            {
                _conflict = true;
                return false;
            }
            _trail.Add(new BoundUndo(varId, false, _hasLower[varId], _lower[varId]));
            _hasLower[varId] = true;
            _lower[varId] = bound;
            if (_rows is not null && !_isBasic[varId] && _value[varId] < bound)
                UpdateNonBasic(varId, bound);
        }
        return true;
    }

    /// <summary>Checks linear relaxation consistency (LRA) without modifying integer integrality.</summary>
    public SimplexStatus CheckRelaxation(int maxPivots = DefaultMaxPivots)
    {
        if (_conflict) return SimplexStatus.Unsat;
        // Pure-interval fast path: all variables are independent, so AssertBound already detected any conflict.
        if (_rows is null) return SimplexStatus.Sat;

        var pivots = 0;
        while (true)
        {
            var badBasic = -1;
            var needIncrease = false;
            for (var v = 0; v < _varCount; v++)
            {
                if (!_isBasic[v]) continue;
                if (_hasLower[v] && _value[v] < _lower[v])
                {
                    badBasic = v;
                    needIncrease = true;
                    break;
                }
                if (_hasUpper[v] && _value[v] > _upper[v])
                {
                    badBasic = v;
                    needIncrease = false;
                    break;
                }
            }
            if (badBasic < 0)
                return SimplexStatus.Sat;

            var row = _rows[badBasic];
            var pivotCol = -1;
            foreach (var (col, coeff) in row)
            {
                if (coeff.IsZero) continue;
                var canMove = needIncrease
                    ? (coeff.Sign > 0 && (!_hasUpper[col] || _value[col] < _upper[col]))
                      || (coeff.Sign < 0 && (!_hasLower[col] || _value[col] > _lower[col]))
                    : (coeff.Sign < 0 && (!_hasUpper[col] || _value[col] < _upper[col]))
                      || (coeff.Sign > 0 && (!_hasLower[col] || _value[col] > _lower[col]));
                if (canMove && (pivotCol < 0 || col < pivotCol))
                    pivotCol = col;
            }

            if (pivotCol < 0)
                return SimplexStatus.Unsat;

            if (++pivots > maxPivots)
                return SimplexStatus.Unknown;

            var target = needIncrease ? _lower[badBasic] : _upper[badBasic];
            PivotAndUpdate(badBasic, pivotCol, target);
        }
    }

    /// <summary>
    /// Solves including integrality for <c>Int</c> variables and exact <c>Decimal</c>
    /// representability for <c>HeldExactly</c> variables.
    /// </summary>
    public SimplexStatus CheckFull(out BigRational[]? model, int maxPivots = DefaultMaxPivots, int maxBranchNodes = DefaultMaxBranchNodes)
    {
        if (_rows is null)
            return CheckPureIntervals(out model);

        model = null;
        var nodesUsed = 0;
        return BranchAndBound(ref nodesUsed, maxPivots, maxBranchNodes, out model);
    }

    private SimplexStatus CheckPureIntervals(out BigRational[]? model)
    {
        model = null;
        if (_conflict) return SimplexStatus.Unsat;

        var concrete = new BigRational[_problemVarCount];
        for (var i = 0; i < _problemVarCount; i++)
        {
            if (_isInt[i])
            {
                BigInteger? lo = _hasLower[i]
                    ? (_lower[i].Eps.Sign > 0 ? _lower[i].Real.Floor() + BigInteger.One : _lower[i].Real.Ceiling())
                    : null;
                BigInteger? hi = _hasUpper[i]
                    ? (_upper[i].Eps.Sign < 0 ? _upper[i].Real.Ceiling() - BigInteger.One : _upper[i].Real.Floor())
                    : null;
                if (lo is { } l && hi is { } h && l > h)
                    return SimplexStatus.Unsat;

                BigInteger chosen;
                if ((lo is null || lo <= BigInteger.Zero) && (hi is null || hi >= BigInteger.Zero))
                    chosen = BigInteger.Zero;
                else if (lo is { } l2 && l2 > BigInteger.Zero)
                    chosen = l2;
                else if (hi is { } h2 && h2 < BigInteger.Zero)
                    chosen = h2;
                else
                    chosen = lo ?? hi ?? BigInteger.Zero;
                concrete[i] = BigRational.FromBigInteger(chosen);
            }
            else
            {
                if (_hasLower[i] && _hasUpper[i] && _lower[i] > _upper[i])
                    return SimplexStatus.Unsat;

                BigRational chosen;
                if ((!_hasLower[i] || DeltaRational.Zero >= _lower[i])
                    && (!_hasUpper[i] || DeltaRational.Zero <= _upper[i]))
                {
                    chosen = BigRational.Zero;
                }
                else if (!_hasUpper[i])
                {
                    chosen = _lower[i].Eps.Sign > 0
                        ? BigRational.FromBigInteger(_lower[i].Real.Floor() + BigInteger.One)
                        : _lower[i].Real;
                }
                else if (!_hasLower[i])
                {
                    chosen = _upper[i].Eps.Sign < 0
                        ? BigRational.FromBigInteger(_upper[i].Real.Ceiling() - BigInteger.One)
                        : _upper[i].Real;
                }
                else if (_lower[i].Eps.IsZero)
                {
                    chosen = _lower[i].Real;
                }
                else if (_upper[i].Eps.IsZero)
                {
                    chosen = _upper[i].Real;
                }
                else
                {
                    // Both bounds are strict with _lower[i].Real < _upper[i].Real.
                    // Prefer a clean power-of-10 step so Decimal witnesses stay exact.
                    var gap = _upper[i].Real - _lower[i].Real;
                    var step = BigRational.One;
                    var found = false;
                    for (var k = 0; k <= 12; k++)
                    {
                        if (step < gap) { found = true; break; }
                        step /= BigRational.FromInt64(10);
                    }
                    chosen = found ? _lower[i].Real + step : (_lower[i].Real + _upper[i].Real) / BigRational.FromInt64(2);
                }

                if (_isDecimal[i] && !chosen.IsExactDecimal())
                    return SimplexStatus.Unknown;
                concrete[i] = chosen;
            }
        }

        model = concrete;
        return SimplexStatus.Sat;
    }

    private SimplexStatus BranchAndBound(ref int nodesUsed, int maxPivots, int maxBranchNodes, out BigRational[]? model)
    {
        model = null;
        var rel = CheckRelaxation(maxPivots);
        if (rel != SimplexStatus.Sat) return rel;

        var concrete = ExtractConcreteModel();

        var fracVar = -1;
        for (var i = 0; i < _problemVarCount; i++)
        {
            if (_isInt[i] && !concrete[i].IsInteger)
            {
                fracVar = i;
                break;
            }
        }

        if (fracVar < 0)
        {
            for (var i = 0; i < _problemVarCount; i++)
            {
                if (_isDecimal[i] && !concrete[i].IsExactDecimal())
                    return SimplexStatus.Unknown;
            }
            model = concrete;
            return SimplexStatus.Sat;
        }

        if (++nodesUsed > maxBranchNodes)
            return SimplexStatus.Unknown;

        var floorVal = BigRational.FromBigInteger(concrete[fracVar].Floor());
        var ceilVal = BigRational.FromBigInteger(concrete[fracVar].Ceiling());

        var anyUnknown = false;
        Push();
        if (AssertBound(fracVar, isUpper: true, new DeltaRational(floorVal)))
        {
            var s1 = BranchAndBound(ref nodesUsed, maxPivots, maxBranchNodes, out model);
            if (s1 == SimplexStatus.Sat) { Pop(); return SimplexStatus.Sat; }
            if (s1 == SimplexStatus.Unknown) anyUnknown = true;
        }
        Pop();

        Push();
        if (AssertBound(fracVar, isUpper: false, new DeltaRational(ceilVal)))
        {
            var s2 = BranchAndBound(ref nodesUsed, maxPivots, maxBranchNodes, out model);
            if (s2 == SimplexStatus.Sat) { Pop(); return SimplexStatus.Sat; }
            if (s2 == SimplexStatus.Unknown) anyUnknown = true;
        }
        Pop();

        return anyUnknown ? SimplexStatus.Unknown : SimplexStatus.Unsat;
    }

    private BigRational[] ExtractConcreteModel()
    {
        var hasCap = false;
        var deltaCap = BigRational.One;

        void Tighten(BigRational cap)
        {
            if (!hasCap || cap < deltaCap)
            {
                deltaCap = cap;
                hasCap = true;
            }
        }

        for (var v = 0; v < _varCount; v++)
        {
            var val = _value[v];
            if (_hasUpper[v])
            {
                var u = _upper[v];
                if (val.Real < u.Real && val.Eps > u.Eps)
                {
                    var diff = u.Real - val.Real;
                    var denom = val.Eps - u.Eps;
                    var cap = u.Eps.Sign < 0 ? diff / (BigRational.FromInt64(2) * denom) : diff / denom;
                    Tighten(cap);
                }
                else if (val.Real < u.Real && u.Eps.Sign < 0 && val.Eps.Sign > 0)
                {
                    Tighten((u.Real - val.Real) / (BigRational.FromInt64(2) * val.Eps));
                }
            }
            if (_hasLower[v])
            {
                var l = _lower[v];
                if (val.Real > l.Real && val.Eps < l.Eps)
                {
                    var diff = val.Real - l.Real;
                    var denom = l.Eps - val.Eps;
                    var cap = l.Eps.Sign > 0 ? diff / (BigRational.FromInt64(2) * denom) : diff / denom;
                    Tighten(cap);
                }
                else if (val.Real > l.Real && l.Eps.Sign > 0 && val.Eps.Sign < 0)
                {
                    Tighten((val.Real - l.Real) / (BigRational.FromInt64(2) * (-val.Eps)));
                }
            }
        }

        var delta = BigRational.One;
        if (hasCap && deltaCap < delta)
        {
            var pow10 = BigRational.One;
            var picked = false;
            for (var k = 1; k <= 12; k++)
            {
                pow10 /= BigRational.FromInt64(10);
                if (pow10 <= deltaCap)
                {
                    delta = pow10;
                    picked = true;
                    break;
                }
            }
            if (!picked)
                delta = deltaCap;
        }

        var result = new BigRational[_problemVarCount];
        for (var i = 0; i < _problemVarCount; i++)
            result[i] = _value[i].Real + _value[i].Eps * delta;
        return result;
    }

    private void UpdateNonBasic(int col, DeltaRational newVal)
    {
        var delta = newVal - _value[col];
        _value[col] = newVal;
        if (delta == DeltaRational.Zero) return;
        foreach (var basic in _colUse![col])
        {
            var coeff = _rows![basic][col];
            _value[basic] += coeff * delta;
        }
    }

    private void PivotAndUpdate(int basic, int col, DeltaRational newBasicVal)
    {
        var oldRow = _rows![basic];
        var aij = oldRow[col];
        var theta = (BigRational.One / aij) * (newBasicVal - _value[basic]);

        _value[basic] = newBasicVal;
        _value[col] += theta;

        var affectedBasics = new List<int>(_colUse![col]);
        foreach (var other in affectedBasics)
        {
            if (other == basic) continue;
            var akj = _rows[other][col];
            _value[other] += akj * theta;
        }

        foreach (var nb in oldRow.Keys)
            _colUse[nb].Remove(basic);
        _rows.Remove(basic);

        var newRow = new Dictionary<int, BigRational>(oldRow.Count);
        var invAij = BigRational.One / aij;
        newRow[basic] = invAij;
        foreach (var (m, aim) in oldRow)
        {
            if (m == col) continue;
            var c = -(aim * invAij);
            if (!c.IsZero) newRow[m] = c;
        }

        _isBasic[basic] = false;
        _isBasic[col] = true;
        _colUse.Remove(col);
        _colUse[basic] = new HashSet<int>();
        _rows[col] = newRow;
        foreach (var nb in newRow.Keys)
            _colUse[nb].Add(col);

        foreach (var other in affectedBasics)
        {
            if (other == basic) continue;
            var otherRow = _rows[other];
            if (!otherRow.Remove(col, out var akj)) continue;
            foreach (var (nb, c) in newRow)
            {
                var prod = akj * c;
                if (otherRow.TryGetValue(nb, out var prev))
                {
                    var sum = prev + prod;
                    if (sum.IsZero)
                    {
                        otherRow.Remove(nb);
                        _colUse[nb].Remove(other);
                    }
                    else
                    {
                        otherRow[nb] = sum;
                    }
                }
                else if (!prod.IsZero)
                {
                    otherRow[nb] = prod;
                    _colUse[nb].Add(other);
                }
            }
        }
    }

    private static void AddCoeff(Dictionary<int, BigRational> row, int col, BigRational coeff)
    {
        if (row.TryGetValue(col, out var prev))
        {
            var sum = prev + coeff;
            if (sum.IsZero) row.Remove(col);
            else row[col] = sum;
        }
        else if (!coeff.IsZero)
        {
            row[col] = coeff;
        }
    }

    private static string BuildRowKey(ReadOnlySpan<(int Var, BigRational Coeff)> terms)
    {
        var sb = new System.Text.StringBuilder(terms.Length * 12);
        for (var i = 0; i < terms.Length; i++)
        {
            if (i > 0) sb.Append(';');
            sb.Append(terms[i].Var).Append(':').Append(terms[i].Coeff);
        }
        return sb.ToString();
    }
}
