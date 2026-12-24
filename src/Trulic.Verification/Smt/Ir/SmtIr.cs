using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Trulic.Verification.Smt.Ir;

internal enum SmtSortKind : byte
{
    Int,
    Real,
    Bool,
    Uninterpreted,
    Seq,
}

internal enum SmtDeclKind : byte
{
    Uninterpreted,
    Internal,
}

/// <summary>
/// Incrementally maintained feature flags on every managed <see cref="Expr"/>.
/// Checking whether a query is eligible for the internal solver is a single bitwise AND.
/// </summary>
[Flags]
internal enum TermFeatures : ushort
{
    None = 0,
    HasInt = 1 << 0,
    HasReal = 1 << 1,
    HasBool = 1 << 2,
    HasIte = 1 << 3,
    HasHeldExactly = 1 << 4,
    HasUninterpApp = 1 << 5,
    HasUninterpEq = 1 << 6,
    HasDistinct = 1 << 7,
    HasNonLinear = 1 << 8,
    HasDivModFloor = 1 << 9,
    HasSeq = 1 << 10,
    HasIsInt = 1 << 11,
    HasQuantifier = 1 << 12,
    HasIntRealMix = 1 << 13,
}

internal enum ExprKind : byte
{
    True,
    False,
    IntNum,
    RatNum,
    Const,
    App,
    Not,
    And,
    Or,
    Implies,
    Iff,
    Ite,
    Eq,
    Distinct,
    Add,
    Sub,
    Mul,
    Div,
    Mod,
    UnaryMinus,
    Lt,
    Le,
    Gt,
    Ge,
    Int2Real,
    Real2Int,
    IsInt,
    HeldExactly,
    SeqLength,
    SeqExtract,
}

internal sealed class Symbol : IEquatable<Symbol>
{
    public string Name { get; }
    public Symbol(string name) => Name = name ?? throw new ArgumentNullException(nameof(name));
    public bool Equals(Symbol? other) => other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is Symbol other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);
    public override string ToString() => Name;
}

internal abstract class Sort : IEquatable<Sort>
{
    public uint Id { get; }
    public Symbol Name { get; }
    public abstract SmtSortKind SortKind { get; }

    protected Sort(uint id, string name)
    {
        Id = id;
        Name = new Symbol(name);
    }

    public abstract bool Equals(Sort? other);
    public override bool Equals(object? obj) => obj is Sort other && Equals(other);
    public abstract override int GetHashCode();
    public static bool operator ==(Sort? a, Sort? b) => ReferenceEquals(a, b) || (a is not null && a.Equals(b));
    public static bool operator !=(Sort? a, Sort? b) => !(a == b);
    public abstract override string ToString();
}

internal sealed class IntSort : Sort
{
    internal IntSort() : base(1, "Int") { }
    public override SmtSortKind SortKind => SmtSortKind.Int;
    public override bool Equals(Sort? other) => other is IntSort;
    public override int GetHashCode() => 1;
    public override string ToString() => "Int";
}

internal sealed class RealSort : Sort
{
    internal RealSort() : base(2, "Real") { }
    public override SmtSortKind SortKind => SmtSortKind.Real;
    public override bool Equals(Sort? other) => other is RealSort;
    public override int GetHashCode() => 2;
    public override string ToString() => "Real";
}

internal sealed class BoolSort : Sort
{
    internal BoolSort() : base(3, "Bool") { }
    public override SmtSortKind SortKind => SmtSortKind.Bool;
    public override bool Equals(Sort? other) => other is BoolSort;
    public override int GetHashCode() => 3;
    public override string ToString() => "Bool";
}

internal sealed class UninterpretedSort : Sort
{
    internal UninterpretedSort(uint id, string name) : base(id, name) { }
    public override SmtSortKind SortKind => SmtSortKind.Uninterpreted;
    public override bool Equals(Sort? other) =>
        other is UninterpretedSort u && string.Equals(Name.Name, u.Name.Name, StringComparison.Ordinal);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name.Name);
    public override string ToString() => SmtLib2Emitter.FormatSymbol(Name.Name);
}

internal sealed class SeqSort : Sort
{
    public Sort ElementSort { get; }

    internal SeqSort(uint id, Sort elementSort) : base(id, $"(Seq {elementSort})")
    {
        ElementSort = elementSort;
    }

    public override SmtSortKind SortKind => SmtSortKind.Seq;
    public override bool Equals(Sort? other) => other is SeqSort s && ElementSort.Equals(s.ElementSort);
    public override int GetHashCode() => HashCode.Combine(4, ElementSort);
    public override string ToString() => $"(Seq {ElementSort})";
}

internal sealed class FuncDecl : IEquatable<FuncDecl>
{
    public uint Id { get; }
    public Symbol Name { get; }
    public Sort[] Domain { get; }
    public Sort Range { get; }
    public SmtDeclKind DeclKind { get; }

    internal FuncDecl(uint id, string name, Sort[] domain, Sort range, SmtDeclKind declKind = SmtDeclKind.Uninterpreted)
    {
        Id = id;
        Name = new Symbol(name);
        Domain = domain;
        Range = range;
        DeclKind = declKind;
    }

    public bool IsUninterpreted => DeclKind == SmtDeclKind.Uninterpreted;

    public bool Equals(FuncDecl? other) =>
        other is not null
        && Id == other.Id
        && DeclKind == other.DeclKind
        && string.Equals(Name.Name, other.Name.Name, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is FuncDecl other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Id, Name.Name);
    public override string ToString() => Name.Name;
}

internal class Expr : IEquatable<Expr>
{
    internal static readonly Expr[] EmptyArgs = Array.Empty<Expr>();
    private static readonly FuncDecl BuiltinDecl = new(0, "", Array.Empty<Sort>(), Context.SharedBoolSort, SmtDeclKind.Internal);

    public uint Id { get; }
    public ExprKind Kind { get; }
    public Sort Sort { get; }
    public Expr[] Args { get; }
    public FuncDecl FuncDecl { get; }
    public TermFeatures Features { get; }

    internal Expr(uint id, ExprKind kind, Sort sort, Expr[] args, TermFeatures features, FuncDecl? decl = null)
    {
        Id = id;
        Kind = kind;
        Sort = sort;
        Args = args;
        Features = features;
        FuncDecl = decl ?? BuiltinDecl;
    }

    public bool IsBool => Sort is BoolSort;
    public bool IsInt => Sort is IntSort;
    public bool IsReal => Sort is RealSort;
    public bool IsTrue => Kind == ExprKind.True;
    public bool IsFalse => Kind == ExprKind.False;
    public bool IsEq => Kind == ExprKind.Eq;
    public bool IsDistinct => Kind == ExprKind.Distinct;
    public bool IsITE => Kind == ExprKind.Ite;
    public bool IsOr => Kind == ExprKind.Or;
    public bool IsAnd => Kind == ExprKind.And;
    public bool IsNot => Kind == ExprKind.Not;
    public bool IsNumeral => Kind is ExprKind.IntNum or ExprKind.RatNum;
    public bool IsConst => Kind == ExprKind.Const;
    public bool IsApp => Kind is not (ExprKind.True or ExprKind.False or ExprKind.IntNum or ExprKind.RatNum);

    public Expr Simplify() => ConstantFolder.Fold(this);

    public bool Equals(Expr? other) => ReferenceEquals(this, other) || (other is not null && Id == other.Id && Kind == other.Kind && StructuralEquals(other));

    private bool StructuralEquals(Expr other)
    {
        if (!Sort.Equals(other.Sort)) return false;
        if (Kind != other.Kind) return false;
        if (this is IntNum ia && other is IntNum ib) return ia.Value == ib.Value;
        if (this is RatNum ra && other is RatNum rb) return ra.Value == rb.Value;
        if (!FuncDecl.Equals(other.FuncDecl)) return false;
        if (Args.Length != other.Args.Length) return false;
        for (var i = 0; i < Args.Length; i++)
            if (!Args[i].Equals(other.Args[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is Expr other && Equals(other);
    public override int GetHashCode() => (int)Id;

    public override string ToString() => SmtLib2Emitter.EmitExpr(this);
}

internal class BoolExpr : Expr
{
    internal BoolExpr(uint id, ExprKind kind, Expr[] args, TermFeatures features, FuncDecl? decl = null)
        : base(id, kind, Context.SharedBoolSort, args, features | TermFeatures.HasBool, decl) { }
}

internal abstract class ArithExpr : Expr
{
    internal ArithExpr(uint id, ExprKind kind, Sort sort, Expr[] args, TermFeatures features, FuncDecl? decl = null)
        : base(id, kind, sort, args, features, decl) { }
}

internal class IntExpr : ArithExpr
{
    internal IntExpr(uint id, ExprKind kind, Expr[] args, TermFeatures features, FuncDecl? decl = null)
        : base(id, kind, Context.SharedIntSort, args, features | TermFeatures.HasInt, decl) { }
}

internal class RealExpr : ArithExpr
{
    internal RealExpr(uint id, ExprKind kind, Expr[] args, TermFeatures features, FuncDecl? decl = null)
        : base(id, kind, Context.SharedRealSort, args, features | TermFeatures.HasReal, decl) { }
}

internal sealed class IntNum : IntExpr
{
    public BigRational Value { get; }
    public BigInteger BigInteger => Value.Numerator;
    public long Int64 => Value.TryGetInt64(out var small) ? small : (long)Value.Numerator;

    internal IntNum(uint id, long value)
        : base(id, ExprKind.IntNum, EmptyArgs, TermFeatures.HasInt)
    {
        Value = BigRational.FromInt64(value);
    }

    internal IntNum(uint id, BigInteger value)
        : base(id, ExprKind.IntNum, EmptyArgs, TermFeatures.HasInt)
    {
        Value = BigRational.FromBigInteger(value);
    }

    internal IntNum(uint id, BigRational value)
        : base(id, ExprKind.IntNum, EmptyArgs, TermFeatures.HasInt)
    {
        Value = value;
    }
}

internal sealed class RatNum : RealExpr
{
    private IntNum? _numerator;
    private IntNum? _denominator;

    public BigRational Value { get; }
    public BigInteger BigIntNumerator => Value.Numerator;
    public BigInteger BigIntDenominator => Value.Denominator;
    public IntNum Numerator => _numerator ??= new IntNum(0, Value.Numerator);
    public IntNum Denominator => _denominator ??= new IntNum(0, Value.Denominator);

    internal RatNum(uint id, BigRational value)
        : base(id, ExprKind.RatNum, EmptyArgs, TermFeatures.HasReal)
    {
        Value = value;
    }

    public override string ToString() => Value.ToModelString();
}

internal sealed class SeqExpr : Expr
{
    internal SeqExpr(uint id, ExprKind kind, Sort sort, Expr[] args, TermFeatures features, FuncDecl? decl = null)
        : base(id, kind, sort, args, features | TermFeatures.HasSeq, decl) { }
}

/// <summary>
/// Lightweight, 100% managed SMT term factory replacing parent-side <c>Microsoft.Z3.Context</c>.
/// Zero native memory, zero P/Invoke, zero GC pressure on disposal, O(1) feature tracking.
/// </summary>
internal sealed class Context : IDisposable
{
    internal static readonly IntSort SharedIntSort = new();
    internal static readonly RealSort SharedRealSort = new();
    internal static readonly BoolSort SharedBoolSort = new();
    private static readonly BoolExpr SharedTrueExpr = new(1, ExprKind.True, Expr.EmptyArgs, TermFeatures.HasBool);
    private static readonly BoolExpr SharedFalseExpr = new(2, ExprKind.False, Expr.EmptyArgs, TermFeatures.HasBool);
    private static readonly IntNum[] SharedSmallInts = BuildSharedSmallInts();
    private static readonly RatNum SharedZeroRat = new(67, BigRational.Zero);
    private static readonly RatNum SharedOneRat = new(68, BigRational.One);

    private static IntNum[] BuildSharedSmallInts()
    {
        var arr = new IntNum[64];
        for (var i = 0; i < arr.Length; i++)
            arr[i] = new IntNum((uint)(3 + i), i);
        return arr;
    }

    private uint _nextExprId = 69;
    private uint _nextSortId = 10;
    private uint _nextFuncId = 1;
    private int _freshCounter;

    private Dictionary<string, UninterpretedSort>? _uninterpSorts;
    private Dictionary<Sort, SeqSort>? _seqSorts;
    private Dictionary<(string Name, Sort Sort), Expr>? _consts;
    private Dictionary<(string Name, uint DomainId, uint RangeId), FuncDecl>? _funcDecls1;
    private Dictionary<(string Name, Sort Range, string DomainKey), FuncDecl>? _funcDecls;
    private Dictionary<(uint DeclId, uint Arg0Id), Expr>? _apps1;
    private Dictionary<(uint DeclId, string ArgIds), Expr>? _apps;
    private Dictionary<long, IntNum>? _smallInts;
    private Dictionary<BigRational, RatNum>? _rats;

    public BoolExpr TrueExpr { get; } = SharedTrueExpr;
    public BoolExpr FalseExpr { get; } = SharedFalseExpr;

    public Context() : this(null) { }

    public Context(Dictionary<string, string>? settings)
    {
        _ = settings;
    }

    public IntSort IntSort { get; } = SharedIntSort;
    public RealSort RealSort { get; } = SharedRealSort;
    public BoolSort BoolSort { get; } = SharedBoolSort;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Matches Z3 Context.MkSymbol instance factory surface.")]
    public Symbol MkSymbol(string name) => new(name);

    public UninterpretedSort MkUninterpretedSort(string name)
    {
        _uninterpSorts ??= new Dictionary<string, UninterpretedSort>(StringComparer.Ordinal);
        if (!_uninterpSorts.TryGetValue(name, out var sort))
        {
            sort = new UninterpretedSort(_nextSortId++, name);
            _uninterpSorts[name] = sort;
        }
        return sort;
    }

    public SeqSort MkSeqSort(Sort elementSort)
    {
        _seqSorts ??= new Dictionary<Sort, SeqSort>();
        if (!_seqSorts.TryGetValue(elementSort, out var sort))
        {
            sort = new SeqSort(_nextSortId++, elementSort);
            _seqSorts[elementSort] = sort;
        }
        return sort;
    }

    public FuncDecl MkFuncDecl(string name, Sort domain, Sort range)
    {
        _funcDecls1 ??= new Dictionary<(string, uint, uint), FuncDecl>();
        var key = (name, domain.Id, range.Id);
        if (_funcDecls1.TryGetValue(key, out var existing))
            return existing;
        var decl = new FuncDecl(_nextFuncId++, name, [domain], range);
        _funcDecls1[key] = decl;
        return decl;
    }

    public FuncDecl MkFuncDecl(string name, Sort[] domain, Sort range)
    {
        if (domain.Length == 1)
            return MkFuncDecl(name, domain[0], range);
        _funcDecls ??= new Dictionary<(string, Sort, string), FuncDecl>();
        var domainKey = string.Join(",", domain.Select(d => d.Id.ToString(CultureInfo.InvariantCulture)));
        if (_funcDecls.TryGetValue((name, range, domainKey), out var existing))
            return existing;
        var decl = new FuncDecl(_nextFuncId++, name, domain, range);
        _funcDecls[(name, range, domainKey)] = decl;
        return decl;
    }

    public FuncDecl MkFuncDecl(Symbol name, Sort[] domain, Sort range) =>
        MkFuncDecl(name.Name, domain, range);

    public Expr MkConst(string name, Sort range)
    {
        _consts ??= new Dictionary<(string, Sort), Expr>();
        if (_consts.TryGetValue((name, range), out var existing))
            return existing;
        var decl = new FuncDecl(_nextFuncId++, name, Array.Empty<Sort>(), range);
        var expr = Wrap(ExprKind.Const, range, Expr.EmptyArgs, SortFeature(range), decl);
        _consts[(name, range)] = expr;
        return expr;
    }

    public Expr MkConst(Symbol name, Sort range) => MkConst(name.Name, range);
    public IntExpr MkIntConst(string name) => (IntExpr)MkConst(name, IntSort);
    public RealExpr MkRealConst(string name) => (RealExpr)MkConst(name, RealSort);
    public BoolExpr MkBoolConst(string name) => (BoolExpr)MkConst(name, BoolSort);

    public Expr MkFreshConst(string prefix, Sort range)
    {
        var name = $"{prefix}!{_freshCounter++}";
        return MkConst(name, range);
    }

    public Expr MkApp(FuncDecl decl, Expr arg0)
    {
        _apps1 ??= new Dictionary<(uint, uint), Expr>();
        var key = (decl.Id, arg0.Id);
        if (_apps1.TryGetValue(key, out var existing))
            return existing;
        var features = SortFeature(decl.Range) | TermFeatures.HasUninterpApp | arg0.Features;
        var created = Wrap(ExprKind.App, decl.Range, [arg0], features, decl);
        _apps1[key] = created;
        return created;
    }

    public Expr MkApp(FuncDecl decl, params Expr[] args)
    {
        if (args.Length == 1)
            return MkApp(decl, args[0]);
        _apps ??= new Dictionary<(uint, string), Expr>();
        var argKey = args.Length switch
        {
            0 => "",
            2 => string.Create(CultureInfo.InvariantCulture, $"{args[0].Id},{args[1].Id}"),
            _ => string.Join(",", args.Select(a => a.Id.ToString(CultureInfo.InvariantCulture))),
        };
        if (_apps.TryGetValue((decl.Id, argKey), out var existing))
            return existing;
        var features = SortFeature(decl.Range) | TermFeatures.HasUninterpApp;
        for (var i = 0; i < args.Length; i++)
            features |= args[i].Features;
        var created = Wrap(ExprKind.App, decl.Range, args, features, decl);
        _apps[(decl.Id, argKey)] = created;
        return created;
    }

    public BoolExpr MkTrue() => TrueExpr;
    public BoolExpr MkFalse() => FalseExpr;
    public BoolExpr MkBool(bool value) => value ? TrueExpr : FalseExpr;

    public IntNum MkInt(int value) => MkInt((long)value);

    public IntNum MkInt(long value)
    {
        if ((ulong)value < (ulong)SharedSmallInts.Length)
            return SharedSmallInts[value];
        _smallInts ??= new Dictionary<long, IntNum>();
        if (_smallInts.TryGetValue(value, out var cached))
            return cached;
        var num = new IntNum(_nextExprId++, value);
        _smallInts[value] = num;
        return num;
    }

    public IntNum MkInt(string value)
    {
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var small))
            return MkInt(small);
        var big = BigInteger.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
        return new IntNum(_nextExprId++, big);
    }

    internal IntNum MkInt(BigInteger value)
    {
        if (value >= long.MinValue && value <= long.MaxValue)
            return MkInt((long)value);
        return new IntNum(_nextExprId++, value);
    }

    public RatNum MkReal(int value) => MkReal(BigRational.FromInt64(value));
    public RatNum MkReal(long value) => MkReal(BigRational.FromInt64(value));
    public RatNum MkReal(int num, int den) => MkReal(BigRational.Create(num, den));
    public RatNum MkReal(string value) => MkReal(BigRational.Parse(value));

    internal RatNum MkReal(BigRational value)
    {
        if (value.IsZero) return SharedZeroRat;
        if (value.IsOne) return SharedOneRat;
        _rats ??= new Dictionary<BigRational, RatNum>();
        if (_rats.TryGetValue(value, out var cached))
            return cached;
        var num = new RatNum(_nextExprId++, value);
        _rats[value] = num;
        return num;
    }

    public Expr MkNumeral(string value, Sort sort) => sort switch
    {
        Ir.IntSort => MkInt(value),
        Ir.RealSort => MkReal(value),
        _ => throw new InvalidOperationException($"Cannot make numeral of sort {sort}."),
    };

    public BoolExpr MkNot(BoolExpr a) =>
        new(_nextExprId++, ExprKind.Not, [a], a.Features | TermFeatures.HasBool);

    public BoolExpr MkAnd(BoolExpr a, BoolExpr b) =>
        new(_nextExprId++, ExprKind.And, [a, b], a.Features | b.Features | TermFeatures.HasBool);

    public BoolExpr MkAnd(params BoolExpr[] terms) => MkAndCore(terms);
    public BoolExpr MkAnd(IEnumerable<BoolExpr> terms) => MkAndCore(terms is BoolExpr[] arr ? arr : terms.ToArray());

    private BoolExpr MkAndCore(BoolExpr[] terms)
    {
        if (terms.Length == 0) return SharedTrueExpr;
        if (terms.Length == 1) return terms[0];
        var args = new Expr[terms.Length];
        var features = TermFeatures.HasBool;
        for (var i = 0; i < terms.Length; i++)
        {
            args[i] = terms[i];
            features |= terms[i].Features;
        }
        return new BoolExpr(_nextExprId++, ExprKind.And, args, features);
    }

    public BoolExpr MkOr(BoolExpr a, BoolExpr b) =>
        new(_nextExprId++, ExprKind.Or, [a, b], a.Features | b.Features | TermFeatures.HasBool);

    public BoolExpr MkOr(params BoolExpr[] terms) => MkOrCore(terms);
    public BoolExpr MkOr(IEnumerable<BoolExpr> terms) => MkOrCore(terms is BoolExpr[] arr ? arr : terms.ToArray());

    private BoolExpr MkOrCore(BoolExpr[] terms)
    {
        if (terms.Length == 0) return SharedFalseExpr;
        if (terms.Length == 1) return terms[0];
        var args = new Expr[terms.Length];
        var features = TermFeatures.HasBool;
        for (var i = 0; i < terms.Length; i++)
        {
            args[i] = terms[i];
            features |= terms[i].Features;
        }
        return new BoolExpr(_nextExprId++, ExprKind.Or, args, features);
    }

    public BoolExpr MkImplies(BoolExpr a, BoolExpr b) =>
        new(_nextExprId++, ExprKind.Implies, [a, b], a.Features | b.Features | TermFeatures.HasBool);

    public BoolExpr MkIff(BoolExpr a, BoolExpr b) =>
        new(_nextExprId++, ExprKind.Iff, [a, b], a.Features | b.Features | TermFeatures.HasBool);

    public Expr MkITE(BoolExpr cond, Expr thenExpr, Expr elseExpr)
    {
        var features = cond.Features | thenExpr.Features | elseExpr.Features | TermFeatures.HasIte;
        // As in `MkAdd`, one Real operand makes the term Real: an Int term would drop each fraction of the other branch.
        var sort = thenExpr.IsInt && elseExpr.IsReal ? RealSort : thenExpr.Sort;
        return Wrap(ExprKind.Ite, sort, [cond, thenExpr, elseExpr], features);
    }

    public BoolExpr MkEq(Expr a, Expr b)
    {
        var features = a.Features | b.Features;
        if (a.Sort is UninterpretedSort) features |= TermFeatures.HasUninterpEq;
        if (a.Sort is SeqSort) features |= TermFeatures.HasSeq;
        return new BoolExpr(_nextExprId++, ExprKind.Eq, [a, b], features);
    }

    public BoolExpr MkDistinct(params Expr[] args)
    {
        if (args.Length <= 1) return TrueExpr;
        var features = TermFeatures.HasBool | TermFeatures.HasDistinct;
        foreach (var a in args)
        {
            features |= a.Features;
            if (a.Sort is UninterpretedSort) features |= TermFeatures.HasUninterpEq;
        }
        return new BoolExpr(_nextExprId++, ExprKind.Distinct, args, features);
    }

    public ArithExpr MkUnaryMinus(ArithExpr a)
    {
        if (a is IntNum ia) return MkInt(-ia.BigInteger);
        if (a is RatNum ra) return MkReal(-ra.Value);
        if (a.Kind == ExprKind.UnaryMinus) return (ArithExpr)a.Args[0];
        return (ArithExpr)Wrap(ExprKind.UnaryMinus, a.Sort, [a], a.Features);
    }

    public ArithExpr MkAdd(ArithExpr a, ArithExpr b)
    {
        if (a is IntNum ia && b is IntNum ib) return MkInt(ia.Value + ib.Value);
        if (a is RatNum ra && b is RatNum rb) return MkReal(ra.Value + rb.Value);
        var isReal = a.IsReal || b.IsReal;
        if (IsZeroLiteral(a) && b.IsReal == isReal) return b;
        if (IsZeroLiteral(b) && a.IsReal == isReal) return a;
        return (ArithExpr)Wrap(ExprKind.Add, isReal ? RealSort : IntSort, [a, b], a.Features | b.Features);
    }

    public ArithExpr MkAdd(params ArithExpr[] args)
    {
        if (args.Length == 0) return MkInt(0);
        if (args.Length == 1) return args[0];
        if (args.Length == 2) return MkAdd(args[0], args[1]);
        var isReal = false;
        var features = TermFeatures.None;
        foreach (var a in args)
        {
            if (a.IsReal) isReal = true;
            features |= a.Features;
        }
        var exprArgs = new Expr[args.Length];
        for (var i = 0; i < args.Length; i++) exprArgs[i] = args[i];
        return (ArithExpr)Wrap(ExprKind.Add, isReal ? RealSort : IntSort, exprArgs, features);
    }

    public ArithExpr MkSub(ArithExpr a, ArithExpr b)
    {
        if (a is IntNum ia && b is IntNum ib) return MkInt(ia.Value - ib.Value);
        if (a is RatNum ra && b is RatNum rb) return MkReal(ra.Value - rb.Value);
        var isReal = a.IsReal || b.IsReal;
        if (IsZeroLiteral(b) && a.IsReal == isReal) return a;
        return (ArithExpr)Wrap(ExprKind.Sub, isReal ? RealSort : IntSort, [a, b], a.Features | b.Features);
    }

    public ArithExpr MkSub(params ArithExpr[] args)
    {
        if (args.Length == 0) return MkInt(0);
        if (args.Length == 1) return args[0];
        if (args.Length == 2) return MkSub(args[0], args[1]);
        var isReal = false;
        var features = TermFeatures.None;
        foreach (var a in args)
        {
            if (a.IsReal) isReal = true;
            features |= a.Features;
        }
        var exprArgs = new Expr[args.Length];
        for (var i = 0; i < args.Length; i++) exprArgs[i] = args[i];
        return (ArithExpr)Wrap(ExprKind.Sub, isReal ? RealSort : IntSort, exprArgs, features);
    }

    public ArithExpr MkMul(ArithExpr a, ArithExpr b)
    {
        if (a is IntNum ia && b is IntNum ib) return MkInt(ia.Value * ib.Value);
        if (a is RatNum ra && b is RatNum rb) return MkReal(ra.Value * rb.Value);
        var isReal = a.IsReal || b.IsReal;
        if (IsZeroLiteral(a) || IsZeroLiteral(b)) return isReal ? MkReal(0) : MkInt(0);
        if (IsOneLiteral(a) && b.IsReal == isReal) return b;
        if (IsOneLiteral(b) && a.IsReal == isReal) return a;
        var features = a.Features | b.Features;
        if (!a.IsNumeral && !b.IsNumeral)
            features |= TermFeatures.HasNonLinear;
        return (ArithExpr)Wrap(ExprKind.Mul, isReal ? RealSort : IntSort, [a, b], features);
    }

    public ArithExpr MkMul(params ArithExpr[] args)
    {
        if (args.Length == 0) return MkInt(1);
        if (args.Length == 1) return args[0];
        if (args.Length == 2) return MkMul(args[0], args[1]);
        var isReal = false;
        var features = TermFeatures.None;
        var nonConstantCount = 0;
        foreach (var a in args)
        {
            if (a.IsReal) isReal = true;
            features |= a.Features;
            if (!a.IsNumeral) nonConstantCount++;
        }
        if (nonConstantCount >= 2)
            features |= TermFeatures.HasNonLinear;
        var exprArgs = new Expr[args.Length];
        for (var i = 0; i < args.Length; i++) exprArgs[i] = args[i];
        return (ArithExpr)Wrap(ExprKind.Mul, isReal ? RealSort : IntSort, exprArgs, features);
    }

    private IntNum MkInt(BigRational value) =>
        value.TryGetInt64(out var small) ? MkInt(small) : new IntNum(_nextExprId++, value);

    public ArithExpr MkDiv(ArithExpr a, ArithExpr b)
    {
        var isReal = a.IsReal || b.IsReal;
        var features = a.Features | b.Features;
        if (isReal)
        {
            if (a is RatNum ra && b is RatNum rb && !rb.Value.IsZero)
                return MkReal(ra.Value / rb.Value);
            if (b is RatNum rdiv && !rdiv.Value.IsZero)
            {
                if (rdiv.Value.IsOne) return a;
                // Division by a nonzero constant rational is linear!
                return (ArithExpr)Wrap(ExprKind.Div, RealSort, [a, b], features);
            }
            features |= TermFeatures.HasNonLinear;
            return (ArithExpr)Wrap(ExprKind.Div, RealSort, [a, b], features);
        }
        features |= TermFeatures.HasDivModFloor;
        return (ArithExpr)Wrap(ExprKind.Div, IntSort, [a, b], features);
    }

    public IntExpr MkMod(IntExpr a, IntExpr b)
    {
        var features = a.Features | b.Features | TermFeatures.HasDivModFloor;
        return new IntExpr(_nextExprId++, ExprKind.Mod, [a, b], features);
    }

    public BoolExpr MkLt(ArithExpr a, ArithExpr b)
    {
        if (a is IntNum ia && b is IntNum ib) return MkBool(ia.Value < ib.Value);
        if (a is RatNum ra && b is RatNum rb) return MkBool(ra.Value < rb.Value);
        return new BoolExpr(_nextExprId++, ExprKind.Lt, [a, b], a.Features | b.Features);
    }

    public BoolExpr MkLe(ArithExpr a, ArithExpr b)
    {
        if (a is IntNum ia && b is IntNum ib) return MkBool(ia.Value <= ib.Value);
        if (a is RatNum ra && b is RatNum rb) return MkBool(ra.Value <= rb.Value);
        return new BoolExpr(_nextExprId++, ExprKind.Le, [a, b], a.Features | b.Features);
    }

    public BoolExpr MkGt(ArithExpr a, ArithExpr b)
    {
        if (a is IntNum ia && b is IntNum ib) return MkBool(ia.Value > ib.Value);
        if (a is RatNum ra && b is RatNum rb) return MkBool(ra.Value > rb.Value);
        return new BoolExpr(_nextExprId++, ExprKind.Gt, [a, b], a.Features | b.Features);
    }

    public BoolExpr MkGe(ArithExpr a, ArithExpr b)
    {
        if (a is IntNum ia && b is IntNum ib) return MkBool(ia.Value >= ib.Value);
        if (a is RatNum ra && b is RatNum rb) return MkBool(ra.Value >= rb.Value);
        return new BoolExpr(_nextExprId++, ExprKind.Ge, [a, b], a.Features | b.Features);
    }

    public RealExpr MkInt2Real(IntExpr a)
    {
        if (a is IntNum ia) return MkReal(ia.Value);
        return new RealExpr(_nextExprId++, ExprKind.Int2Real, [a], a.Features | TermFeatures.HasReal | TermFeatures.HasIntRealMix);
    }

    public IntExpr MkReal2Int(RealExpr a)
    {
        if (a is RatNum ra) return MkInt(ra.Value.FloorRational());
        return new IntExpr(_nextExprId++, ExprKind.Real2Int, [a], a.Features | TermFeatures.HasDivModFloor);
    }

    public BoolExpr MkIsInteger(RealExpr a)
    {
        if (a is RatNum ra) return MkBool(ra.Value.IsInteger);
        return new BoolExpr(_nextExprId++, ExprKind.IsInt, [a], a.Features | TermFeatures.HasIsInt);
    }

    /// <summary>
    /// Native Trulic <c>HeldExactly(term)</c> predicate (exact .NET <see cref="decimal"/> representability).
    /// Constant-folds immediately for literals; treated natively by the internal solver; expands to the
    /// 29-way <c>is_int</c> disjunction only when serialized to SMT-LIB2 for Z3.
    /// </summary>
    public BoolExpr MkHeldExactly(ArithExpr term)
    {
        var folded = ConstantFolder.Fold(term);
        if (folded is IntNum ia)
            return MkBool(ia.Value.IsExactDecimal());
        if (folded is RatNum ra)
            return MkBool(ra.Value.IsExactDecimal());
        return new BoolExpr(_nextExprId++, ExprKind.HeldExactly, [term], term.Features | TermFeatures.HasHeldExactly);
    }

    public IntExpr MkLength(SeqExpr seq) =>
        new(_nextExprId++, ExprKind.SeqLength, [seq], seq.Features | TermFeatures.HasSeq);

    public SeqExpr MkExtract(SeqExpr seq, IntExpr offset, IntExpr length) =>
        new(_nextExprId++, ExprKind.SeqExtract, seq.Sort, [seq, offset, length],
            seq.Features | offset.Features | length.Features | TermFeatures.HasSeq);

    public Solver MkSolver() => new(this);

    private Expr Wrap(ExprKind kind, Sort sort, Expr[] args, TermFeatures features, FuncDecl? decl = null) => sort switch
    {
        Ir.BoolSort => new BoolExpr(_nextExprId++, kind, args, features, decl),
        Ir.IntSort => new IntExpr(_nextExprId++, kind, args, features, decl),
        Ir.RealSort => new RealExpr(_nextExprId++, kind, args, features, decl),
        SeqSort => new SeqExpr(_nextExprId++, kind, sort, args, features, decl),
        _ => new Expr(_nextExprId++, kind, sort, args, features, decl),
    };

    private static TermFeatures SortFeature(Sort sort) => sort switch
    {
        Ir.IntSort => TermFeatures.HasInt,
        Ir.RealSort => TermFeatures.HasReal,
        Ir.BoolSort => TermFeatures.HasBool,
        SeqSort => TermFeatures.HasSeq,
        _ => TermFeatures.None,
    };

    private static bool IsZeroLiteral(ArithExpr expr) =>
        (expr is IntNum i && i.Value.IsZero) || (expr is RatNum r && r.Value.IsZero);

    private static bool IsOneLiteral(ArithExpr expr) =>
        (expr is IntNum i && i.Value.IsOne) || (expr is RatNum r && r.Value.IsOne);

    public void Dispose()
    {
        // Pure managed arena: nothing native to free, zero GC.Collect() calls!
    }
}

/// <summary>
/// Lightweight managed assertion stack replacing parent-side <c>Microsoft.Z3.Solver</c>.
/// </summary>
internal sealed class Solver : IDisposable
{
    private readonly Context _context;
    private readonly List<BoolExpr> _assertions = new();
    private Stack<int>? _floors;

    internal Solver(Context context) => _context = context;

    public BoolExpr[] Assertions => _assertions.ToArray();
    internal IReadOnlyList<BoolExpr> AssertionList => _assertions;

    public void Assert(BoolExpr constraint) => _assertions.Add(constraint);

    public void Assert(params BoolExpr[] constraints)
    {
        for (var i = 0; i < constraints.Length; i++)
            _assertions.Add(constraints[i]);
    }

    public void Push() => (_floors ??= new Stack<int>()).Push(_assertions.Count);

    public void Pop()
    {
        var floor = _floors!.Pop();
        _assertions.RemoveRange(floor, _assertions.Count - floor);
    }

    public void Reset()
    {
        _assertions.Clear();
        _floors?.Clear();
    }

    internal Context Context => _context;

    public override string ToString() => SmtLib2Emitter.EmitQuery(_assertions);

    public void Dispose() { }
}

internal static class ConstantFolder
{
    public static Expr Fold(Expr expr)
    {
        switch (expr.Kind)
        {
            case ExprKind.IntNum:
            case ExprKind.RatNum:
            case ExprKind.True:
            case ExprKind.False:
                return expr;
            case ExprKind.UnaryMinus:
                var inner = Fold(expr.Args[0]);
                if (inner is IntNum ii) return new IntNum(expr.Id, -ii.Value);
                if (inner is RatNum ri) return new RatNum(expr.Id, -ri.Value);
                return expr;
            case ExprKind.Int2Real:
                if (Fold(expr.Args[0]) is IntNum iw)
                    return new RatNum(expr.Id, iw.Value);
                return expr;
            case ExprKind.Add:
            case ExprKind.Sub:
            case ExprKind.Mul:
            case ExprKind.Div:
                return FoldArith(expr);
            default:
                return expr;
        }
    }

    private static Expr FoldArith(Expr expr)
    {
        if (expr.IsInt)
        {
            if (expr.Args.Length == 0) return expr;
            if (Fold(expr.Args[0]) is not IntNum first) return expr;
            var acc = first.Value;
            for (var i = 1; i < expr.Args.Length; i++)
            {
                if (Fold(expr.Args[i]) is not IntNum next) return expr;
                acc = expr.Kind switch
                {
                    ExprKind.Add => acc + next.Value,
                    ExprKind.Sub => acc - next.Value,
                    ExprKind.Mul => acc * next.Value,
                    _ => acc,
                };
                if (expr.Kind == ExprKind.Div) return expr;
            }
            return new IntNum(expr.Id, acc);
        }
        if (expr.IsReal)
        {
            if (expr.Args.Length == 0) return expr;
            if (!TryAsRational(Fold(expr.Args[0]), out var acc)) return expr;
            for (var i = 1; i < expr.Args.Length; i++)
            {
                if (!TryAsRational(Fold(expr.Args[i]), out var next)) return expr;
                switch (expr.Kind)
                {
                    case ExprKind.Add: acc += next; break;
                    case ExprKind.Sub: acc -= next; break;
                    case ExprKind.Mul: acc *= next; break;
                    case ExprKind.Div:
                        if (next.IsZero) return expr;
                        acc /= next;
                        break;
                }
            }
            return new RatNum(expr.Id, acc);
        }
        return expr;
    }

    private static bool TryAsRational(Expr e, out BigRational value)
    {
        if (e is RatNum r) { value = r.Value; return true; }
        if (e is IntNum i) { value = i.Value; return true; }
        value = BigRational.Zero;
        return false;
    }
}
