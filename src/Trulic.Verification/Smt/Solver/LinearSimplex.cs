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

    private const byte FlagHasLower = 1 << 0;
    private const byte FlagHasUpper = 1 << 1;
    private const byte FlagIsBasic = 1 << 2;

    private readonly int _problemVarCount;
    private readonly bool[] _isInt;
    private readonly bool[] _isDecimal;

    // Total variables = problem vars [0.._problemVarCount-1] + slack vars [_problemVarCount.._varCount-1].
    private int _varCount;
    private byte[] _flags;
    private DeltaRational[] _lower;
    private DeltaRational[] _upper;
    private DeltaRational[] _value;

    // Lazily allocated only when a multi-variable linear row is registered; stays null on pure-interval queries.
    // Rows are kept sorted ascending by column id so Bland's rule picks the first movable entry and pivots merge linearly.
    private List<(int Col, BigRational Coeff)>?[]? _rows;
    private List<int>?[]? _colUse;
    private List<(int Slack, int Hash, (int Var, BigRational Coeff)[] Terms)>? _registeredRows;
    private List<int>? _affectedBuf;
    private List<(int Col, BigRational Coeff)>? _mergeBuf;

    // Undo trail allocated lazily only when Push() is used (pivots remain valid across Pop).
    private readonly record struct BoundUndo(int Var, bool WasUpper, bool HadOld, DeltaRational OldBound);
    private List<BoundUndo>? _trail;
    private Stack<int>? _trailMarks;
    private Stack<bool>? _conflictMarks;
    private int _pushDepth;
    private bool _conflict;

    public LinearSimplex(int problemVarCount, bool[] isInt, bool[] isDecimal)
    {
        _problemVarCount = problemVarCount;
        _isInt = isInt;
        _isDecimal = isDecimal;
        var cap = Math.Max(problemVarCount, 4);
        _varCount = problemVarCount;
        _flags = new byte[cap];
        _lower = new DeltaRational[cap];
        _upper = new DeltaRational[cap];
        _value = new DeltaRational[cap];
        Array.Fill(_value, DeltaRational.Zero, 0, problemVarCount);
    }

    internal bool UsesPureIntervalFastPath => _rows is null;

    private void EnsureCapacity(int required)
    {
        if (required <= _flags.Length) return;
        var newCap = Math.Max(required, _flags.Length * 2);
        Array.Resize(ref _flags, newCap);
        Array.Resize(ref _lower, newCap);
        Array.Resize(ref _upper, newCap);
        Array.Resize(ref _value, newCap);
        if (_rows is not null)
        {
            Array.Resize(ref _rows, newCap);
            Array.Resize(ref _colUse, newCap);
        }
    }

    private void EnsureTableauInitialized()
    {
        if (_rows is not null) return;
        var cap = _flags.Length;
        _rows = new List<(int Col, BigRational Coeff)>?[cap];
        _colUse = new List<int>?[cap];
        _registeredRows = new List<(int, int, (int, BigRational)[])>(4);
        _affectedBuf = new List<int>(4);
        _mergeBuf = new List<(int, BigRational)>(8);
        for (var i = 0; i < _varCount; i++)
        {
            var f = _flags[i];
            if ((f & FlagIsBasic) == 0)
            {
                _colUse[i] = new List<int>(2);
                if ((f & FlagHasLower) != 0 && _value[i] < _lower[i])
                    _value[i] = _lower[i];
                else if ((f & FlagHasUpper) != 0 && _value[i] > _upper[i])
                    _value[i] = _upper[i];
            }
        }
    }

    private int AddSlackVar()
    {
        var id = _varCount++;
        EnsureCapacity(_varCount);
        _flags[id] = FlagIsBasic;
        _lower[id] = DeltaRational.Zero;
        _upper[id] = DeltaRational.Zero;
        _value[id] = DeltaRational.Zero;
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

        var hash = ComputeTermsHash(terms);
        var registered = _registeredRows!;
        for (var i = 0; i < registered.Count; i++)
        {
            var entry = registered[i];
            if (entry.Hash == hash && TermsEqual(entry.Terms, terms))
                return entry.Slack;
        }

        var slack = AddSlackVar();
        var row = new List<(int Col, BigRational Coeff)>(terms.Length + 2);
        for (var i = 0; i < terms.Length; i++)
        {
            var (v, c) = terms[i];
            if (c.IsZero) continue;
            if ((_flags[v] & FlagIsBasic) != 0)
            {
                var vRow = _rows![v]!;
                for (var j = 0; j < vRow.Count; j++)
                    AddSortedCoeff(row, vRow[j].Col, c * vRow[j].Coeff);
            }
            else
            {
                AddSortedCoeff(row, v, c);
            }
        }

        var val = DeltaRational.Zero;
        var colUse = _colUse!;
        for (var i = 0; i < row.Count; i++)
        {
            var (nb, nbc) = row[i];
            val += nbc * _value[nb];
            (colUse[nb] ??= new List<int>(2)).Add(slack);
        }

        _rows![slack] = row;
        _value[slack] = val;
        registered.Add((slack, hash, terms.ToArray()));
        return slack;
    }

    public void Push()
    {
        _trail ??= new List<BoundUndo>(8);
        _trailMarks ??= new Stack<int>(4);
        _conflictMarks ??= new Stack<bool>(4);
        _trailMarks.Push(_trail.Count);
        _conflictMarks.Push(_conflict);
        _pushDepth++;
    }

    public void Pop()
    {
        _pushDepth--;
        var mark = _trailMarks!.Pop();
        _conflict = _conflictMarks!.Pop();
        var trail = _trail!;
        for (var i = trail.Count - 1; i >= mark; i--)
        {
            var undo = trail[i];
            if (undo.WasUpper)
            {
                if (undo.HadOld) _flags[undo.Var] |= FlagHasUpper;
                else _flags[undo.Var] = (byte)(_flags[undo.Var] & ~FlagHasUpper);
                _upper[undo.Var] = undo.OldBound;
            }
            else
            {
                if (undo.HadOld) _flags[undo.Var] |= FlagHasLower;
                else _flags[undo.Var] = (byte)(_flags[undo.Var] & ~FlagHasLower);
                _lower[undo.Var] = undo.OldBound;
            }
        }
        trail.RemoveRange(mark, trail.Count - mark);
    }

    /// <summary>Asserts <c>var &lt;= bound</c> (or <c>var &gt;= bound</c>). Returns false on immediate contradiction.</summary>
    public bool AssertBound(int varId, bool isUpper, DeltaRational bound)
    {
        if (_conflict) return false;
        var f = _flags[varId];
        if (isUpper)
        {
            var hadUpper = (f & FlagHasUpper) != 0;
            if (hadUpper && bound >= _upper[varId]) return true;
            if ((f & FlagHasLower) != 0 && bound < _lower[varId])
            {
                _conflict = true;
                return false;
            }
            if (_pushDepth > 0)
                _trail!.Add(new BoundUndo(varId, true, hadUpper, _upper[varId]));
            _flags[varId] = (byte)(f | FlagHasUpper);
            _upper[varId] = bound;
            if (_rows is not null && (f & FlagIsBasic) == 0 && _value[varId] > bound)
                UpdateNonBasic(varId, bound);
        }
        else
        {
            var hadLower = (f & FlagHasLower) != 0;
            if (hadLower && bound <= _lower[varId]) return true;
            if ((f & FlagHasUpper) != 0 && bound > _upper[varId])
            {
                _conflict = true;
                return false;
            }
            if (_pushDepth > 0)
                _trail!.Add(new BoundUndo(varId, false, hadLower, _lower[varId]));
            _flags[varId] = (byte)(f | FlagHasLower);
            _lower[varId] = bound;
            if (_rows is not null && (f & FlagIsBasic) == 0 && _value[varId] < bound)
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
                var f = _flags[v];
                if ((f & FlagIsBasic) == 0) continue;
                if ((f & FlagHasLower) != 0 && _value[v] < _lower[v])
                {
                    badBasic = v;
                    needIncrease = true;
                    break;
                }
                if ((f & FlagHasUpper) != 0 && _value[v] > _upper[v])
                {
                    badBasic = v;
                    needIncrease = false;
                    break;
                }
            }
            if (badBasic < 0)
                return SimplexStatus.Sat;

            var row = _rows[badBasic]!;
            var pivotCol = -1;
            // Row is sorted by Col ascending, so the first movable column satisfies Bland's rule.
            for (var i = 0; i < row.Count; i++)
            {
                var (col, coeff) = row[i];
                if (coeff.IsZero) continue;
                var cf = _flags[col];
                var sign = coeff.Sign;
                var canMove = needIncrease
                    ? (sign > 0 && ((cf & FlagHasUpper) == 0 || _value[col] < _upper[col]))
                      || (sign < 0 && ((cf & FlagHasLower) == 0 || _value[col] > _lower[col]))
                    : (sign < 0 && ((cf & FlagHasUpper) == 0 || _value[col] < _upper[col]))
                      || (sign > 0 && ((cf & FlagHasLower) == 0 || _value[col] > _lower[col]));
                if (canMove)
                {
                    pivotCol = col;
                    break;
                }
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
            var f = _flags[i];
            var hasLo = (f & FlagHasLower) != 0;
            var hasHi = (f & FlagHasUpper) != 0;
            if (_isInt[i])
            {
                var lo = BigRational.Zero;
                var hi = BigRational.Zero;
                if (hasLo)
                {
                    var lr = _lower[i];
                    lo = lr.Eps.Sign > 0
                        ? lr.Real.FloorRational() + BigRational.One
                        : lr.Real.CeilingRational();
                }
                if (hasHi)
                {
                    var ur = _upper[i];
                    hi = ur.Eps.Sign < 0
                        ? ur.Real.CeilingRational() - BigRational.One
                        : ur.Real.FloorRational();
                }
                if (hasLo && hasHi && lo > hi)
                    return SimplexStatus.Unsat;

                BigRational chosen;
                if ((!hasLo || lo <= BigRational.Zero) && (!hasHi || hi >= BigRational.Zero))
                    chosen = BigRational.Zero;
                else if (hasLo && lo.Sign > 0)
                    chosen = lo;
                else if (hasHi && hi.Sign < 0)
                    chosen = hi;
                else
                    chosen = hasLo ? lo : (hasHi ? hi : BigRational.Zero);
                concrete[i] = chosen;
            }
            else
            {
                if (hasLo && hasHi && _lower[i] > _upper[i])
                    return SimplexStatus.Unsat;

                BigRational chosen;
                if ((!hasLo || DeltaRational.Zero >= _lower[i])
                    && (!hasHi || DeltaRational.Zero <= _upper[i]))
                {
                    chosen = BigRational.Zero;
                }
                else if (!hasHi)
                {
                    chosen = _lower[i].Eps.Sign > 0
                        ? _lower[i].Real.FloorRational() + BigRational.One
                        : _lower[i].Real;
                }
                else if (!hasLo)
                {
                    chosen = _upper[i].Eps.Sign < 0
                        ? _upper[i].Real.CeilingRational() - BigRational.One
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
                    var ten = BigRational.FromInt64(10);
                    var found = false;
                    for (var k = 0; k <= 12; k++)
                    {
                        if (step < gap) { found = true; break; }
                        step /= ten;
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

        var floorVal = concrete[fracVar].FloorRational();
        var ceilVal = concrete[fracVar].CeilingRational();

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
        var two = BigRational.FromInt64(2);

        for (var v = 0; v < _varCount; v++)
        {
            var f = _flags[v];
            var val = _value[v];
            if ((f & FlagHasUpper) != 0)
            {
                var u = _upper[v];
                if (val.Real < u.Real && val.Eps > u.Eps)
                {
                    var diff = u.Real - val.Real;
                    var denom = val.Eps - u.Eps;
                    var cap = u.Eps.Sign < 0 ? diff / (two * denom) : diff / denom;
                    if (!hasCap || cap < deltaCap) { deltaCap = cap; hasCap = true; }
                }
                else if (val.Real < u.Real && u.Eps.Sign < 0 && val.Eps.Sign > 0)
                {
                    var cap = (u.Real - val.Real) / (two * val.Eps);
                    if (!hasCap || cap < deltaCap) { deltaCap = cap; hasCap = true; }
                }
            }
            if ((f & FlagHasLower) != 0)
            {
                var l = _lower[v];
                if (val.Real > l.Real && val.Eps < l.Eps)
                {
                    var diff = val.Real - l.Real;
                    var denom = l.Eps - val.Eps;
                    var cap = l.Eps.Sign > 0 ? diff / (two * denom) : diff / denom;
                    if (!hasCap || cap < deltaCap) { deltaCap = cap; hasCap = true; }
                }
                else if (val.Real > l.Real && l.Eps.Sign > 0 && val.Eps.Sign < 0)
                {
                    var cap = (val.Real - l.Real) / (two * (-val.Eps));
                    if (!hasCap || cap < deltaCap) { deltaCap = cap; hasCap = true; }
                }
            }
        }

        var delta = BigRational.One;
        if (hasCap && deltaCap < delta)
        {
            var pow10 = BigRational.One;
            var ten = BigRational.FromInt64(10);
            var picked = false;
            for (var k = 1; k <= 12; k++)
            {
                pow10 /= ten;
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
        var users = _colUse![col];
        if (users is null) return;
        for (var i = 0; i < users.Count; i++)
        {
            var basic = users[i];
            var coeff = GetCoeff(_rows![basic]!, col);
            _value[basic] += coeff * delta;
        }
    }

    private void PivotAndUpdate(int basic, int col, DeltaRational newBasicVal)
    {
        var rows = _rows!;
        var colUse = _colUse!;
        var oldRow = rows[basic]!;
        var aij = GetCoeff(oldRow, col);
        var invAij = BigRational.One / aij;
        var theta = invAij * (newBasicVal - _value[basic]);

        _value[basic] = newBasicVal;
        _value[col] += theta;

        var affected = _affectedBuf!;
        affected.Clear();
        var colUsers = colUse[col]!;
        for (var i = 0; i < colUsers.Count; i++)
        {
            var other = colUsers[i];
            if (other == basic) continue;
            affected.Add(other);
            var akj = GetCoeff(rows[other]!, col);
            _value[other] += akj * theta;
        }

        for (var i = 0; i < oldRow.Count; i++)
            colUse[oldRow[i].Col]?.Remove(basic);
        rows[basic] = null;

        // Build newRow (sorted by Col ascending) into _mergeBuf, then swap with oldRow to avoid allocation.
        var newRow = _mergeBuf!;
        newRow.Clear();
        var insertedBasic = false;
        for (var i = 0; i < oldRow.Count; i++)
        {
            var (m, aim) = oldRow[i];
            if (m == col) continue;
            if (!insertedBasic && basic < m)
            {
                newRow.Add((basic, invAij));
                insertedBasic = true;
            }
            var c = -(aim * invAij);
            if (!c.IsZero) newRow.Add((m, c));
        }
        if (!insertedBasic)
            newRow.Add((basic, invAij));

        _mergeBuf = oldRow;
        _flags[basic] = (byte)(_flags[basic] & ~FlagIsBasic);
        _flags[col] |= FlagIsBasic;

        colUsers.Clear();
        colUse[basic] = colUsers;
        colUse[col] = null;
        rows[col] = newRow;
        for (var i = 0; i < newRow.Count; i++)
            (colUse[newRow[i].Col] ??= new List<int>(2)).Add(col);

        for (var a = 0; a < affected.Count; a++)
        {
            var other = affected[a];
            var otherRow = rows[other]!;
            if (!TryGetCoeff(otherRow, col, out var akj)) continue;

            var merged = _mergeBuf!;
            merged.Clear();
            var i = 0;
            var j = 0;
            while (i < otherRow.Count && j < newRow.Count)
            {
                var (c1, v1) = otherRow[i];
                if (c1 == col) { i++; continue; }
                var (c2, v2) = newRow[j];
                if (c1 < c2)
                {
                    merged.Add((c1, v1));
                    i++;
                }
                else if (c2 < c1)
                {
                    var prod = akj * v2;
                    if (!prod.IsZero)
                    {
                        merged.Add((c2, prod));
                        (colUse[c2] ??= new List<int>(2)).Add(other);
                    }
                    j++;
                }
                else
                {
                    var sum = v1 + akj * v2;
                    if (sum.IsZero)
                        colUse[c1]?.Remove(other);
                    else
                        merged.Add((c1, sum));
                    i++;
                    j++;
                }
            }
            while (i < otherRow.Count)
            {
                var (c1, v1) = otherRow[i++];
                if (c1 != col) merged.Add((c1, v1));
            }
            while (j < newRow.Count)
            {
                var (c2, v2) = newRow[j++];
                var prod = akj * v2;
                if (!prod.IsZero)
                {
                    merged.Add((c2, prod));
                    (colUse[c2] ??= new List<int>(2)).Add(other);
                }
            }

            rows[other] = merged;
            _mergeBuf = otherRow;
        }
    }

    private static BigRational GetCoeff(List<(int Col, BigRational Coeff)> row, int col)
    {
        for (var i = 0; i < row.Count; i++)
        {
            if (row[i].Col == col) return row[i].Coeff;
        }
        return BigRational.Zero;
    }

    private static bool TryGetCoeff(List<(int Col, BigRational Coeff)> row, int col, out BigRational coeff)
    {
        for (var i = 0; i < row.Count; i++)
        {
            if (row[i].Col == col)
            {
                coeff = row[i].Coeff;
                return true;
            }
        }
        coeff = BigRational.Zero;
        return false;
    }

    private static void AddSortedCoeff(List<(int Col, BigRational Coeff)> row, int col, BigRational coeff)
    {
        if (coeff.IsZero) return;
        for (var i = 0; i < row.Count; i++)
        {
            var cur = row[i].Col;
            if (cur == col)
            {
                var sum = row[i].Coeff + coeff;
                if (sum.IsZero) row.RemoveAt(i);
                else row[i] = (col, sum);
                return;
            }
            if (cur > col)
            {
                row.Insert(i, (col, coeff));
                return;
            }
        }
        row.Add((col, coeff));
    }

    private static int ComputeTermsHash(ReadOnlySpan<(int Var, BigRational Coeff)> terms)
    {
        var hc = new HashCode();
        hc.Add(terms.Length);
        for (var i = 0; i < terms.Length; i++)
        {
            hc.Add(terms[i].Var);
            hc.Add(terms[i].Coeff);
        }
        return hc.ToHashCode();
    }

    private static bool TermsEqual((int Var, BigRational Coeff)[] existing, ReadOnlySpan<(int Var, BigRational Coeff)> terms)
    {
        if (existing.Length != terms.Length) return false;
        for (var i = 0; i < terms.Length; i++)
        {
            if (existing[i].Var != terms[i].Var || existing[i].Coeff != terms[i].Coeff)
                return false;
        }
        return true;
    }
}
