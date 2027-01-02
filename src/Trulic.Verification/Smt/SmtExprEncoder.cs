using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal sealed class SmtExprEncoder
{
    private readonly Context _ctx;
    private readonly Dictionary<(Sort Sort, string DeclaringType, string Member), FuncDecl> _projections = new();
    private readonly List<(uint Receiver, string ReceiverType, string Member, Expr Read)> _inputFieldReads = new();
    private readonly Func<BoundExpr, IReadOnlyDictionary<string, Expr>, Expr>? _fallback;

    private readonly List<BoolExpr> _domainAxioms = new();
    private readonly HashSet<(string Kind, Expr Term)> _domainAxiomSeen = new();

    public IReadOnlyList<BoolExpr> DomainAxioms => _domainAxioms;

    // A check can repeat a representation bound. Omit only the occurrence that came from the check.
    private HashSet<int>? _projectionCheckIndices;

    internal IEnumerable<BoolExpr> DomainWithoutProjectionChecks => _projectionCheckIndices is { } checks
        ? _domainAxioms.Where((_, i) => !checks.Contains(i)) : _domainAxioms;

    private void AddProjectionCheck(BoolExpr axiom)
    {
        (_projectionCheckIndices ??= []).Add(_domainAxioms.Count);
        _domainAxioms.Add(axiom);
    }

    private readonly List<ArithExpr> _decimalInputs = new();
    private readonly HashSet<Expr> _decimalInputSeen = new();

    public IReadOnlyList<ArithExpr> DecimalInputs => _decimalInputs;

    public void NoteDecimalInput(ArithExpr term)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (_decimalInputSeen.Add(term))
        {
            _decimalInputs.Add(term);
            _domainAxioms.Add(HeldExactly(term));
        }
    }

    public IReadOnlyList<(BoolExpr Term, string Record)> RecordAxioms => _recordAxioms;

    private readonly List<(BoolExpr Term, string Record)> _recordAxioms = new();

    internal void RecordCalleeFact(BoolExpr fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        PathFactRecorded?.Invoke(fact);
        if (_domainAxiomSeen.Add(("callee", fact)))
        {
            _domainAxioms.Add(fact);
            _guardedFacts.Add(fact);
        }
    }

    private readonly HashSet<Expr> _guardedFacts = new();

    internal bool IsGuardedFact(BoolExpr fact) => _guardedFacts.Contains(fact);

    internal Action<BoolExpr>? PathFactRecorded { get; set; }

    private ArithExpr Divide(Expr left, Expr right)
    {
        var numerator = ToArith(left);
        var divisor = ToArith(right);
        var realNumerator = numerator is IntExpr wn ? _ctx.MkInt2Real(wn) : numerator;
        var realDivisor = divisor is IntExpr wd ? _ctx.MkInt2Real(wd) : divisor;
        var nonzero = _ctx.MkNot(_ctx.MkEq(realDivisor, _ctx.MkReal(0)));
        var guard = CurrentPathGuard();
        _overflowObligations.Add(new OverflowObligation(realDivisor, new RuntimeRange(0, 0, "divisor"), guard,
            Condition: nonzero, Kind: DefectKind.DivisionByZero, CheckRange: false));
        var result = (ArithExpr)_ctx.MkDiv(realNumerator, realDivisor);
        SeedArithmeticResult(result);
        return result;
    }

    private ArithExpr EncodeRounded(BoundRounded rounded, IReadOnlyDictionary<string, Expr> env)
    {
        var value = ToArith(Encode(rounded.Operand, env));
        var real = value is IntExpr whole ? _ctx.MkInt2Real(whole) : (RealExpr)value;
        if (rounded.Increment is null)
        {
            // Conditional conversions can retag a term; only declared Decimal input axioms justify this shortcut.
            if (value is IntExpr || _decimalInputSeen.Contains(value) && rounded.DecimalPlaces >= 28
                || DecimalGridContains(real, rounded.DecimalPlaces))
            {
                SeedBaseType(real, "Rational");
                return real;
            }
            if (!NumericEvidencePolicy.NumericEvidencePolicyFunctions.EncodesDecimalGrid(rounded.DecimalPlaces))
                throw new EncoderResourceException("decimal grid exceeds the backend numeral encoding budget");
        }
        var gridValue = rounded.Increment is not null
            ? ToArith(Encode(rounded.Increment, env))
            : _ctx.MkReal("1/" + System.Numerics.BigInteger.Pow(10, rounded.DecimalPlaces).ToString(CultureInfo.InvariantCulture));
        var grid = gridValue is IntExpr gi ? _ctx.MkInt2Real(gi) : (RealExpr)gridValue;
        var units = (RealExpr)_ctx.MkDiv(real, grid);
        var floor = _ctx.MkReal2Int(units);
        var lower = _ctx.MkInt2Real(floor);
        var fraction = _ctx.MkSub(units, lower);
        var positive = _ctx.MkGe(units, _ctx.MkReal(0));
        var ceil = _ctx.MkITE(_ctx.MkEq(units, lower), floor, _ctx.MkAdd(floor, _ctx.MkInt(1)));
        var tie = rounded.Mode switch
        {
            "HalfEven" => _ctx.MkEq(_ctx.MkMod(floor, _ctx.MkInt(2)), _ctx.MkInt(1)),
            "HalfUp" => positive,
            _ => _ctx.MkNot(positive),
        };
        Expr selected = rounded.Mode switch
        {
            "Floor" => floor,
            "Ceiling" => ceil,
            "Truncate" => _ctx.MkITE(positive, floor, ceil),
            "Away" => _ctx.MkITE(positive, ceil, floor),
            _ => _ctx.MkITE(_ctx.MkOr(_ctx.MkGt(fraction, _ctx.MkReal("1/2")),
                _ctx.MkAnd(_ctx.MkEq(fraction, _ctx.MkReal("1/2")), tie)),
                _ctx.MkAdd(floor, _ctx.MkInt(1)), floor),
        };
        var result = _ctx.MkMul(_ctx.MkInt2Real((IntExpr)selected), grid);
        SeedBaseType(result, "Rational");
        return result;
    }

    private static bool DecimalGridContains(Expr value, int places)
    {
        if (value.Simplify() is not RatNum number) return false;
        var denominator = System.Numerics.BigInteger.Parse(number.Denominator.ToString(), CultureInfo.InvariantCulture);
        var twos = 0;
        var fives = 0;
        while (denominator % 2 == 0) { denominator /= 2; twos++; }
        while (denominator % 5 == 0) { denominator /= 5; fives++; }
        return denominator.IsOne && places >= Math.Max(twos, fives);
    }

    private readonly List<OverflowObligation> _overflowObligations = new();

    public enum IntWidth
    {
        Unset,

        Bits64,
    }

    public readonly record struct RuntimeRange(decimal Min, decimal Max, string Name);

    public readonly record struct OverflowObligation(
        ArithExpr Term, RuntimeRange Range, BoolExpr? PathGuard,
        BoolExpr? Condition = null, DefectKind Kind = DefectKind.ArithmeticOverflow, bool CheckRange = true);

    public IReadOnlyList<OverflowObligation> OverflowObligations => _overflowObligations;

    internal Status CheckWitness(BoundedSolver solver, IEnumerable<BoolExpr> legalInputs, Expr[] evaluations, int start = 0)
    {
        var defined = _overflowObligations.Skip(start).Select(InRange).ToArray();
        if (defined.Length == 0)
            return solver.Check(evaluations, needBindings: false);
        solver.Push();
        Status status;
        try
        {
            solver.Assert(defined);
            status = solver.Check(evaluations, needBindings: false);
        }
        finally { solver.Pop(); }
        if (status == Status.SATISFIABLE) solver.Assert(defined);
        if (NumericEvidencePolicy.NumericEvidencePolicyFunctions.RequiresUniversalDefinedness(
            status == Status.UNSATISFIABLE, defined.Length > 0)) EnsureDefined(legalInputs, start);
        return status;
    }

    internal void EnsureDefined(IEnumerable<BoolExpr> assumptions, int start = 0, int? end = null)
    {
        var obligations = _overflowObligations.Skip(start).Take((end ?? _overflowObligations.Count) - start).Select(InRange).ToArray();
        if (obligations.Length == 0) return;
        using var solver = SolverBounds.NewSolver(_ctx);
        foreach (var assumption in assumptions.Concat(_domainAxioms)) solver.Assert(assumption);
        solver.Assert(_ctx.MkNot(_ctx.MkAnd(obligations)));
        var status = solver.Check();
        if (status != Status.UNSATISFIABLE)
            throw new EncoderRefusalException(
                "operation definedness was not proved: exact conversions, nonzero divisors and bounded intermediates must hold on the reached path",
                status == Status.SATISFIABLE ? VerificationFailureReason.DefectFreedomUnproven
                    : SolverUnknown.Classify(solver.ReasonUnknown));
    }

    public void DropObligationsSince(int mark)
    {
        if (mark < 0 || mark > _overflowObligations.Count) return;
        _overflowObligations.RemoveRange(mark, _overflowObligations.Count - mark);
    }

    private readonly Dictionary<Expr, IntWidth> _intWidth = new();

    private readonly Dictionary<Expr, string> _baseTypeName = new();

    private readonly List<BoolExpr> _pathStack = new();

    private readonly List<IReadOnlyList<int>> _pathLines = new();

    public void PushPathGuard(BoolExpr guard) => PushPathGuard(guard, []);

    internal void PushPathGuard(BoolExpr guard, IReadOnlyList<int> lines)
    {
        ArgumentNullException.ThrowIfNull(guard);
        _pathStack.Add(guard);
        _pathLines.Add(lines);
    }

    public void PopPathGuard()
    {
        if (_pathStack.Count > 0)
        {
            _pathStack.RemoveAt(_pathStack.Count - 1);
            _pathLines.RemoveAt(_pathLines.Count - 1);
        }
    }

    internal IReadOnlyList<(BoolExpr Term, IReadOnlyList<int> Lines)> PathTerms() =>
        _pathStack.Select((term, i) => (term, _pathLines[i])).ToList();

    internal Action<OutcomeKey, BoolExpr?, IReadOnlyList<int>>? OutcomeEntered { get; set; }

    /// <summary>Encodes an arm of a statement <c>match</c> that is a block or one statement, as the body that holds
    /// the <c>match</c> encodes it: null when the arm leaves by a rejection.</summary>
    internal Func<BoundBlock, IReadOnlyDictionary<string, Expr>, Expr?>? StatementArm { get; set; }

    // The leaves of the guard being encoded, by the construct each was bound from.
    private readonly Dictionary<BoundExpr, OutcomeKey> _guardLeaves = new(ReferenceEqualityComparer.Instance);

    public BoolExpr? CurrentPathGuard() => _pathStack.Count switch
    {
        0 => null,
        1 => _pathStack[0],
        _ => _ctx.MkAnd(_pathStack.ToArray()),
    };

    public void SeedIntWidth(Expr expr, IntWidth width)
    {
        ArgumentNullException.ThrowIfNull(expr);
        if (width == IntWidth.Unset) return;
        if (expr is IntExpr)
            _intWidth[expr] = width;
    }

    internal void NoteInput(Expr expression, string baseTypeName)
    {
        SeedBaseType(expression, baseTypeName);
        if (expression is IntExpr) SeedIntWidth(expression, WidthForBaseType(baseTypeName));
        if (expression is ArithExpr real && real.IsReal && SmtTypeMapping.DecimalDomain(baseTypeName) is not null)
            NoteDecimalInput(real);
        if (RepresentableRange(expression, baseTypeName) is { } range) _domainAxioms.Add(range);
    }

    public void SeedBaseType(Expr expr, string? baseTypeName)
    {
        ArgumentNullException.ThrowIfNull(expr);
        if (baseTypeName is null) return;
        _baseTypeName[expr] = _baseTypeName.TryGetValue(expr, out var existing)
            ? NarrowerDomain(existing, baseTypeName)
            : baseTypeName;
    }

    private static string NarrowerDomain(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return a;

        if (SmtTypeMapping.IsTimelineName(a) || SmtTypeMapping.IsTimelineName(b))
        {
            throw new EncoderRefusalException(
                $"one term carries both `{a}` and `{b}`, and one of the two is on the "
                + "timeline, so the encoder cannot say which range it has",
                VerificationFailureReason.RefusedOperator);
        }

        return b;
    }

    /// <summary>The value the model gives <paramref name="term"/>, as an author writes it.</summary>
    internal string Show(RemoteModel model, Expr term) =>
        SmtTimeLiteral.Show(BaseTypeOf(term), Z3Values.Render(model.Eval(term)));

    public string? BaseTypeOf(Expr e) =>
        _baseTypeName.TryGetValue(e, out var n) ? n : null;

    private IntWidth WidthOf(Expr e) =>
        e is IntExpr && _intWidth.TryGetValue(e, out var w) ? w : IntWidth.Unset;

    private static IntWidth CombineWidth(IntWidth a, IntWidth b)
    {
        if (a == IntWidth.Bits64 || b == IntWidth.Bits64) return IntWidth.Bits64;
        return IntWidth.Unset;
    }

    private Expr TrackArithmetic(Expr result, IntWidth width, string? temporalResult = null)
    {
        if (result is IntExpr intResult)
        {
            _intWidth[result] = width;
            if (temporalResult is not null) _baseTypeName[result] = temporalResult;
            _overflowObligations.Add(
                new OverflowObligation(intResult, RangeFor(width, temporalResult), CurrentPathGuard()));
            return result;
        }

        if (result is ArithExpr { IsReal: true })
            SeedArithmeticResult(result);
        return result;
    }

    /// <summary>Tags a real arithmetic result `Rational`. Z3 can fold `n + 0.0` back to the input `n`, and that
    /// term keeps the type of its input, so a `Decimal` parameter still fills a `Decimal` slot.</summary>
    private void SeedArithmeticResult(Expr result)
    {
        if (!_baseTypeName.ContainsKey(result)) SeedBaseType(result, "Rational");
    }

    public BoolExpr HeldExactly(ArithExpr term) => _ctx.MkHeldExactly(term);

    public static RuntimeRange DecimalRange { get; } = BuildDecimalRange();

    private RatNum RealNumeral(decimal bound) => _ctx.MkReal(Numeral(bound));

    public BoolExpr? RepresentableRange(Expr term, string baseTypeName)
    {
        if (term is not ArithExpr arith) return null;
        RuntimeRange range;
        if (arith.IsReal && SmtTypeMapping.DecimalDomain(baseTypeName) is not null)
            range = DecimalRange;
        else if (!arith.IsReal && WidthForBaseType(baseTypeName) is var width && width != IntWidth.Unset)
            range = RangeFor(width);
        else
            return null;
        return InRange(new OverflowObligation(arith, range, null,
            Condition: arith.IsReal ? HeldExactly(arith) : null));
    }

    public BoolExpr InRange(OverflowObligation obligation)
    {
        var (min, max) = obligation.Term.IsReal
            ? ((ArithExpr)_ctx.MkReal(Numeral(obligation.Range.Min)),
               (ArithExpr)_ctx.MkReal(Numeral(obligation.Range.Max)))
            : ((ArithExpr)_ctx.MkInt(Numeral(obligation.Range.Min)),
               (ArithExpr)_ctx.MkInt(Numeral(obligation.Range.Max)));
        var range = obligation.CheckRange ? _ctx.MkAnd(_ctx.MkGe(obligation.Term, min), _ctx.MkLe(obligation.Term, max)) : _ctx.MkTrue();
        var inRange = obligation.Condition is null ? range : _ctx.MkAnd(range, obligation.Condition);
        return obligation.PathGuard is null
            ? inRange
            : (BoolExpr)_ctx.MkImplies(obligation.PathGuard, inRange);
    }

    public static string Numeral(decimal bound) =>
        bound.ToString("F0", CultureInfo.InvariantCulture);

    private static RuntimeRange BuildDecimalRange()
    {
        var domain = SmtTypeMapping.DecimalDomain(SmtTypeMapping.RealRangeName)
            ?? throw new InvalidOperationException(
                $"`{SmtTypeMapping.RealRangeName}` must encode as a Real");
        return new RuntimeRange(domain.Min, domain.Max, SmtTypeMapping.RealRangeName);
    }

    public static RuntimeRange RangeFor(IntWidth width, string? temporalResult = null)
    {
        if (temporalResult is not null && SmtTypeMapping.TemporalDomain(temporalResult) is { } domain)
            return new RuntimeRange(domain.Min, domain.Max, temporalResult);
        // Unset (pure-literal / untyped) is checked at the `Integer` range too.
        return new RuntimeRange(long.MinValue, long.MaxValue, "Integer");
    }

    private readonly Func<string, string, string?>? _memberType;

    /// <summary>The built-in base type of the value the typed IR types <paramref name="node"/> with, such as
    /// <c>Decimal</c> for a literal a table column reads as a decimal.</summary>
    private string? TableBase(BoundExpr node) =>
        Hir?.TypeAt(node) is { } type
        && Hir.Analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;

    /// <summary>Whether <paramref name="node"/> widens from <c>Integer</c> to <c>Decimal</c> to fill its slot.</summary>
    private bool TableWidens(BoundExpr node) =>
        Hir?.ConversionAt(node) is var conversion
        && (Widens(conversion)
            || conversion is BoundConversionKind.Path(var first, var then) && (Widens(first) || Widens(then)));

    private static bool Widens(BoundConversionKind? conversion) =>
        conversion is BoundConversionKind.Widen { From: "Integer", To: "Decimal" };

    /// <summary>The case of a union <paramref name="node"/> converts to, to fill its slot.</summary>
    private (string Union, string Case)? TableCase(BoundExpr node) =>
        Hir?.ConversionAt(node) switch
        {
            BoundConversionKind.ToCase toCase => (Hir.Analysis.BaseTypeName(toCase.Union), toCase.Case),
            BoundConversionKind.Path(_, BoundConversionKind.ToCase toCase) => (Hir.Analysis.BaseTypeName(toCase.Union), toCase.Case),
            _ => null,
        };

    /// <summary>Whether part <paramref name="part"/> of <paramref name="node"/>, a member access or a dotted name,
    /// reads the <c>Value</c> of an alias that declares no member of that name, so it reads the value itself.</summary>
    private bool ReadsAliasValue(BoundExpr node, int part)
    {
        if (Hir is null)
            return false;
        var receiver = node.WrittenMemberAccess is ({ } receiverObject, "Value")
            ? receiverObject.Synthesized ? receiverObject.Type : Hir.TypeAt(receiverObject)
            : node.WrittenPath is { } parts && parts[part] == "Value"
                ? part == parts.Count - 1
                    ? Hir.SymbolAt(node) is BoundMemberSymbol { Owner: var owner } ? owner : null
                    : part >= 1 ? Hir.PathPrefixTypeAt(node, part) : null
                : null;
        return receiver is not null
            && Hir.Analysis.ResolveBaseType(receiver) is { AliasHops: >= 1 }
            && !Hir.Analysis.DeclaresMember(receiver, "Value");
    }

    private bool ReadsVariant(BoundExpr path) => Hir?.SymbolAt(path) is BoundVariantSymbol;

    private string? BareUnion(BoundExpr node) =>
        Hir is null ? null : (_bareUnion ??= PayloadCaseConstruction.TableUnionOf(Hir))(node);

    private Func<BoundExpr, string?>? _bareUnion;

    private bool CallsFunction(BoundExpr node) =>
        Hir is not null && (_callsFunction ??= PayloadCaseConstruction.CallsOf(Hir.Analysis))(node);

    private Func<BoundExpr, bool>? _callsFunction;

    public Func<string, string, string?>? MemberReadRefusal { get; init; }
    public Func<string, string, Trulic.Compiler.Analysis.CheckedType?>? MemberRecordOf { get; init; }

    /// <summary>The typed IR of the module whose values this encoder reads; a value of another module's check reads
    /// the typed IR of that module (<see cref="BoundModule.Owning"/>).</summary>
    internal BoundModule? Hir { get; init; }

    private int _recordDepth;
    private const int MaxRecordDepth = 3;

    /// <summary>A check that this encoding leaves out, or null. A proof holds without it, but a counterexample can break
    /// it.</summary>
    internal string? UnreadCheck { get; set; }

    internal void LeaveOutCheck(string owner, string why) => UnreadCheck ??= $"a check of `{owner}` ({why})";

    internal void AssumeRecordChecks(Expr record, Trulic.Compiler.Analysis.CheckedType? recordType)
    {
        if (recordType is not { IsRecord: true, Checks.Count: > 0 } type
            || Hir is not { } hir
            || !IsInput(record))
            return;
        if (_recordDepth >= MaxRecordDepth)
        {
            LeaveOutCheck(type.Name, "it is nested deeper than this tier reads");
            return;
        }
        if (!_domainAxiomSeen.Add(("record", record)))
            return;
        var outerPath = _pathStack.ToList();
        _pathStack.Clear();
        _recordDepth++;
        try
        {
            foreach (var check in type.Checks)
            {
                var mark = _overflowObligations.Count;
                var axioms = new List<BoolExpr>();
                try
                {
                    var boundCheck = hir.CheckOf(check);
                    var read = new HashSet<string>(StringComparer.Ordinal);
                    CollectEvaluatedHeads(boundCheck.Condition, read);
                    var env = new Dictionary<string, Expr>(StringComparer.Ordinal);
                    foreach (var field in type.Fields)
                        if (field.Name is { } fieldName && read.Contains(fieldName))
                            env[fieldName] = EncodeProjection(record, fieldName);
                    if (Encode(boundCheck.Condition, env) is not BoolExpr holds)
                        throw new EncoderUnknownException("the condition does not encode as a Boolean");
                    axioms.Add(holds);
                    for (int i = mark; i < _overflowObligations.Count; i++)
                        axioms.Add(InRange(_overflowObligations[i]));
                    _domainAxioms.AddRange(axioms);
                    _recordAxioms.AddRange(axioms.Select(axiom => (axiom, type.Name)));
                }
                catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                {
                    LeaveOutCheck(type.Name, ex.Message);
                }
                finally
                {
                    _pathStack.Clear();
                    DropObligationsSince(mark);
                }
            }
        }
        finally
        {
            _recordDepth--;
            _pathStack.Clear();
            _pathStack.AddRange(outerPath);
        }
    }

    private static void CollectEvaluatedHeads(BoundNode root, HashSet<string> into)
    {
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            switch (node)
            {
                case BoundFieldReference { WrittenWithSelf: true }:
                    into.Add("self");
                    continue;
                case BoundReference reference:
                    into.Add(reference.Name);
                    continue;
                case BoundPath { Parts.Length: > 0 } path:
                    into.Add(path.Parts[0]);
                    continue;
            }
            scratch.Clear();
            HirWalk.AppendEvaluatedChildren(node, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
    }

    private readonly Func<string, string, IReadOnlyList<BoundCheck>>? _memberChecks;

    private readonly DeclaredEqualityModel? _equality;

    private readonly MatchVariantModel? _variants;

    public SmtExprEncoder(Context ctx)
        : this(ctx, fallback: null) { }

    public SmtExprEncoder(
        Context ctx,
        Func<BoundExpr, IReadOnlyDictionary<string, Expr>, Expr>? fallback)
        : this(ctx, fallback, memberType: null) { }

    public SmtExprEncoder(
        Context ctx,
        Func<BoundExpr, IReadOnlyDictionary<string, Expr>, Expr>? fallback,
        Func<string, string, string?>? memberType)
        : this(ctx, fallback, memberType, equality: null) { }

    public SmtExprEncoder(
        Context ctx,
        Func<BoundExpr, IReadOnlyDictionary<string, Expr>, Expr>? fallback,
        Func<string, string, string?>? memberType,
        DeclaredEqualityModel? equality)
        : this(ctx, fallback, memberType, equality, (Func<string, string, IReadOnlyList<BoundCheck>>?)null, variants: null) { }

    internal SmtExprEncoder(
        Context ctx,
        Func<BoundExpr, IReadOnlyDictionary<string, Expr>, Expr>? fallback,
        Func<string, string, string?>? memberType,
        DeclaredEqualityModel? equality,
        Func<string, string, IReadOnlyList<BoundCheck>>? memberChecks,
        MatchVariantModel? variants)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        _fallback = fallback;
        _memberType = memberType;
        _equality = equality;
        _memberChecks = memberChecks;
        _variants = variants;
    }

    public Expr Encode(
        BoundExpr node, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType = null, bool beforeCase = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(env);

        // A conversion, a landing or a narrowed read wraps the value it slots; each is read at the construct.
        node = HirBinder.Unwrap(node);
        if (Hir?.ReadsPresentValue(node) == true)
            throw new EncoderUnknownException("this tier states no payload of an `Option` that a guard proves holds one");
        var term = EncodeTerm(node, env, expectedBaseType);
        if (term is IntExpr whole && TableWidens(node))
            term = _ctx.MkInt2Real(whole);
        Encoded?.Invoke(node, term);
        if (OutcomeEntered is not null && _guardLeaves.TryGetValue(node, out var leaf) && term is BoolExpr holds)
        {
            OutcomeEntered(leaf, (BoolExpr)_ctx.MkNot(holds), [node.Location.Line]);
            OutcomeEntered(leaf with { OutcomeId = leaf.OutcomeId + 1 }, holds, [node.Location.Line]);
        }
        return !beforeCase && TableCase(node) is { } toCase ? ConstructCase(term, toCase.Union, toCase.Case) : term;
    }

    internal Action<BoundExpr, Expr>? Encoded { get; set; }

    internal int PathDepth => _pathStack.Count;

    internal void TrimPath(int depth)
    {
        if (depth >= 0 && depth < _pathStack.Count)
        {
            _pathStack.RemoveRange(depth, _pathStack.Count - depth);
            _pathLines.RemoveRange(depth, _pathLines.Count - depth);
        }
    }

    private static bool IsConversionCall(BoundCall call) =>
        call.Arguments.Length == 0
        && CalleeNameOf(call) is ("toDecimalExact" or "toIntegerExact")
        && HasMemberCallReceiver(call);

    private static string? RemainderCallName(BoundCall call) =>
        call.Arguments.Length == 1
        && CalleeNameOf(call) is ("mod" or "rem") and var name
        && HasMemberCallReceiver(call)
            ? name
            : null;

    private static bool HasMemberCallReceiver(BoundCall call) =>
        HirBinder.Unwrap(call.Callee) is var target
        && (target.WrittenMemberAccess is not null || target.WrittenPath is { Count: >= 2 });

    private Expr EncodeMemberCallReceiver(BoundCall call, IReadOnlyDictionary<string, Expr> env)
    {
        var target = HirBinder.Unwrap(call.Callee);
        if (target.WrittenMemberAccess is var (receiver, _))
            return Encode(receiver, env);
        if (target.WrittenPath is { Count: >= 2 } parts)
            return EncodeQualifiedProjection(target, parts, env, parts.Count - 1);
        throw new EncoderUnknownException($"call target `{AstShape.Excerpt(target)}` has no receiver");
    }

    private ArithExpr EncodeRemainder(string name, BoundCall call, IReadOnlyDictionary<string, Expr> env)
    {
        var dividend = EncodeMemberCallReceiver(call, env);
        var divisor = Encode(call.Arguments[0], env);
        if (dividend is not IntExpr intDividend || divisor is not IntExpr intDivisor)
            throw new EncoderUnknownException($"call to `{name}` is not encoded by the SMT expression encoder");
        if (intDivisor.Simplify() is not IntNum constantDivisor)
            throw new EncoderRefusalException(
                $"call to `{name}` with a non-constant divisor is not encoded by the SMT expression encoder",
                VerificationFailureReason.RefusedOperator);

        if (constantDivisor.BigInteger.IsZero)
        {
            var nonzero = _ctx.MkNot(_ctx.MkEq(intDivisor, _ctx.MkInt(0)));
            _overflowObligations.Add(new OverflowObligation(intDivisor, new RuntimeRange(0, 0, "divisor"),
                CurrentPathGuard(), Condition: nonzero, Kind: DefectKind.DivisionByZero, CheckRange: false));
        }

        var euclidean = _ctx.MkMod(intDividend, constantDivisor);
        ArithExpr result;
        if (name == "mod")
        {
            result = euclidean;
        }
        else
        {
            var absDivisor = _ctx.MkInt(System.Numerics.BigInteger.Abs(constantDivisor.BigInteger)
                .ToString(CultureInfo.InvariantCulture));
            result = (ArithExpr)_ctx.MkITE(
                _ctx.MkOr(_ctx.MkGe(intDividend, _ctx.MkInt(0)), _ctx.MkEq(euclidean, _ctx.MkInt(0))),
                euclidean,
                _ctx.MkSub(euclidean, absDivisor));
        }

        SeedIntWidth(result, IntWidth.Bits64);
        SeedBaseType(result, "Integer");
        return result;
    }

    /// <summary>The literal a number is written as, with the sign a negation writes before it, such as <c>-1.5</c>.</summary>
    private static (string Sign, BoundLiteral Literal)? NumericLiteral(BoundExpr node) => node switch
    {
        BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } literal => ("", literal),
        BoundUnary { Operator: "-", Operand: var operand }
            when HirBinder.Unwrap(operand) is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } literal
            => ("-", literal),
        _ => null,
    };

    private Expr EncodeTerm(BoundExpr node, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType)
    {
        if ((expectedBaseType ?? TableBase(node)) == "Decimal"
            && NumericLiteral(node) is var (sign, literal))
        {
            var value = _ctx.MkReal(sign + literal.Value);
            _overflowObligations.Add(new OverflowObligation(value, DecimalRange, CurrentPathGuard(),
                Condition: HeldExactly(value), Kind: DefectKind.NonRepresentableConversion));
            return value;
        }
        if (node is BoundConstReference { Symbol: BoundDeclarationSymbol constant })
            return EncodeConstant(constant, expectedBaseType);
        if (node.WrittenName is { } name)
        {
            if (env.TryGetValue(name, out var bound))
                return bound;
            if (VariantValueNamed(node, env) is var (bareUnion, bareCase)
                && TryEncodeVariantValue(bareUnion, bareCase) is { } bareValue)
                return bareValue;
            throw new EncoderUnknownException($"identifier `{name}` is not bound");
        }
        if (SelfFieldPath(node, env) is { } selfField)
            return EncodeSelfFieldPath(node, selfField, env);
        if (node.WrittenPath is { } path)
            return EncodeQualifiedProjection(node, path, env);
        if (node.WrittenMemberAccess is var (receiver, member))
            return ReadsAliasValue(node, 0) ? Encode(receiver, env) : EncodeProjection(Encode(receiver, env), member);
        switch (node)
        {
            case BoundCall conversion when IsConversionCall(conversion):
            {
                var operand = ToArith(EncodeMemberCallReceiver(conversion, env));
                var real = operand is IntExpr integer ? _ctx.MkInt2Real(integer) : (RealExpr)operand;
                var decimalTarget = CalleeNameOf(conversion) == "toDecimalExact";
                var range = decimalTarget ? DecimalRange : RangeFor(IntWidth.Bits64);
                var condition = decimalTarget ? HeldExactly(real) : _ctx.MkIsInteger(real);
                _overflowObligations.Add(new OverflowObligation(real, range, CurrentPathGuard(),
                    Condition: condition, Kind: DefectKind.NonRepresentableConversion));
                Expr result = decimalTarget ? real : _ctx.MkReal2Int(real);
                SeedBaseType(result, decimalTarget ? "Decimal" : "Integer");
                return result;
            }
            case BoundCall remainder when RemainderCallName(remainder) is { } remainderName:
                return EncodeRemainder(remainderName, remainder, env);
            case BoundLiteral lit:
                return EncodeLiteral(lit, expectedBaseType
                    ?? TableBase(lit));
            case BoundCall spelled when SmtTimeLiteral.Of(spelled) is { } time:
                return EncodeLiteral(time.Text, time.BaseTypeName);
            case BoundBinary b:
                return EncodeBinary(b, env, expectedBaseType);
            case BoundUnary u:
                return EncodeUnary(u, env);
            case BoundConditional ife:
                return EncodeConditional(ife, env);
            case BoundMatch m:
                return EncodeMatch(m, env);
            case BoundTable t:
                return EncodeTable(t, env);
            case BoundSet:
                throw new EncoderRefusalException($"`Set` is refused: {SetHasNoStructure}", VerificationFailureReason.RefusedOperator);
            case BoundWith w:
                return EncodeWith(w, env);
            case BoundCall or BoundRecord or BoundMap when _variants is not null
                && PayloadCaseConstruction.Of(
                    node, _variants.VariantsOf, BareUnion, CallsFunction, env.ContainsKey) is { } built:
                return EncodePayloadCase(built, env);
            case var _ when Construction(node) is ({ Arity: 0 } written, var fields)
                && _equality?.DeclaredFieldsOf(written.Head) is { Count: > 0 } declared:
                return EncodeRecordLiteral(written.Head, fields, declared, env);
            case BoundRounded rounded:
                return EncodeRounded(rounded, env);
            default:
                if (_fallback is not null)
                {
                    return _fallback(node, env);
                }
                throw new EncoderUnknownException(
                    CalleeNameOf(node) is { } callee
                        ? $"call to `{callee}` is not encoded by the SMT expression encoder"
                        : $"expression `{AstShape.Excerpt(node)}` is not encoded by the SMT expression encoder");
        }
    }

    /// <summary>The written type and the field initializers of a construction <c>Type { Field: value }</c>.</summary>
    private static (BoundTypeRef Written, IReadOnlyList<BoundFieldInit> Fields)? Construction(BoundExpr node) => node switch
    {
        BoundRecord record => (record.Written, record.Fields),
        BoundMap map => (map.Written, map.Entries),
        _ => null,
    };

    private static string? CalleeNameOf(BoundExpr node)
    {
        if (node is not BoundCall { Callee: var callee })
            return null;
        var target = HirBinder.Unwrap(callee);
        return target.WrittenMemberAccess is var (_, member) ? member
            : target.WrittenPath is { Count: >= 1 } parts ? parts[^1]
            : target.WrittenName;
    }

    public BoolExpr EncodeBool(BoundExpr node, IReadOnlyDictionary<string, Expr> env)
    {
        var encoded = Encode(node, env);
        if (encoded is not BoolExpr bexpr)
        {
            throw new EncoderUnknownException(
                $"expression `{AstShape.Excerpt(node)}` did not encode as Boolean");
        }
        return bexpr;
    }

    /// <summary>
    /// Whether this encoder reads <c>self.Field</c> as the field <c>Field</c> where the environment binds no
    /// <c>self</c>: the guards of a transition chain and of a decision table read a host's fields by name, and a read
    /// through <c>self</c> there is the same read (<see cref="SelfFieldReads"/>).
    /// </summary>
    internal bool ReadsSelfFieldsAsFields { get; private set; }

    /// <summary>Reads <c>self.Field</c> as the field <c>Field</c> until the returned scope is disposed.</summary>
    internal IDisposable ReadingSelfFieldsAsFields()
    {
        var before = ReadsSelfFieldsAsFields;
        ReadsSelfFieldsAsFields = true;
        return new SelfFieldReading(this, before);
    }

    private sealed class SelfFieldReading(SmtExprEncoder encoder, bool before) : IDisposable
    {
        public void Dispose() => encoder.ReadsSelfFieldsAsFields = before;
    }

    /// <summary>The field path <paramref name="node"/> reads through <c>self</c>, the field first, when this encoder
    /// reads such a read as the field's; null otherwise.</summary>
    private IReadOnlyList<string>? SelfFieldPath(BoundExpr node, IReadOnlyDictionary<string, Expr> env)
    {
        if (!ReadsSelfFieldsAsFields || env.ContainsKey("self"))
            return null;
        if (node.WrittenPath is ["self", _, ..] parts)
            return [.. parts.Skip(1)];
        return node.WrittenMemberAccess is var (receiver, member) && HirBinder.Unwrap(receiver).WrittenName == "self"
            ? [member]
            : null;
    }

    /// <summary>The value the read through <c>self</c> <paramref name="node"/> takes, which reads the field path
    /// <paramref name="path"/>: the field by its name, then a member per part.</summary>
    private Expr EncodeSelfFieldPath(BoundExpr node, IReadOnlyList<string> path, IReadOnlyDictionary<string, Expr> env)
    {
        if (!env.TryGetValue(path[0], out var current))
        {
            if (path.Count >= 2 && TryEncodeVariantValue(path[^2], path[^1]) is { } variantValue)
                return variantValue;
            throw new EncoderUnknownException(path.Count == 1
                ? $"identifier `{path[0]}` is not bound"
                : $"qualified name `{string.Join(".", path)}` is not a bound value projection");
        }
        for (var i = 1; i < path.Count; i++)
        {
            if (ReadsAliasValue(node, i + 1))
                continue;
            current = EncodeProjection(current, path[i]);
        }
        return current;
    }

    /// <summary>A constant read as the scalar the build established for it, local or imported alike, so a proof
    /// over a threshold does not depend on where the threshold is declared.</summary>
    private Expr EncodeConstant(BoundDeclarationSymbol constant, string? expectedBaseType)
    {
        if (Hir is null || !Hir.TryConstantValue(constant, out var value))
            throw new EncoderUnknownException($"the constant `{constant.Name}` has no value the build established");
        while (value is Trulic.Compiler.CoreIr.Evaluation.EvaluatedAlias alias)
            value = alias.Value;
        var real = expectedBaseType is "Rational" or "Decimal";
        return value switch
        {
            bool truth => _ctx.MkBool(truth),
            long or int or System.Numerics.BigInteger => _ctx.MkNumeral(
                Convert.ToString(value, CultureInfo.InvariantCulture)!, real ? _ctx.RealSort : _ctx.IntSort),
            decimal number => _ctx.MkReal(number.ToString(CultureInfo.InvariantCulture)),
            Trulic.Runtime.Rational number => _ctx.MkReal(number.ToString()),
            _ => throw new EncoderUnknownException(
                $"the constant `{constant.Name}` holds a value this encoder does not state as a term"),
        };
    }

    private Expr EncodeLiteral(BoundLiteral lit, string? expectedBaseType) => lit.Kind switch
    {
        LiteralKind.Integer => _ctx.MkNumeral(lit.Value, expectedBaseType is "Rational" or "Decimal" ? _ctx.RealSort : _ctx.IntSort),
        LiteralKind.Decimal => _ctx.MkNumeral(lit.Value, _ctx.RealSort),
        LiteralKind.Boolean => lit.Value is "true" ? _ctx.MkTrue() : _ctx.MkFalse(),
        LiteralKind.String => EncodeStringLiteral(lit, expectedBaseType),
        _ => throw new EncoderUnknownException($"literal kind `{lit.Kind}` is not encoded"),
    };

    private ArithExpr EncodeStringLiteral(BoundLiteral lit, string? expectedBaseType)
    {
        if (SmtTimeLiteral.WholeNumberFor(expectedBaseType, lit.Value) is { } count)
            return TimeLiteralTerm(expectedBaseType!, count);

        throw new EncoderRefusalException(
            expectedBaseType is null or "String"
                ? $"a `String` literal is refused: `\"{lit.Value}\"` has no term this encoder can state (ADR-0028)"
                : $"a `{expectedBaseType}` literal is refused: `\"{lit.Value}\"` names no `{expectedBaseType}` "
                  + "this encoder can state as a whole number (ADR-0029)",
            VerificationFailureReason.RefusedOperator);
    }

    public const string TimeLiteralPrefix = "lit!";

    private ArithExpr TimeLiteralTerm(string baseTypeName, long count)
    {
        var term = (ArithExpr)_ctx.MkConst(
            _ctx.MkSymbol(
                TimeLiteralPrefix + baseTypeName + "!" + count.ToString(CultureInfo.InvariantCulture)),
            _ctx.IntSort);
        if (_domainAxiomSeen.Add(("timelit", term)))
            _domainAxioms.Add(_ctx.MkEq(term, _ctx.MkInt(count)));
        SeedBaseType(term, baseTypeName);
        return term;
    }

    private (Expr Left, Expr Right) EncodeOperands(
        BoundBinary b, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType)
    {
        var leftSpells = IsStringLiteral(b.Left);
        var rightSpells = IsStringLiteral(b.Right);

        if (rightSpells && !leftSpells)
        {
            var left = Encode(b.Left, env);
            return (left, Encode(b.Right, env, BaseTypeOf(left) ?? expectedBaseType));
        }
        if (leftSpells && !rightSpells)
        {
            var right = Encode(b.Right, env);
            return (Encode(b.Left, env, BaseTypeOf(right) ?? expectedBaseType), right);
        }
        return (Encode(b.Left, env, expectedBaseType), Encode(b.Right, env, expectedBaseType));
    }

    private static bool IsStringLiteral(BoundExpr node) =>
        HirBinder.Unwrap(node) is BoundLiteral { Kind: LiteralKind.String };

    private Expr EncodeBinary(
        BoundBinary b, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType = null)
    {
        if (b.Operator is "&&" or "||")
        {
            return EncodeShortCircuit(b, env);
        }

        if (b.Operator is "==" or "!=" or SameInEachField && TryEncodeVariantTest(b, env) is { } test)
        {
            return b.Operator == "!=" ? _ctx.MkNot(test) : test;
        }

        var (left, right) = EncodeOperands(b, env, b.Operator is "+" or "-" or "*" or "/" ? null : expectedBaseType);

        var width = CombineWidth(WidthOf(left), WidthOf(right));

        var temporal = TemporalArithmetic.Classify(b.Operator, BaseTypeOf(left), BaseTypeOf(right)).Result;

        return b.Operator switch
        {
            "+" => TrackArithmetic(_ctx.MkAdd(ToArith(left), ToArith(right)), width, temporal),
            "-" => TrackArithmetic(_ctx.MkSub(ToArith(left), ToArith(right)), width, temporal),
            "*" => TrackArithmetic(_ctx.MkMul(ToArith(left), ToArith(right)), width, temporal),
            "/" => Divide(left, right),
            "==" => Equate(left, right, SharedBaseType("==", BaseTypeOf(left), BaseTypeOf(right))),
            SameInEachField => Equate(left, right, SharedBaseType("==", BaseTypeOf(left), BaseTypeOf(right)), everyField: true),
            "!=" => _ctx.MkNot(
                Equate(left, right, SharedBaseType("!=", BaseTypeOf(left), BaseTypeOf(right)))),
            "<" => Compare("<", left, right, _ctx.MkLt),
            "<=" => Compare("<=", left, right, _ctx.MkLe),
            ">" => Compare(">", left, right, _ctx.MkGt),
            ">=" => Compare(">=", left, right, _ctx.MkGe),
            _ => throw new EncoderUnknownException($"binary operator `{b.Operator}` is not encoded"),
        };
    }

    private BoolExpr EncodeShortCircuit(BoundBinary b, IReadOnlyDictionary<string, Expr> env)
    {
        var isAnd = b.Operator == "&&";
        var left = ToBool(Encode(b.Left, env));
        PushPathGuard(isAnd ? left : (BoolExpr)_ctx.MkNot(left), [b.Left.Location.Line]);
        Expr right;
        try { right = Encode(b.Right, env); }
        finally { PopPathGuard(); }

        return isAnd
            ? _ctx.MkAnd(left, ToBool(right))
            : _ctx.MkOr(left, ToBool(right));
    }

    private BoolExpr Compare(
        string op, Expr left, Expr right, Func<ArithExpr, ArithExpr, BoolExpr> build)
    {
        SharedBaseType(op, BaseTypeOf(left), BaseTypeOf(right));
        var (orderableLeft, orderableRight) = OrderableOperands(op, left, right);
        return build(orderableLeft, orderableRight);
    }

    internal static string? SharedBaseType(string op, string? a, string? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        if (string.Equals(a, b, StringComparison.Ordinal)) return a;

        if (SmtTypeMapping.IsTimelineName(a) || SmtTypeMapping.IsTimelineName(b))
        {
            throw Decline(
                op,
                $"`{op}` compares a `{a}` with a `{b}`, and one of the two is on the "
                + "timeline, so the names must be equal");
        }
        return a;
    }

    internal static bool IsOrdering(string op) => op is "<" or "<=" or ">" or ">=";

    internal static EncoderRefusalException Decline(string op, string message) =>
        IsOrdering(op)
            ? new EncoderOrderingRefusalException(message)
            : new EncoderRefusalException(message, VerificationFailureReason.EqualityInexpressible);

    /// <summary>The operator of a comparison that the equivalence check builds. <c>==</c> reads only the identity of an
    /// entity (§3.7.5), and a row's <c>is { … }</c> reads each field.</summary>
    internal const string SameInEachField = "≡";

    /// <summary>Why a <see cref="SameInEachField"/> comparison stays open where two terms differ: their type has no
    /// equality that the encoder can expand. One term still means one value.</summary>
    internal string? OpenComparison { get; private set; }

    /// <summary>Whether two values are equal. <paramref name="everyField"/> compares as <see cref="SameInEachField"/>
    /// does.</summary>
    public BoolExpr Equate(Expr left, Expr right, string? declaredTypeName = null, bool everyField = false)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var budget = MaxEqualityConjuncts;
        return Equate(left, right, path: null, visiting: null, budget: ref budget, declaredTypeName, everyField);
    }

    private const int MaxEqualityConjuncts = 4096;

    private BoolExpr Equate(
        Expr left, Expr right, string? path, HashSet<string>? visiting, ref int budget,
        string? declaredTypeName, bool everyField)
    {
        var typeName = declaredTypeName
            ?? (IsOpaque(left.Sort) ? SmtTypeMapping.TypeNameForOpaqueSort(left.Sort) : null);
        if (typeName is null || left.Sort != right.Sort)
        {
            return Leaf(left, right, path, ref budget);
        }
        path ??= typeName;

        if (_equality is null)
        {
            throw new EncoderRefusalException(
                $"equality over `{typeName}` is refused: this encoder has no module context, so the type's "
                + "declared equality (§3.7.5) cannot be established",
                VerificationFailureReason.EqualityInexpressible);
        }

        if (VariantEquality(left, right, typeName, path, visiting, ref budget, everyField) is { } sameVariant)
        {
            return sameVariant;
        }

        var plan = _equality.PlanFor(typeName);
        if (plan.EqualityKind == DeclaredEqualityModel.Kind.ByValue)
        {
            return Leaf(left, right, path, ref budget);
        }
        if (plan.EqualityKind == DeclaredEqualityModel.Kind.Inexpressible)
        {
            return OneTerm(left, right, path, ref budget, everyField,
                $"equality at `{path}` is refused: type `{typeName}` has no declared equality the SMT "
                + $"encoder can expand (§3.7.5) — {plan.Note}, so the obligation is not discharged");
        }

        visiting ??= new HashSet<string>(StringComparer.Ordinal);
        if (!visiting.Add(typeName))
        {
            return OneTerm(left, right, path, ref budget, everyField,
                $"equality at `{path}` is refused: type `{typeName}` transitively contains itself, and "
                + "the encoder's single-uninterpreted-sort model cannot unfold a recursive envelope");
        }

        try
        {
            var fields = everyField ? _equality.DeclaredFieldsOf(typeName) ?? plan.Fields : plan.Fields;
            var conjuncts = new List<BoolExpr>(fields.Count);
            foreach (var field in fields)
            {
                var fieldType = _equality.FieldBaseType(typeName, field);
                if (fieldType is null)
                {
                    throw new EncoderRefusalException(
                        $"equality at `{path}` is refused: the declared type of field `{typeName}.{field}` "
                        + "does not resolve to a single visible declaration, so its equality is unpinned",
                        VerificationFailureReason.EqualityInexpressible);
                }
                conjuncts.Add(Equate(
                    EncodeProjection(left, field),
                    EncodeProjection(right, field),
                    $"{path}.{field}",
                    visiting,
                    ref budget,
                    fieldType,
                    everyField));
            }

            return conjuncts.Count switch
            {
                // A fieldless composite has nothing to distinguish its values.
                0 => _ctx.MkTrue(),
                1 => conjuncts[0],
                _ => _ctx.MkAnd(conjuncts.ToArray()),
            };
        }
        finally
        {
            visiting.Remove(typeName);
        }
    }

    private BoolExpr OneTerm(Expr left, Expr right, string? path, ref int budget, bool everyField, string refusal)
    {
        if (!everyField) throw new EncoderRefusalException(refusal, VerificationFailureReason.EqualityInexpressible);
        OpenComparison ??= refusal;
        return Leaf(left, right, path, ref budget);
    }

    // One comparison the expansion actually emits, charged against the budget.
    private BoolExpr Leaf(Expr left, Expr right, string? path, ref int budget)
    {
        if (--budget < 0)
        {
            throw new EncoderRefusalException(
                $"equality at `{path}` is refused: expanding it to the declared equality (§3.7.5) exceeds "
                + $"the {MaxEqualityConjuncts}-comparison budget — the type graph unfolds exponentially, "
                + "and the resulting formula would be reported as a solver timeout rather than a result",
                VerificationFailureReason.EqualityInexpressible);
        }
        if (!SortsMeet(left, right))
        {
            throw MismatchedSorts("an equality compares", left, right,
                VerificationFailureReason.EqualityInexpressible);
        }

        return _ctx.MkEq(left, right);
    }

    private bool IsOpaque(Sort sort)
        => sort != _ctx.IntSort && sort != _ctx.RealSort && sort != _ctx.BoolSort;

    private Expr EncodeUnary(BoundUnary u, IReadOnlyDictionary<string, Expr> env)
    {
        var inner = Encode(u.Operand, env);
        return u.Operator switch
        {
            "-" => TrackArithmetic(_ctx.MkUnaryMinus(ToArith(inner)), WidthOf(inner)),
            "!" or "not" => _ctx.MkNot(ToBool(inner)),
            _ => throw new EncoderUnknownException($"unary operator `{u.Operator}` is not encoded"),
        };
    }

    internal Expr EncodeCondition(BoundExpr condition, IReadOnlyDictionary<string, Expr> env, BranchSiteKind kind = BranchSiteKind.Condition)
    {
        if (kind != BranchSiteKind.Check && HirBinder.Unwrap(condition) is not BoundBinary { Operator: "&&" or "||" })
            return Encode(condition, env);
        var leaves = GuardLeaves.Of(condition);
        try
        {
            for (var i = 0; i < leaves.Count; i++)
                _guardLeaves[HirBinder.Unwrap(leaves[i])] = OutcomeKey.At(condition.Location, kind, 2 * i);
            return Encode(condition, env);
        }
        finally
        {
            foreach (var leaf in leaves) _guardLeaves.Remove(HirBinder.Unwrap(leaf));
        }
    }

    private Expr EncodeConditional(BoundConditional ife, IReadOnlyDictionary<string, Expr> env)
    {
        var cond = EncodeCondition(ife.Condition, env);
        if (cond is not BoolExpr bcond)
        {
            throw new EncoderUnknownException("`? :` condition is not Boolean");
        }

        var conditionLine = new[] { ife.Condition.Location.Line };
        PushPathGuard(bcond, conditionLine);
        Expr thenE;
        try
        {
            OutcomeEntered?.Invoke(OutcomeKey.At(ife.DecisionLocation, BranchSiteKind.If, 1), null, []);
            thenE = Encode(ife.Then, env);
        }
        finally { PopPathGuard(); }

        PushPathGuard((BoolExpr)_ctx.MkNot(bcond), conditionLine);
        Expr elseE;
        try
        {
            OutcomeEntered?.Invoke(OutcomeKey.At(ife.DecisionLocation, BranchSiteKind.If, 0), null, []);
            elseE = Encode(ife.Else, env);
        }
        finally { PopPathGuard(); }

        return Ite(bcond, thenE, elseE);
    }

    public Expr Ite(
        BoolExpr cond, Expr thenBranch, Expr elseBranch, string yields = "a `? :` conditional yields")
    {
        if (!SortsMeet(thenBranch, elseBranch))
        {
            throw MismatchedSorts(yields, thenBranch, elseBranch,
                VerificationFailureReason.RefusedOperator);
        }

        var result = _ctx.MkITE(cond, thenBranch, elseBranch);
        SeedIntWidth(result, CombineWidth(WidthOf(thenBranch), WidthOf(elseBranch)));
        SeedBaseType(result, BaseTypeOf(thenBranch));
        SeedBaseType(result, BaseTypeOf(elseBranch));
        return result;
    }

    private string DescribeSort(Expr e) => BaseTypeOf(e) ?? NameForSort(e.Sort);

    private string NameForSort(Sort sort)
    {
        if (sort == _ctx.IntSort) return "Integer";
        if (sort == _ctx.RealSort) return "Real (untyped numeric term)";
        if (sort == _ctx.BoolSort) return "Boolean";
        if (sort is SeqSort) return "List";
        return sort.ToString();
    }

    internal static bool SortsMeet(Expr a, Expr b) =>
        (a is ArithExpr && b is ArithExpr) || a.Sort == b.Sort;

    internal bool IsTierDecline(Expr e) =>
        e.Sort is UninterpretedSort
        && string.Equals(BaseTypeOf(e), "LocalDateTime", StringComparison.Ordinal);

    internal (ArithExpr Left, ArithExpr Right) OrderableOperands(string op, Expr left, Expr right)
    {
        if (left is ArithExpr orderableLeft && right is ArithExpr orderableRight)
        {
            return (orderableLeft, orderableRight);
        }

        if (!SortsMeet(left, right))
        {
            throw MismatchedOrderingSorts(op, left, right);
        }

        var sort = DescribeSort(left);
        var article = Compiler.Analysis.TypeProse.ArticleFor(sort)
            ?? (sort.Length > 0 && "AEIOU".Contains(sort[0], StringComparison.Ordinal) ? "an" : "a");
        throw new EncoderOrderingRefusalException(
            $"this tier cannot state `{op}` over {article} `{sort}`: the sort it "
            + "encodes carries no ordering");
    }

    internal EncoderRefusalException MismatchedSorts(
        string what, Expr a, Expr b, VerificationFailureReason reason) =>
        new(MismatchedSortsMessage(what, a, b), reason);

    internal EncoderOrderingRefusalException MismatchedOrderingSorts(string op, Expr a, Expr b) =>
        new(MismatchedSortsMessage($"`{op}` compares", a, b));

    private string MismatchedSortsMessage(string what, Expr a, Expr b) =>
        $"{what} `{DescribeSort(a)}` on one side and `{DescribeSort(b)}` on the "
        + "other, and this tier encodes no common sort for the two";

    /// <summary>The value the first <paramref name="partCount"/> parts of <paramref name="qualified"/>, written as the
    /// dotted name <paramref name="parts"/>, read: the value in scope at its head, then a member per part.</summary>
    private Expr EncodeQualifiedProjection(
        BoundExpr qualified, IReadOnlyList<string> parts, IReadOnlyDictionary<string, Expr> env, int? partCount = null)
    {
        var count = partCount ?? parts.Count;
        if (!env.TryGetValue(parts[0], out var current)
            || (count == parts.Count && ReadsVariant(qualified)))
        {
            if (count == parts.Count && VariantValueNamed(qualified, env) is var (union, variant)
                && TryEncodeVariantValue(union, variant) is { } variantValue) return variantValue;
            throw new EncoderUnknownException(
                $"qualified name `{string.Join(".", parts.Take(count))}` is not a bound value projection");
        }
        for (int i = 1; i < count; i++)
        {
            if (ReadsAliasValue(qualified, i))
                continue;
            current = EncodeProjection(current, parts[i]);
        }
        return current;
    }

    private const string NoCharacterAxioms = "the proof model does not inspect String code points (ADR-0028)";

    internal static string? RefusalReasonFor(string memberName) =>
        NameKeyedRefusals.TryGetValue(memberName, out var reason) ? reason : null;

    internal static readonly IReadOnlyDictionary<string, string> NameKeyedRefusals =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Reverse"] =
                "Z3's sequence theory has no reverse, and a recursive definition over an "
                + "unbounded sequence returns unknown — which reports unverified and fails the "
                + "build rather than declining (ADR-0028)",
            ["Keys"] = MapHasNoStructure,
            ["Entries"] = MapHasNoStructure,
            ["groupBy"] = "the proof model does not encode groups in input order (ADR-0028)",
            ["List.Range"] = "the proof model does not encode bounded range construction (ADR-0028)",
            ["Integer.tryParse"] = "the proof model does not parse integer text (ADR-0028)",
            ["Decimal.tryParse"] = "the proof model does not parse decimal text (ADR-0028)",
            ["zip"] = "the proof model has no selector over pairs of list elements (ADR-0028)",
            ["concat"] = "the proof model does not encode list concatenation (ADR-0028)",
            ["indexOf"] = "the proof model does not encode the first matching position (ADR-0028)",
            ["IsAsciiDigit"] = NoCharacterAxioms,
            ["IsAsciiLetter"] = NoCharacterAxioms,
            ["IsAsciiLetterOrDigit"] = NoCharacterAxioms,
            ["IsAsciiHexDigit"] = NoCharacterAxioms,
            ["Values"] = MapHasNoStructure,
            ["toLower"] = NoCaseAxioms,
            ["toUpper"] = NoCaseAxioms,
            ["startsWith"] =
                "`startsWith` inspects `String` code points, but `String` encodes as an "
                + "uninterpreted sort with no sequence structure (ADR-0028)",
            ["endsWith"] =
                "`endsWith` inspects `String` code points, but `String` encodes as an "
                + "uninterpreted sort with no sequence structure (ADR-0028)",
            ["slice"] =
                "`slice` selects `String` code points, but `String` encodes as an "
                + "uninterpreted sort with no sequence structure (ADR-0028)",
            ["Trim"] =
                "`Trim` removes `String` code points, but `String` encodes as an "
                + "uninterpreted sort with no sequence structure (ADR-0028)",
            ["replace"] =
                "`replace` rewrites `String` code points, but `String` encodes as an "
                + "uninterpreted sort with no sequence structure (ADR-0028)",
            ["join"] =
                "`join` concatenates `String` code points, but `String` encodes as an "
                + "uninterpreted sort with no sequence structure (ADR-0028)",
            ["equalsIgnoringCase"] = NoCaseAxioms,
            ["LastOrNone"] =
                "`LastOrNone` returns an `Option` from a `List`, and the encoder has no term that "
                + "relates that option to the final sequence element (ADR-0028)",
            ["Distinct"] =
                "`Distinct` applies Trulic declared equality while it traverses a `List`, "
                + "which the sequence encoding cannot express (ADR-0028)",
            ["Flatten"] =
                "`Flatten` concatenates a nested `List`, but the encoder does not retain "
                + "nested sequence structure (ADR-0028)",
            ["remove"] =
                "`remove` changes a `Map`, but a `Map` encodes as an uninterpreted sort with "
                + "no key or value structure (ADR-0028)",
            ["in"] =
                "a `Zone` carries a table of daylight-saving transitions, and reading it is not "
                + "linear integer arithmetic. So no term over the instant's ticks gives the "
                + "civil label a zone puts on it (ADR-0029)",
            ["plus"] = MonthsAreNotDays,
            ["plusClamping"] = MonthsAreNotDays,
            ["calendarDurationUntil"] =
                "the span between two calendar labels is a `CalendarDuration`, counted in "
                + "months, and a month is not a fixed number of days. So no linear term over "
                + "the two day counts gives it. `a.daysUntil(b)` counts days and discharges "
                + "(ADR-0029)",
        };

    internal const string SetHasNoStructure = "the proof model does not encode set operations (ADR-0028)";

    private const string MapHasNoStructure =
        "a `Map` encodes as an uninterpreted sort — an opaque value with no structure — so "
        + "no term yields the finite list this member returns. Encoding it as a Z3 array "
        + "would not help: an array is a total function with no enumerable domain (ADR-0028)";

    private const string NoCaseAxioms =
        "`String` is an uninterpreted sort and no case-mapping axioms exist, so the encoder "
        + "could only relate two mappings when their inputs are already equal — which refuses "
        + "the very merge the member exists for (ADR-0028)";

    private const string MonthsAreNotDays =
        "a `CalendarDuration` carries months, and a month is not a fixed number of days. So no "
        + "linear term over the day count a calendar label encodes as gives the shifted label. "
        + "A `Duration` is an exact count of ticks and its arithmetic discharges (ADR-0029)";

    private string? ProjectionRefusal(string receiverBase, string memberName)
    {
        if (MemberReadRefusal?.Invoke(receiverBase, memberName) is { } misread) return misread;

        if (_memberType?.Invoke(receiverBase, memberName) is not null) return null;

        if (receiverBase == "Set" && memberName == "Values") return SetHasNoStructure;
        if (RefusalReasonFor(memberName) is { } named) return named;

        return TemporalMembers.Of(receiverBase, memberName) is not null
            ? $"reading `{memberName}` off a `{receiverBase}` is civil conversion, and civil "
              + "conversion is not linear integer arithmetic, so no term over the count the "
              + "value encodes as gives the component (ADR-0029)"
            : null;
    }

    private Expr EncodeProjection(Expr obj, string memberName)
    {
        var receiverBase = BaseTypeOf(obj);
        if (receiverBase is null && obj.Sort is IntSort)
        {
            throw new EncoderRefusalException(
                $"`{memberName}` is refused: the receiver carries no type the encoder can read, "
                + "and its sort is `Int`, which every timeline name shares — so nothing here "
                + $"says what a `{memberName}` off it would range over (ADR-0029)",
                VerificationFailureReason.RefusedOperator);
        }
        receiverBase ??= SmtTypeMapping.TypeNameForOpaqueSort(obj.Sort);

        if (ProjectionRefusal(receiverBase, memberName) is { } reason)
            throw new EncoderRefusalException($"`{memberName}` is refused: {reason}", VerificationFailureReason.RefusedOperator);

        if (obj.Sort is SeqSort && string.Equals(memberName, "Length", StringComparison.Ordinal))
        {
            var length = _ctx.MkLength((SeqExpr)obj);
            if (IsInput(obj)) RecordHostSizeDomain(length, receiverBase, memberName);
            return length;
        }

        if (obj.IsITE && obj.Sort is UninterpretedSort)
        {
            var arms = obj.Args;
            return Ite((BoolExpr)arms[0], EncodeProjection(arms[1], memberName), EncodeProjection(arms[2], memberName));
        }

        if (CasePayloadRead(obj, receiverBase, memberName) is { } payloadRead)
            return payloadRead;

        var (rangeSort, nonNegative, width, baseTypeName) =
            ResolveProjectionRange(receiverBase, memberName);

        var key = (obj.Sort, receiverBase, memberName);
        if (!_projections.TryGetValue(key, out var func))
        {
            func = _ctx.MkFuncDecl($"Field_{memberName}", obj.Sort, rangeSort);
            _projections[key] = func;
        }
        var app = _ctx.MkApp(func, obj);
        if (!IsInput(obj))
        {
            SeedIntWidth(app, width);
            SeedBaseType(app, baseTypeName);
            return app;
        }
        _inputs.Add(app);
        _inputFieldReads.Add((obj.Id, receiverBase, memberName, app));
        var projected = RecordProjectionDomain(
            app, memberName, baseTypeName, width, nonNegative,
            _memberChecks is null ? Array.Empty<BoundCheck>() : _memberChecks(receiverBase, memberName));
        if (nonNegative) RecordHostSizeDomain(projected, receiverBase, memberName);
        if (memberName == "Length" && SmtTypeMapping.TypeNameForOpaqueSort(obj.Sort) == "String" && projected is ArithExpr characters)
            AssumeOneEmptyText(obj, characters);
        // A field that holds a record holds a valid one (#751).
        AssumeRecordChecks(projected, MemberRecordOf?.Invoke(receiverBase, memberName));
        return projected;
    }

    private readonly List<(Expr Text, BoolExpr Empty)> _measuredTexts = new();

    /// <summary>Only one text has no characters, and the solver sees a text as a symbol, so two empty inputs could
    /// otherwise differ.</summary>
    private void AssumeOneEmptyText(Expr text, ArithExpr length)
    {
        if (!_domainAxiomSeen.Add(("empty-text", text))) return;
        var empty = _ctx.MkEq(length, _ctx.MkInt(0));
        foreach (var other in _measuredTexts)
            _domainAxioms.Add(_ctx.MkImplies(_ctx.MkAnd(empty, other.Empty), _ctx.MkEq(text, other.Text)));
        _measuredTexts.Add((text, empty));
    }

    internal Func<BoundExpr, Expr, string, BoolExpr>? StringProjectionCheck { get; set; }

    private Expr RecordProjectionDomain(
        Expr app,
        string describedMember,
        string? baseTypeName,
        IntWidth width,
        bool nonNegative,
        IReadOnlyList<BoundCheck> aliasChecks)
    {
        SeedIntWidth(app, width);
        SeedBaseType(app, baseTypeName);

        if (nonNegative && app is ArithExpr sizeApp && _domainAxiomSeen.Add(("size", app)))
        {
            _domainAxioms.Add(_ctx.MkGe(sizeApp, _ctx.MkInt(0)));
        }

        if (baseTypeName is not null
            && SmtTypeMapping.TemporalDomain(baseTypeName) is { } fieldDomain
            && app is ArithExpr timeApp
            && _domainAxiomSeen.Add(("temporal", app)))
        {
            _domainAxioms.Add(_ctx.MkGe(timeApp, (ArithExpr)_ctx.MkInt(fieldDomain.Min)));
            _domainAxioms.Add(_ctx.MkLe(timeApp, (ArithExpr)_ctx.MkInt(fieldDomain.Max)));
        }

        if (baseTypeName is not null
            && app is ArithExpr { IsReal: false } intApp
            && WidthForBaseType(baseTypeName) != IntWidth.Unset
            && RepresentableRange(intApp, baseTypeName) is { } widthAxiom
            && _domainAxiomSeen.Add(("width", app)))
        {
            _domainAxioms.Add(widthAxiom);
        }

        if (baseTypeName is not null
            && SmtTypeMapping.DecimalDomain(baseTypeName) is not null
            && app is ArithExpr realApp && realApp.IsReal
            && _domainAxiomSeen.Add(("decimal", app)))
        {
            _domainAxioms.Add(_ctx.MkGe(realApp, RealNumeral(DecimalRange.Min)));
            _domainAxioms.Add(_ctx.MkLe(realApp, RealNumeral(DecimalRange.Max)));
            NoteDecimalInput(realApp);
        }

        if (_domainAxiomSeen.Add(("alias", app)))
        {
            var checks = aliasChecks;
            if (checks.Count > 0)
            {
                var valueEnv = new Dictionary<string, Expr>(StringComparer.Ordinal) { ["value"] = app };
                var outerPath = _pathStack.ToList();
                _pathStack.Clear();
                var checkMark = _overflowObligations.Count;
                try
                {
                    foreach (var check in checks)
                    {
                        var condition = baseTypeName == "String" && StringProjectionCheck is { } encodeString
                            ? encodeString(check.Condition, app, describedMember)
                            : Encode(check.Condition, valueEnv);
                        if (condition is not BoolExpr axiom)
                        {
                            throw new EncoderUnknownException(
                                $"`check` on the type of `{describedMember}` did not encode as Boolean");
                        }
                        AddProjectionCheck(axiom);
                    }
                    for (int i = checkMark; i < _overflowObligations.Count; i++)
                    {
                        AddProjectionCheck(InRange(_overflowObligations[i]));
                    }
                }
                finally
                {
                    _pathStack.Clear();
                    _pathStack.AddRange(outerPath);
                    DropObligationsSince(checkMark);
                }
            }
        }
        return app;
    }

    private void RecordHostSizeDomain(Expr value, string receiverBase, string member)
    {
        if (SmtEncodingPolicy.SmtEncodingPolicyFunctions.SizeHasHostWidth(receiverBase, member)
            && value is ArithExpr length && _domainAxiomSeen.Add(("host-size", value)))
            _domainAxioms.Add(_ctx.MkLe(length, _ctx.MkInt(int.MaxValue)));
    }

    private (Sort Sort, bool NonNegative, IntWidth Width, string? BaseType) ResolveProjectionRange(
        string declaringType, string memberName)
    {
        if (_memberType is not null)
        {
            var fieldBaseType = _memberType(declaringType, memberName);
            if (fieldBaseType is not null)
                return (
                    SmtTypeMapping.SortFor(_ctx, fieldBaseType),
                    NonNegative: false,
                    WidthForBaseType(fieldBaseType),
                    fieldBaseType);
        }

        if (SmtEncodingPolicy.SmtEncodingPolicyFunctions.SizeHasHostWidth(declaringType, memberName))
        {
            return (_ctx.IntSort, NonNegative: true, IntWidth.Bits64, "Integer");
        }

        throw new EncoderRefusalException(
            $"`{declaringType}.{memberName}` is refused: the encoder cannot determine the declared type "
            + $"of `{memberName}` on `{declaringType}`",
            VerificationFailureReason.RefusedOperator);
    }

    public static IntWidth WidthForBaseType(string baseTypeName) => baseTypeName switch
    {
        "Integer" => IntWidth.Bits64,
        _ => IntWidth.Unset,
    };

    private ArithExpr ToArith(Expr e)
    {
        if (e is ArithExpr a) return a;

        if (IsTierDecline(e))
        {
            throw new EncoderRefusalException(
                $"`{DescribeSort(e)}` carries no arithmetic in this tier, so an obligation "
                + "over it cannot be stated",
                VerificationFailureReason.RefusedOperator);
        }

        throw new EncoderUnknownException($"expected arithmetic operand, got {DescribeSort(e)}");
    }

    private BoolExpr ToBool(Expr e)
    {
        if (e is BoolExpr b) return b;
        throw new EncoderUnknownException($"expected boolean operand, got {DescribeSort(e)}");
    }

    // ---- match (#897) -------------------------------------------------------

    private readonly Dictionary<(uint Sort, string Union, string Variant), FuncDecl> _recognisers = new();
    private readonly Dictionary<(uint Sort, string Union, string Variant, string Field), FuncDecl> _payloadAccessors = new();

    private const string UnmatchedPrefix = "__match_unmatched_";

    private int _unmatchedSerial;

    private Expr EncodeMatch(BoundMatch match, IReadOnlyDictionary<string, Expr> env) =>
        EncodeStatementMatch(match, env)
            ?? throw new EncoderUnknownException("every arm of the `match` rejects, so the tier has no value to compare");

    /// <summary>The value of <paramref name="match"/>, or null when every arm it keeps rejects.</summary>
    internal Expr? EncodeStatementMatch(BoundMatch match, IReadOnlyDictionary<string, Expr> env)
    {
        if (match.IsFold)
            throw new EncoderUnknownException("a structural fold can visit a tree of arbitrary depth");
        RefuseHandlingForm(match);
        var subject = Encode(match.Subject, env);

        var liveArms = LiveArms(match);
        var union = UnionNamedByArms(liveArms);
        IReadOnlyList<EffectiveVariant>? variants = null;
        if (union is not null)
        {
            if (_variants?.DecisionVariants(union, match.Subject.Type) is not { } resolved)
            {
                throw new EncoderUnknownException(
                    $"match over `{union}` is not encoded by the SMT expression encoder: this tier "
                    + "has no effective variant list for that union, so it cannot state which "
                    + "values the subject can take");
            }
            variants = resolved;
            RecordVariantAxioms(subject, union, variants);
        }

        var variantNames = variants is null ? null : variants.Select(v => v.Name).ToList();
        var closed = match.Synthesized
            ? match.SubjectMeetsAnArm || liveArms.Any(a => a.Arm.Guard is null && a.Arm.Pattern is BoundWildcardPattern or BoundBinderPattern)
            : (Hir?.Owning(match).ClosedByUnguardedArms(match, variantNames)
                ?? BoundModule.ClosedByUnguardedArmsUntyped(match, variantNames));
        if (!closed)
        {
            throw new EncoderUnknownException(
                "match arms do not close the subject's domain, so the value of an unmatched "
                + "subject is not encoded by the SMT expression encoder");
        }

        var conditions = new List<BoolExpr>(match.Arms.Length);
        var bodies = new List<Expr?>(match.Arms.Length);
        var unmatchedSoFar = new List<BoolExpr>(match.Arms.Length);
        var conditionLines = new List<int>(match.Arms.Length);

        foreach (var (arm, armIndex) in liveArms)
        {
            var bindings = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var pattern = PatternPredicate(arm.Pattern, subject, bindings);
            var armEnv = bindings.Count == 0 ? env : ChildEnvironment(env, bindings);

            var reached = Conjoin(unmatchedSoFar, pattern);
            if (!pattern.IsTrue) conditionLines.Add(arm.Location.Line);
            var reachedLines = conditionLines.ToArray();
            PushPathGuard(reached, reachedLines);
            BoolExpr? guard = null;
            var leaves = arm.Guard is not null && OutcomeEntered is not null
                ? GuardLeaves.Of(arm.Guard)
                : [];
            try
            {
                for (var leaf = 0; leaf < leaves.Count; leaf++)
                    _guardLeaves[HirBinder.Unwrap(leaves[leaf])] = OutcomeKey.At(arm.Guard!.Location, BranchSiteKind.Guard, 2 * leaf);
                if (arm.Guard is not null)
                    guard = EncodeBool(arm.Guard, armEnv);
            }
            finally
            {
                foreach (var leaf in leaves)
                    _guardLeaves.Remove(HirBinder.Unwrap(leaf));
                PopPathGuard();
            }
            var condition = guard is null ? pattern : (BoolExpr)_ctx.MkAnd(pattern, guard);
            PushPathGuard(
                guard is null ? reached : (BoolExpr)_ctx.MkAnd(reached, guard),
                arm.Guard is null ? reachedLines : [.. reachedLines, arm.Guard.Location.Line]);
            Expr? body;
            try
            {
                OutcomeEntered?.Invoke(OutcomeKey.At(match.Location, BranchSiteKind.Match, armIndex), null, []);
                body = StatementArm is { } encodeArm && HirBinder.Unwrap(arm.Body) is BoundBlock statement
                    ? statement switch
                    {
                        { Form: BoundBlockForm.Block or BoundBlockForm.Statement } => encodeArm(statement, armEnv),
                        { Form: BoundBlockForm.ExpressionStatement, Result: { } value }
                            when HirBinder.Unwrap(value) is BoundMatch nested && BodyFlow.IsStatementShaped(nested) =>
                            EncodeStatementMatch(nested, armEnv),
                        _ => Encode(ArmValue(arm), armEnv),
                    }
                    : Encode(ArmValue(arm), armEnv);
            }
            finally
            {
                PopPathGuard();
            }

            conditions.Add(condition);
            bodies.Add(body);
            unmatchedSoFar.Add((BoolExpr)_ctx.MkNot(condition));
            if (arm.Guard is not null) conditionLines.Add(arm.Guard.Location.Line);
        }

        // An arm that rejects gives no value: its inputs leave the claim's domain where it records the rejection.
        if (bodies.LastOrDefault(body => body is not null)?.Sort is not { } sort)
            return null;
        // Where one arm always takes the subject, the last arm takes what the others leave.
        var last = bodies.Count - 1;
        var result = match.SubjectMeetsAnArm ? bodies[last--] : null;
        if (result is null)
        {
            result = _ctx.MkConst($"{UnmatchedPrefix}{_unmatchedSerial++}", sort);
            _computed.Add(result);
        }
        for (var i = last; i >= 0; i--)
        {
            if (bodies[i] is { } body)
                result = Ite(conditions[i], body, result, "a `match` arm yields");
        }
        return result;
    }

    /// <summary>The value of <paramref name="table"/>: the result of the first live row whose cells all hold, each
    /// cell read as a <c>match</c> pattern over its column. As for a <c>match</c>, rows that do not close the inputs
    /// refuse, so that no claim reads a value at an input that no row takes. A row that rejects gives no value, as a
    /// <c>match</c> arm that rejects does.</summary>
    private Expr EncodeTable(BoundTable table, IReadOnlyDictionary<string, Expr> env)
    {
        var closed = Hir?.Owning(table).ClosedByRows(table) ?? BoundModule.ClosedByRowsUntyped(table);
        if (!closed)
        {
            throw new EncoderUnknownException(
                "table rows do not close the inputs' domain, so the value of an input that no row "
                + "takes is not encoded by the SMT expression encoder");
        }

        var inputs = table.Inputs.Select(input => Encode(input, env)).ToList();
        var liveRows = Hir?.Owning(table).LiveRows(table) ?? BoundModule.LiveRowsUntyped(table);
        if (liveRows.Any(live => live.Row.Patterns.Length != inputs.Count))
            throw new EncoderUnknownException("a table row has a different number of cells than the table has inputs");
        for (var column = 0; column < inputs.Count; column++)
        {
            if (UnionNamedByPatterns(liveRows.Select(live => live.Row.Patterns[column])) is not { } union)
                continue;
            if (_variants?.DecisionVariants(union, table.Inputs[column].Type) is not { } variants)
            {
                throw new EncoderUnknownException(
                    $"table column over `{union}` is not encoded by the SMT expression encoder: this tier "
                    + "has no effective variant list for that union, so it cannot state which "
                    + "values the input can take");
            }
            RecordVariantAxioms(inputs[column], union, variants);
        }

        var conditions = new List<BoolExpr>(liveRows.Count);
        var results = new List<Expr?>(liveRows.Count);
        var unmatchedSoFar = new List<BoolExpr>(liveRows.Count);
        var conditionLines = new List<int>(liveRows.Count);
        foreach (var (row, rowIndex) in liveRows)
        {
            var bindings = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var cells = row.Patterns.Select((pattern, column) => PatternPredicate(pattern, inputs[column], bindings)).ToList();
            var condition = cells.Count == 1 ? cells[0] : (BoolExpr)_ctx.MkAnd(cells.ToArray());
            var rowEnv = bindings.Count == 0 ? env : ChildEnvironment(env, bindings);
            if (!condition.IsTrue) conditionLines.Add(row.Location.Line);
            PushPathGuard(Conjoin(unmatchedSoFar, condition), conditionLines.ToArray());
            try
            {
                OutcomeEntered?.Invoke(OutcomeKey.At(table.Location, BranchSiteKind.Table, rowIndex), null, []);
                results.Add(HirBinder.Unwrap(row.Result) is BoundBlock { Result: null } rejects
                    ? StatementArm is { } encodeArm
                        ? encodeArm(rejects, rowEnv)
                        : throw new EncoderUnknownException("a row that rejects is not encoded in this context")
                    : Encode(row.Result, rowEnv));
            }
            finally
            {
                PopPathGuard();
            }
            conditions.Add(condition);
            unmatchedSoFar.Add((BoolExpr)_ctx.MkNot(condition));
        }

        if (results.LastOrDefault(value => value is not null)?.Sort is not { } sort)
            throw new EncoderUnknownException("every row of the `match` rejects, so the tier has no value to compare");
        var unmatched = _ctx.MkConst($"{UnmatchedPrefix}{_unmatchedSerial++}", sort);
        _computed.Add(unmatched);
        var result = unmatched;
        for (var i = results.Count - 1; i >= 0; i--)
        {
            if (results[i] is { } value)
                result = Ite(conditions[i], value, result, "a decision-table row yields");
        }
        return result;
    }

    internal BoolExpr ArmCoverage(
        BoundMatch match,
        Expr subject,
        IReadOnlyDictionary<string, Expr> env,
        string? subjectUnion,
        IReadOnlyList<EffectiveVariant>? subjectVariants)
    {
        ArgumentNullException.ThrowIfNull(match);
        RefuseHandlingForm(match);

        var liveArms = LiveArms(match);
        var named = UnionNamedByArms(liveArms);
        if (named is not null
            && subjectUnion is not null
            && !string.Equals(named, subjectUnion, StringComparison.Ordinal))
        {
            throw new EncoderUnknownException(
                $"match arms name `{named}` while the subject is a `{subjectUnion}`, so the "
                + "subject's domain is not encoded by the SMT expression encoder");
        }

        if (subjectUnion is not null && subjectVariants is not null)
            RecordVariantAxioms(subject, subjectUnion, subjectVariants);

        var disjuncts = new List<BoolExpr>(liveArms.Count);
        foreach (var (arm, _) in liveArms)
        {
            var bindings = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var pattern = PatternPredicate(arm.Pattern, subject, bindings);
            if (arm.Guard is null)
            {
                disjuncts.Add(pattern);
                continue;
            }

            var armEnv = bindings.Count == 0 ? env : ChildEnvironment(env, bindings);
            PushPathGuard(pattern);
            try
            {
                disjuncts.Add((BoolExpr)_ctx.MkAnd(pattern, EncodeBool(arm.Guard, armEnv)));
            }
            finally
            {
                PopPathGuard();
            }
        }

        return disjuncts.Count == 1 ? disjuncts[0] : (BoolExpr)_ctx.MkOr(disjuncts.ToArray());
    }

    internal string? VariantInModel(
        RemoteModel model, Expr subject, string union, IReadOnlyList<EffectiveVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(variants);

        foreach (var variant in variants)
        {
            var recogniser = _ctx.MkApp(RecogniserFor(subject, union, variant.Name), subject);
            if (string.Equals(model.Eval(recogniser), "true", StringComparison.Ordinal)) return variant.Name;
        }
        return null;
    }

    internal IReadOnlyList<(string? Field, Expr Value)> CaseReadings(
        Expr subject, string union, EffectiveVariant variant, bool onlyRead = false)
    {
        ArgumentNullException.ThrowIfNull(variant);
        var readings = new List<(string? Field, Expr Value)>();
        bool Skips(string field) => onlyRead
            && !(_payloadAccessors.TryGetValue((subject.Sort.Id, union, variant.Name, field), out var accessor)
                && IsInput(_ctx.MkApp(accessor, subject)));
        if (variant.Holds is null)
        {
            foreach (var field in variant.PayloadFields.Where(field => !Skips(field)))
                AddReading(readings, field, () => BindPayloadField(subject, union, variant.Name, field));
            return readings;
        }
        if (_variants?.TypeCaseBaseType(union, variant.Name) is not { } caseBase || Skips(HeldValue))
            return readings;
        var held = CaseValue(subject, union, variant.Name, caseBase);
        if (_equality?.DeclaredFieldsOf(caseBase) is { Count: > 0 } fields)
        {
            if (onlyRead)
                return readings;
            foreach (var field in fields)
                AddReading(readings, field, () => EncodeProjection(held, field));
            return readings;
        }
        readings.Add((null, held));
        return readings;

        static void AddReading(List<(string? Field, Expr Value)> into, string field, Func<Expr> read)
        {
            try
            {
                into.Add((field, read()));
            }
            catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
            {
                // Left out: the counter-example shows the case without it.
            }
        }
    }

    private static BoundExpr ArmValue(BoundMatchArm arm) => HirBinder.Unwrap(arm.Body) switch
    {
        BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } value } => value,
        BoundBlock { Form: BoundBlockForm.Block } => throw new EncoderUnknownException(
            "match arm body form `Block` is not encoded by the SMT expression encoder"),
        _ => arm.Body,
    };

    private BoolExpr Conjoin(List<BoolExpr> prior, BoolExpr last)
    {
        if (prior.Count == 0) return last;
        var all = new BoolExpr[prior.Count + 1];
        prior.CopyTo(all);
        all[^1] = last;
        return (BoolExpr)_ctx.MkAnd(all);
    }

    private static Dictionary<string, Expr> ChildEnvironment(
        IReadOnlyDictionary<string, Expr> outer, Dictionary<string, Expr> bindings)
    {
        var child = new Dictionary<string, Expr>(outer, StringComparer.Ordinal);
        foreach (var binding in bindings) child[binding.Key] = binding.Value;
        return child;
    }

    internal void RefuseHandlingForm(BoundMatch match)
    {
        if (Hir?.Owning(match).HandlingOf(match) is { } handling)
            throw new EncoderUnknownException(HandlingFormRefusal(handling));
    }

    private IReadOnlyList<(BoundMatchArm Arm, int Index)> LiveArms(BoundMatch match) =>
        Hir?.Owning(match).LiveArms(match) ?? BoundModule.LiveArmsUntyped(match);

    private static string HandlingFormRefusal(RejectionHandling handling) =>
        $"match over `{handling.Errors.Name}` kinds and a success value of type `{handling.Success.Name}` "
        + "(a match over a rejecting call) is not encoded by the SMT expression encoder: the "
        + "subject is the call's outcome, which this tier has no sort for";

    private string? UnionNamedByArms(IReadOnlyList<(BoundMatchArm Arm, int Index)> arms) =>
        UnionNamedByPatterns(arms.Select(arm => arm.Arm.Pattern));

    private string? UnionNamedByPatterns(IEnumerable<BoundPattern> patterns)
    {
        string? union = null;
        foreach (var pattern in patterns)
        {
            // A case that binds names its union as the bare case does (#1241, D16).
            var head = pattern is BoundAsPattern binding ? binding.Inner : pattern;
            if (!TryReadVariantPattern(head, out var owner, out _, out _)) continue;
            if (union is null) { union = owner; continue; }
            if (!string.Equals(union, owner, StringComparison.Ordinal))
            {
                throw new EncoderUnknownException(
                    $"the patterns name two unions (`{union}` and `{owner}`), so the domain of the "
                    + "value they test is not encoded by the SMT expression encoder");
            }
        }
        return union;
    }

    /// <summary>The union and case <paramref name="pattern"/> tests, with its payload patterns as written. A case the
    /// engine builds is spelled <c>Union.Variants.Case</c>; a written case is read from the typed IR, and only when it
    /// names a case of the union of the value it meets.</summary>
    private bool TryReadVariantPattern(
        BoundPattern pattern, out string union, out string variant, out IReadOnlyList<BoundNode> payload)
    {
        if (TryReadBuiltVariantPattern(pattern, out union, out variant, out payload))
            return true;
        if (Hir?.Owning(pattern) is not { } hir
            || WrittenCases.OfPattern(pattern, hir, name => _variants?.VariantsOf(name)) is not var (owner, name))
            return false;
        union = owner;
        variant = name;
        payload = PayloadOf(pattern);
        return true;
    }

    /// <summary>The positions a case pattern destructures as written: the arguments of <c>Case(a, b)</c>, or the
    /// <c>Field: pattern</c>s of <c>Case { Field: pattern }</c>.</summary>
    private static IReadOnlyList<BoundNode> PayloadOf(BoundPattern pattern) => pattern switch
    {
        BoundVariantPattern { Head: not null } call => call.Payload,
        BoundRecordPattern record => record.Fields,
        _ => Array.Empty<BoundNode>(),
    };

    private bool TryReadBuiltVariantPattern(
        BoundPattern pattern, out string union, out string variant, out IReadOnlyList<BoundNode> payload)
    {
        if (pattern is BoundVariantPattern { Synthesized: true, UnionOwner: { Length: > 0 } synthOwner } synthVariant)
        {
            union = synthOwner;
            variant = synthVariant.Variant;
            payload = [.. synthVariant.Payload];
            return true;
        }

        union = string.Empty;
        variant = string.Empty;
        payload = Array.Empty<BoundNode>();
        if (Hir is not null && !pattern.Synthesized) return false;

        var (path, arguments) = pattern switch
        {
            _ when pattern.WrittenPath is { } parts => (parts, Array.Empty<BoundNode>()),
            _ when pattern.WrittenCallPath is { } parts => (parts, PayloadOf(pattern)),
            BoundRecordPattern record => ((IReadOnlyList<string>)record.WrittenTypeName.Split('.'), PayloadOf(pattern)),
            _ => ((IReadOnlyList<string>?)null, Array.Empty<BoundNode>()),
        };

        if (path is not { Count: >= 3 }) return false;
        if (!string.Equals(path[^2], "Variants", StringComparison.Ordinal)) return false;

        union = path[^3];
        variant = path[^1];
        payload = arguments;
        return true;
    }

    internal BoolExpr SubjectMatches(BoundPattern pattern, Expr subject) =>
        PatternPredicate(pattern, subject, new Dictionary<string, Expr>(StringComparer.Ordinal));

    /// <summary>A name a pattern binds: lowercase, and not <c>_</c>.</summary>
    private static bool IsBinderName(string? name) =>
        name is { Length: > 0 } and not "_" && !char.IsUpper(name[0]);

    internal BoolExpr PatternPredicate(
        BoundPattern pattern, Expr subject, Dictionary<string, Expr> bindings)
    {
        if (pattern is BoundWildcardPattern) return _ctx.MkTrue();

        if (pattern is BoundAsPattern binding)
        {
            var matched = PatternPredicate(binding.Inner, subject, bindings);
            bindings[binding.Name] =
                TryReadVariantPattern(binding.Inner, out var caseOwner, out var caseName, out _)
                    ? WholeCaseBinding(subject, caseOwner, caseName)
                    : subject;
            return matched;
        }

        if (pattern is BoundComparisonPattern { Subject.WrittenName: "_" } comparison)
        {
            var threshold = Encode(comparison.Operand, bindings, BaseTypeOf(subject));
            var (left, right) = OrderableOperands(comparison.Operator, subject, threshold);
            return comparison.Operator switch
            {
                "<" => _ctx.MkLt(left, right),
                "<=" => _ctx.MkLe(left, right),
                ">" => _ctx.MkGt(left, right),
                ">=" => _ctx.MkGe(left, right),
                _ => throw new EncoderUnknownException("unsupported relational pattern"),
            };
        }

        if (pattern is BoundLiteralPattern { Value: var value } && HirBinder.Unwrap(value) is BoundLiteral literal)
        {
            return Equate(subject, EncodeLiteral(literal, BaseTypeOf(subject)), BaseTypeOf(subject));
        }

        if (TryReadVariantPattern(pattern, out var owner, out var variant, out var payload))
        {
            var recogniser = (BoolExpr)_ctx.MkApp(RecogniserFor(subject, owner, variant), subject);
            BindPayload(subject, owner, variant, payload, bindings);
            return recogniser;
        }

        if ((Hir?.Owning(pattern).PatternAt(pattern) ?? (pattern.Synthesized ? pattern : null))
                is BoundRecordPattern { Scalar: not null }
            && pattern is BoundRecordPattern record)
        {
            var fields = new List<BoolExpr>();
            foreach (var field in record.Fields)
            {
                if (field.Pattern.WrittenName == "_") continue;
                var member = EncodeProjection(subject, field.Path[^1]);
                if (IsBinderName(field.Pattern.WrittenName))
                    bindings[field.Pattern.WrittenName!] = member;
                else
                    fields.Add(PatternPredicate(field.Pattern, member, bindings));
            }
            return fields.Count == 0 ? _ctx.MkTrue() : _ctx.MkAnd(fields);
        }

        throw new EncoderUnknownException(
            $"match arm pattern `{AstShape.Excerpt(pattern)}` is not encoded by the SMT expression encoder");
    }

    internal void BindCase(
        Expr subject, string union, string? caseName, string? whole,
        IReadOnlyList<BoundNode> payload, Dictionary<string, Expr> bindings)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(bindings);
        if (whole is not null)
            bindings[whole] = caseName is null ? subject : WholeCaseBinding(subject, union, caseName);
        if (caseName is null || payload.Count == 0)
            return;
        if (_variants?.TypeCaseBaseType(union, caseName) is not null)
        {
            BindPayload(subject, union, caseName, payload, bindings);
            return;
        }
        var fields = _variants?.VariantsOf(union)
            ?.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal))
            ?.PayloadFields;
        for (var i = 0; i < payload.Count; i++)
        {
            var (field, slot) = NamedPosition(payload[i]) switch
            {
                ({ Length: 1 } path, var named) => (path[0], named),
                _ when fields is not null && i < fields.Count => (fields[i], payload[i]),
                _ => (null, payload[i]),
            };
            if (field is not null && slot.WrittenName is { } binder and not "_")
                bindings[binder] = BindPayloadField(subject, union, caseName, field);
        }
    }

    /// <summary>The field path and the pattern of a position written <c>Field: pattern</c>, in a construction pattern
    /// or as an argument of a call pattern; null for a positional pattern.</summary>
    private static (System.Collections.Immutable.ImmutableArray<string> Path, BoundNode Slot)? NamedPosition(BoundNode item) => item switch
    {
        BoundRecordPatternField field => (field.Path, field.Pattern),
        BoundValuePattern { Value: var value } when HirBinder.Unwrap(value) is BoundFieldInit argument => (argument.Path, argument.Value),
        _ => null,
    };

    private Expr WholeCaseBinding(Expr subject, string union, string caseName) =>
        _variants?.TypeCaseBaseType(union, caseName) is { } caseBase
            ? CaseValue(subject, union, caseName, caseBase)
            : subject;

    private void BindPayload(
        Expr subject,
        string union,
        string variant,
        IReadOnlyList<BoundNode> payload,
        Dictionary<string, Expr> bindings)
    {
        if (payload.Count == 0) return;

        if (_variants?.TypeCaseBaseType(union, variant) is { } caseBase)
        {
            var held = CaseValue(subject, union, variant, caseBase);
            foreach (var item in payload)
            {
                if (NamedPosition(item) is not ({ Length: 1 } namedPath, var namedSlot))
                {
                    throw new EncoderUnknownException(
                        $"match arm destructures the type case `{union}.{variant}` positionally, so the "
                        + "binding names no field and is not encoded by the SMT expression encoder");
                }
                if (namedSlot.WrittenName == "_") continue;
                if (namedSlot.WrittenName is not { } fieldBinder)
                {
                    throw new EncoderUnknownException(
                        $"match arm payload pattern `{AstShape.Excerpt(namedSlot)}` is not encoded by the "
                        + "SMT expression encoder");
                }
                bindings[fieldBinder] = EncodeProjection(held, namedPath[0]);
            }
            return;
        }

        var fields = _variants?.VariantsOf(union)
            ?.FirstOrDefault(v => string.Equals(v.Name, variant, StringComparison.Ordinal))
            ?.PayloadFields;
        if (fields is null)
        {
            throw new EncoderUnknownException(
                $"match arm destructures `{union}.{variant}`, whose payload is not encoded by the "
                + "SMT expression encoder");
        }

        for (var i = 0; i < payload.Count; i++)
        {
            var (fieldName, slot) = NamedPosition(payload[i]) switch
            {
                ({ Length: 1 } path, var named) => (path[0], named),
                _ when i < fields.Count => (fields[i], payload[i]),
                _ => throw new EncoderUnknownException(
                    $"match arm destructures `{union}.{variant}` past its payload, so the binding "
                    + "names no field and is not encoded by the SMT expression encoder"),
            };

            if (slot.WrittenName == "_") continue;
            if (slot.WrittenName is not { } binder)
            {
                throw new EncoderUnknownException(
                    $"match arm payload pattern `{AstShape.Excerpt(slot)}` is not encoded by the "
                    + "SMT expression encoder");
            }

            bindings[binder] = BindPayloadField(subject, union, variant, fieldName);
        }
    }

    private Expr? CasePayloadRead(Expr obj, string receiverBase, string memberName)
    {
        if (_variants?.VariantsOf(receiverBase) is not { Count: > 0 } variants)
            return null;
        var owners = variants
            .Where(v => v.Holds is null && v.PayloadFields.Contains(memberName, StringComparer.Ordinal))
            .ToList();
        if (owners.Count == 0 || owners.Any(v => _variants.PayloadBaseType(receiverBase, v.Name, memberName) is null))
            return null;
        var reads = owners.Select(v => (Case: v.Name, Read: BindPayloadField(obj, receiverBase, v.Name, memberName))).ToList();
        if (reads.Any(r => !Equals(r.Read.Sort, reads[0].Read.Sort)))
        {
            throw new EncoderUnknownException(
                $"`{memberName}` is a payload field of several cases of `{receiverBase}` with different types, "
                + "so a read of it off the union value is not encoded by the SMT expression encoder");
        }
        var read = reads[^1].Read;
        for (var i = reads.Count - 2; i >= 0; i--)
            read = Ite((BoolExpr)_ctx.MkApp(RecogniserFor(obj, receiverBase, reads[i].Case), obj), reads[i].Read, read);
        return read;
    }

    private Expr BindPayloadField(Expr subject, string union, string variant, string field)
    {
        if (_variants?.PayloadReadRefusal(union, variant, field) is { } misread)
            throw new EncoderUnknownException($"match arm binds `{union}.{variant}.{field}`: {misread}");
        if (_variants?.PayloadBaseType(union, variant, field) is not { } baseType)
        {
            throw new EncoderUnknownException(
                $"match arm binds `{union}.{variant}.{field}`, whose declared type has no sort "
                + "here, so it is not encoded by the SMT expression encoder");
        }

        var app = _ctx.MkApp(PayloadAccessorFor(subject, union, variant, field, baseType), subject);
        if (!IsInput(subject))
        {
            SeedIntWidth(app, WidthForBaseType(baseType));
            SeedBaseType(app, baseType);
            return app;
        }
        _inputs.Add(app);
        return RecordProjectionDomain(
            app,
            $"{variant}.{field}",
            baseType,
            WidthForBaseType(baseType),
            nonNegative: false,
            _variants.PayloadAliasChecks(union, variant, field, Hir)
                ?? throw new EncoderUnknownException(
                    $"the alias checks of `{union}.{variant}.{field}` do not read in this module"));
    }

    private Expr CaseValue(Expr subject, string union, string caseName, string caseBase)
    {
        if (_variants?.TypeCaseReadRefusal(union, caseName) is { } misread)
            throw new EncoderUnknownException($"the case `{union}.{caseName}`: {misread}");
        var app = _ctx.MkApp(CaseValueFor(subject.Sort, union, caseName, SmtTypeMapping.SortFor(_ctx, caseBase)), subject);
        if (!IsInput(subject))
        {
            SeedIntWidth(app, WidthForBaseType(caseBase));
            SeedBaseType(app, caseBase);
            return app;
        }
        _inputs.Add(app);
        return RecordProjectionDomain(
            app,
            $"{union}.{caseName}",
            caseBase,
            WidthForBaseType(caseBase),
            // A held value is a declared type's value, never a size.
            nonNegative: false,
            _variants is null
                ? Array.Empty<BoundCheck>()
                : _variants.TypeCaseAliasChecks(union, caseName, Hir)
                    ?? throw new EncoderUnknownException(
                        $"the alias checks of the case `{union}.{caseName}` do not read in this module"));
    }

    private const string HeldValue = "\u0000case";

    private FuncDecl CaseValueFor(Sort unionSort, string union, string caseName, Sort caseSort)
    {
        var key = (unionSort.Id, union, caseName, HeldValue);
        if (_payloadAccessors.TryGetValue(key, out var existing)) return existing;
        var decl = _ctx.MkFuncDecl($"{union}_{caseName}_value", unionSort, caseSort);
        _payloadAccessors[key] = decl;
        return decl;
    }

    private Expr ConstructCase(Expr value, string union, string caseName)
    {
        if (_variants?.TypeCaseBaseType(union, caseName) is not { } caseBase)
        {
            throw new EncoderUnknownException(
                $"a value fills the case `{caseName}` of `{union}`, which this tier cannot read as a type "
                + "case, so the conversion is not encoded by the SMT expression encoder");
        }
        var caseSort = SmtTypeMapping.SortFor(_ctx, caseBase);
        if (!value.Sort.Equals(caseSort))
        {
            throw new EncoderUnknownException(
                $"a value of sort `{value.Sort}` fills the case `{caseName}` of `{union}`, whose type has the "
                + $"sort `{caseSort}`, so the conversion is not encoded by the SMT expression encoder");
        }
        var unionSort = SmtTypeMapping.SortFor(_ctx, union);
        var key = (unionSort.Id, union, caseName);
        if (!_caseConstructors.TryGetValue(key, out var constructor))
        {
            constructor = _ctx.MkFuncDecl($"mk_{union}_{caseName}", caseSort, unionSort);
            _caseConstructors[key] = constructor;
        }
        var term = _ctx.MkApp(constructor, value);
        _domainAxioms.Add((BoolExpr)_ctx.MkApp(RecogniserFor(term, union, caseName), term));
        _domainAxioms.Add(_ctx.MkEq(_ctx.MkApp(CaseValueFor(unionSort, union, caseName, caseSort), term), value));
        if (_variants?.VariantsOf(union) is { Count: > 0 } variants)
            RecordVariantAxioms(term, union, variants);
        return term;
    }

    private readonly Dictionary<(uint, string, string), FuncDecl> _caseConstructors = new();

    private Expr EncodePayloadCase(PayloadCaseConstruction.BuiltCase built, IReadOnlyDictionary<string, Expr> env)
    {
        var (union, variant, arguments) = (built.Union, built.Case.Name, built.Values);
        var fields = built.Case.PayloadFields;
        var values = new Expr[fields.Count];
        var sorts = new Sort[fields.Count];
        var bases = new string[fields.Count];
        foreach (var i in built.Written)
        {
            if (_variants!.PayloadBaseType(union, variant, fields[i]) is not { } baseType
                || HasNoScalarSort(baseType)
                || _variants.PayloadFieldIsTypeParameter(union, variant, fields[i]))
            {
                throw new EncoderRefusalException(
                    $"the case `{union}.{variant}` is built with a field `{fields[i]}` whose declared type has no "
                    + "sort here, so the case is not encoded by the SMT expression encoder",
                    VerificationFailureReason.RefusedOperator);
            }
            var sort = SmtTypeMapping.SortFor(_ctx, baseType);
            var value = EncodeBuiltValue(arguments[i], env, baseType, $"the field `{fields[i]}` of the case `{union}.{variant}`");
            if (sort is RealSort && value is IntExpr whole) value = _ctx.MkInt2Real(whole);
            if (!value.Sort.Equals(sort))
            {
                throw new EncoderRefusalException(
                    $"the field `{fields[i]}` of the case `{union}.{variant}` takes a value of sort `{value.Sort}` "
                    + $"where its type has the sort `{sort}`, so the case is not encoded by the SMT expression encoder",
                    VerificationFailureReason.RefusedOperator);
            }
            (values[i], sorts[i], bases[i]) = (value, sort, baseType);
        }

        var unionSort = SmtTypeMapping.SortFor(_ctx, union);
        var key = (unionSort.Id, union, variant);
        if (!_caseConstructors.TryGetValue(key, out var constructor))
        {
            constructor = _ctx.MkFuncDecl($"mk_{union}_{variant}", sorts, unionSort);
            _caseConstructors[key] = constructor;
        }
        var term = _ctx.MkApp(constructor, values);
        SeedBaseType(term, union);
        _domainAxioms.Add((BoolExpr)_ctx.MkApp(RecogniserFor(term, union, variant), term));
        for (var i = 0; i < fields.Count; i++)
        {
            _domainAxioms.Add(_ctx.MkEq(
                _ctx.MkApp(PayloadAccessorFor(term, union, variant, fields[i], bases[i]), term), values[i]));
            if (values[i] is ArithExpr computed && FieldRange(computed, bases[i]) is { } range)
                _overflowObligations.Add(new OverflowObligation(computed, range, CurrentPathGuard()));
        }
        RecordVariantAxioms(term, union, _variants!.VariantsOf(union)!);
        return term;
    }

    internal FuncDecl RecogniserFor(Expr subject, string union, string variant)
    {
        var key = (subject.Sort.Id, union, variant);
        if (_recognisers.TryGetValue(key, out var existing)) return existing;
        var decl = _ctx.MkFuncDecl($"is_{union}_{variant}", subject.Sort, _ctx.BoolSort);
        _recognisers[key] = decl;
        return decl;
    }

    private FuncDecl PayloadAccessorFor(
        Expr subject, string union, string variant, string field, string baseType)
    {
        var key = (subject.Sort.Id, union, variant, field);
        if (_payloadAccessors.TryGetValue(key, out var existing)) return existing;

        var decl = _ctx.MkFuncDecl(
            $"{union}_{variant}_{field}", subject.Sort, SmtTypeMapping.SortFor(_ctx, baseType));
        _payloadAccessors[key] = decl;
        return decl;
    }

    private BoolExpr? TryEncodeVariantTest(BoundBinary b, IReadOnlyDictionary<string, Expr> env)
    {
        foreach (var (value, named) in new[] { (b.Left, b.Right), (b.Right, b.Left) })
        {
            if (VariantValueNamed(named, env) is not var (union, variant))
                continue;
            if (_variants?.VariantsOf(union) is not { } variants
                || !variants.Any(v => v.Name == variant && v.IsPayloadFree))
                continue;
            var term = Encode(value, env);
            if (!string.Equals(BaseTypeOf(term), union, StringComparison.Ordinal))
                continue;
            RecordVariantAxioms(term, union, variants);
            return (BoolExpr)_ctx.MkApp(RecogniserFor(term, union, variant), term);
        }
        return null;
    }

    private static bool HasNoScalarSort(string baseType) =>
        baseType is "Option" or "List" or "Map" or "Set";

    private Expr EncodeBuiltValue(
        BoundExpr value, IReadOnlyDictionary<string, Expr> env, string baseType, string field)
    {
        try
        {
            return Encode(value, env, baseType);
        }
        catch (EncoderUnknownException unknown) when (unknown is not EncoderRefusalException)
        {
            throw new EncoderRefusalException(
                $"{field} is built from a value this tier does not encode ({unknown.Message}), so the "
                + "construction is not encoded by the SMT expression encoder",
                VerificationFailureReason.RefusedOperator);
        }
    }

    private const string WithPrefix = "__with_";

    private const string RecordPrefix = "__record_";

    // Serial for the record a literal builds, as for a `with`'s.
    private int _recordSerial;

    private Expr EncodeRecordLiteral(
        string typeName, IReadOnlyList<BoundFieldInit> assignments, IReadOnlyList<string> fields,
        IReadOnlyDictionary<string, Expr> env)
    {
        if (assignments.Any(a => a.Path.Length != 1 || a.IsMapEntry)
            || assignments.Select(a => a.Path[0]).Distinct(StringComparer.Ordinal).Count() != assignments.Count
            || !fields.All(f => assignments.Any(a => a.Path[0] == f)))
        {
            throw new EncoderRefusalException(
                $"a record literal of `{typeName}` that does not name each declared field once is not encoded "
                + "by the SMT expression encoder",
                VerificationFailureReason.RefusedOperator);
        }

        var result = _ctx.MkConst($"{RecordPrefix}{_recordSerial++}", SmtTypeMapping.SortFor(_ctx, typeName));
        SeedBaseType(result, typeName);
        _computed.Add(result);
        foreach (var assignment in assignments)
        {
            var name = assignment.Path[0];
            if (_equality!.FieldBaseType(typeName, name) is not { } fieldType || HasNoScalarSort(fieldType))
            {
                throw new EncoderRefusalException(
                    $"the field `{typeName}.{name}` of a record literal has a declared type with no sort here, so "
                    + "the literal is not encoded by the SMT expression encoder",
                    VerificationFailureReason.RefusedOperator);
            }
            var read = EncodeProjection(result, name);
            var value = EncodeBuiltValue(assignment.Value, env, fieldType, $"the field `{typeName}.{name}` of a record literal");
            if (read is RealExpr && value is IntExpr whole) value = _ctx.MkInt2Real(whole);
            if (read.Sort != value.Sort)
            {
                throw MismatchedSorts("a record literal sets", read, value,
                    VerificationFailureReason.RefusedOperator);
            }
            _domainAxioms.Add(_ctx.MkEq(read, value));
            if (value is ArithExpr computed && FieldRange(computed, BaseTypeOf(read)) is { } range)
                _overflowObligations.Add(new OverflowObligation(computed, range, CurrentPathGuard()));
        }
        return result;
    }

    private int _withSerial;

    private readonly HashSet<Expr> _computed = new();

    // The reads already found to be inputs' (IsInput).
    private readonly HashSet<Expr> _inputs = new();

    private bool IsInput(Expr term)
    {
        if (_inputs.Contains(term)) return true;
        if (_computed.Contains(term)) return false;
        if (term.IsConst && term.FuncDecl.IsUninterpreted)
            return true;
        if (term.IsITE) return IsInput(term.Args[1]) && IsInput(term.Args[2]);
        return false;
    }

    private Expr EncodeWith(BoundWith with, IReadOnlyDictionary<string, Expr> env)
    {
        var baseTerm = Encode(with.Base, env);
        var typeName = BaseTypeOf(baseTerm)
            ?? (IsOpaque(baseTerm.Sort) ? SmtTypeMapping.TypeNameForOpaqueSort(baseTerm.Sort) : null);
        if (typeName is null || _equality?.DeclaredFieldsOf(typeName) is not { Count: > 0 } fields)
        {
            throw new EncoderUnknownException(
                "`with` is not encoded over a value that is not a shape or entity this module can see");
        }

        var result = _ctx.MkConst($"{WithPrefix}{_withSerial++}", baseTerm.Sort);
        SeedBaseType(result, typeName);
        _computed.Add(result);

        // The values run in written order (ADR-0072), so a call written later assumes its checks only for what follows it.
        var updates = new Dictionary<string, Expr>(StringComparer.Ordinal);
        foreach (var assignment in with.Updates)
        {
            if (HirBinder.Unwrap(assignment) is not BoundFieldInit { Path.Length: 1 } field)
            {
                throw new EncoderUnknownException(
                    "`with` is not encoded with a nested or indexed field path");
            }
            var name = field.Path[0];
            var read = EncodeProjection(result, name);
            var value = Encode(field.Value, env, _equality.FieldBaseType(typeName, name));
            if (read is RealExpr && value is IntExpr whole) value = _ctx.MkInt2Real(whole);
            if (value is ArithExpr computed && FieldRange(computed, BaseTypeOf(read)) is { } range)
                _overflowObligations.Add(new OverflowObligation(computed, range, CurrentPathGuard()));
            updates[name] = value;
        }

        foreach (var name in fields)
        {
            var read = EncodeProjection(result, name);
            var value = updates.TryGetValue(name, out var update) ? update : EncodeProjection(baseTerm, name);
            if (read.Sort != value.Sort)
            {
                throw MismatchedSorts("a `with` update sets", read, value,
                    VerificationFailureReason.RefusedOperator);
            }
            _domainAxioms.Add(_ctx.MkEq(read, value));
        }
        return result;
    }

    private static RuntimeRange? FieldRange(ArithExpr term, string? baseTypeName)
    {
        if (baseTypeName is null) return null;
        if (term.IsReal)
            return SmtTypeMapping.DecimalDomain(baseTypeName) is not null ? DecimalRange : null;
        if (SmtTypeMapping.TemporalDomain(baseTypeName) is not null)
            return RangeFor(IntWidth.Bits64, baseTypeName);
        return WidthForBaseType(baseTypeName) is var width && width != IntWidth.Unset ? RangeFor(width) : null;
    }

    internal Expr Project(Expr obj, string memberName) => EncodeProjection(obj, memberName);

    internal bool UsesStringLength => _projections.Keys.Any(k => k is { DeclaringType: "String", Member: "Length" });

    internal int InputFieldReadCount => _inputFieldReads.Count;

    internal sealed record FieldRead(string Name, Expr Value, string? Type, IReadOnlyList<FieldRead> Fields);

    internal (string? Type, IReadOnlyList<FieldRead> Fields) FieldsReadOff(Expr receiver, int since)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        return ReadsOff(receiver.Id, since, depth: 0);
    }

    private (string? Type, IReadOnlyList<FieldRead> Fields) ReadsOff(uint receiver, int since, int depth)
    {
        var reads = new List<(string Type, string Member, Expr Read)>();
        for (var i = since; i < _inputFieldReads.Count; i++)
        {
            var (from, type, member, read) = _inputFieldReads[i];
            if (from == receiver && !reads.Any(r => string.Equals(r.Member, member, StringComparison.Ordinal)))
                reads.Add((type, member, read));
        }
        if (reads.Count == 0) return (null, []);
        var receiverType = reads[0].Type;
        var declared = (_equality?.DeclaredFieldsOf(receiverType) ?? []).ToList();
        var fields = reads
            .OrderBy(r => declared.IndexOf(r.Member) is var at && at >= 0 ? at : int.MaxValue)
            .Select(r =>
            {
                var (type, nested) = depth < 2 ? ReadsOff(r.Read.Id, since, depth + 1) : (null, []);
                return new FieldRead(r.Member, r.Read, type, nested);
            })
            .ToList();
        return (receiverType, fields);
    }

    internal const string VariantValuePrefix = "__variant_";

    internal bool IsMintedSymbol(string name) =>
        name.StartsWith(VariantValuePrefix, StringComparison.Ordinal)
        || name.StartsWith(UnmatchedPrefix, StringComparison.Ordinal)
        || name.StartsWith(WithPrefix, StringComparison.Ordinal)
        || name.StartsWith(RecordPrefix, StringComparison.Ordinal)
        || _recognisers.Values.Any(f => string.Equals(f.Name.ToString(), name, StringComparison.Ordinal))
        || _payloadAccessors.Values.Any(f => string.Equals(f.Name.ToString(), name, StringComparison.Ordinal))
        || _caseConstructors.Values.Any(f => string.Equals(f.Name.ToString(), name, StringComparison.Ordinal))
        || _projections.Values.Any(f => string.Equals(f.Name.ToString(), name, StringComparison.Ordinal));

    /// <summary>The union and case a name spells as a value: <c>Union.Variants.Case</c> as the engine builds it, a
    /// written <c>Active</c> or <c>Status.Active</c> as the typed IR resolves it, or a qualified <c>Union.Case</c>.</summary>
    private (string Union, string Variant)? VariantValueNamed(BoundExpr node, IReadOnlyDictionary<string, Expr> env)
    {
        if (Hir?.Owning(node) is { } hir && WrittenCases.OfValue(node, hir) is { } named)
            return named;
        if ((Hir is null || node.Synthesized) && node.WrittenPath is [.., var builtUnion, "Variants", var builtCase])
            return (builtUnion, builtCase);
        if (Hir is { } activeHir)
        {
            var symbol = node switch
            {
                BoundReference reference => reference.Symbol,
                BoundPath path => path.Symbol,
                _ => null,
            };
            if (symbol is BoundVariantSymbol { Owner: var symbolOwner, Name: var symbolCase }
                && WrittenCases.UnionName(symbolOwner, activeHir) is { } symbolUnion)
                return (symbolUnion, symbolCase);
        }
        return node.WrittenPath is { Count: >= 2 } q && !env.ContainsKey(q[0])
            ? (q[^2], q[^1])
            : null;
    }

    private Expr? TryEncodeVariantValue(string union, string variant)
    {
        if (_variants?.VariantsOf(union) is not { } variants
            || !variants.Any(v => v.Name == variant && v.IsPayloadFree))
        {
            return null;
        }
        var term = _ctx.MkConst($"{VariantValuePrefix}{union}_{variant}", SmtTypeMapping.SortFor(_ctx, union));
        SeedBaseType(term, union);
        RecordVariantAxioms(term, union, variants);
        if (_domainAxiomSeen.Add(("variant:" + variant, term)))
            _domainAxioms.Add((BoolExpr)_ctx.MkApp(RecogniserFor(term, union, variant), term));
        return term;
    }

    private BoolExpr? VariantEquality(
        Expr left, Expr right, string union, string? path, HashSet<string>? visiting, ref int budget, bool everyField)
    {
        if (_variants?.VariantsOf(union) is not { Count: > 0 } variants)
        {
            return null;
        }
        (Expr Other, string Variant)? named = null;
        if (variants.Any(v => v.PayloadFields.Count > 0))
        {
            named = PayloadFreeVariantValue(right, union, variants) is { } onRight ? (left, onRight)
                : PayloadFreeVariantValue(left, union, variants) is { } onLeft ? (right, onLeft)
                : null;
        }
        if (--budget < 0)
        {
            throw new EncoderRefusalException(
                $"equality at `{path}` is refused: expanding it to the declared equality (§3.7.5) exceeds "
                + $"the {MaxEqualityConjuncts}-comparison budget",
                VerificationFailureReason.EqualityInexpressible);
        }
        if (named is { } hit)
        {
            RecordVariantAxioms(hit.Other, union, variants);
            return (BoolExpr)_ctx.MkApp(RecogniserFor(hit.Other, union, hit.Variant), hit.Other);
        }
        RecordVariantAxioms(left, union, variants);
        RecordVariantAxioms(right, union, variants);
        visiting ??= new HashSet<string>(StringComparer.Ordinal);
        var holds = variants.Any(v => v.Holds is not null || v.PayloadFields.Count > 0);
        if (holds && !visiting.Add(union))
        {
            return OneTerm(left, right, path, ref budget, everyField,
                $"equality at `{path}` is refused: type `{union}` transitively contains itself, and "
                + "the encoder's single-uninterpreted-sort model cannot unfold a recursive envelope");
        }
        try
        {
            var same = new BoolExpr[variants.Count];
            for (var i = 0; i < variants.Count; i++)
            {
                var v = variants[i];
                var both = (BoolExpr)_ctx.MkAnd(
                    (BoolExpr)_ctx.MkApp(RecogniserFor(left, union, v.Name), left),
                    (BoolExpr)_ctx.MkApp(RecogniserFor(right, union, v.Name), right));
                if (v.Holds is not null)
                {
                    if (_variants.TypeCaseBaseType(union, v.Name) is not { } caseBase)
                    {
                        throw new EncoderRefusalException(
                            $"equality at `{path}` is refused: the type the case `{union}.{v.Name}` holds "
                            + "does not resolve to a single visible declaration, so its equality is unpinned",
                            VerificationFailureReason.EqualityInexpressible);
                    }
                    both = _ctx.MkAnd(both, Equate(
                        CaseValue(left, union, v.Name, caseBase),
                        CaseValue(right, union, v.Name, caseBase),
                        $"{path}.{v.Name}",
                        visiting,
                        ref budget,
                        caseBase,
                        everyField));
                }
                foreach (var field in v.PayloadFields)
                {
                    if (_variants.PayloadBaseType(union, v.Name, field) is not { } fieldBase)
                    {
                        throw new EncoderRefusalException(
                            $"equality at `{path}` is refused: the declared type of the payload field "
                            + $"`{union}.{v.Name}.{field}` does not resolve to a single visible declaration, "
                            + "so its equality is unpinned",
                            VerificationFailureReason.EqualityInexpressible);
                    }
                    both = _ctx.MkAnd(both, Equate(
                        BindPayloadField(left, union, v.Name, field),
                        BindPayloadField(right, union, v.Name, field),
                        $"{path}.{v.Name}.{field}",
                        visiting,
                        ref budget,
                        fieldBase,
                        everyField));
                }
                same[i] = both;
            }
            return same.Length == 1 ? same[0] : _ctx.MkOr(same);
        }
        finally
        {
            if (holds) visiting.Remove(union);
        }
    }

    private static string? PayloadFreeVariantValue(
        Expr term, string union, IReadOnlyList<EffectiveVariant> variants)
    {
        if (!term.IsConst) return null;
        var name = term.FuncDecl.Name.ToString();
        return variants.FirstOrDefault(v => v.IsPayloadFree
            && string.Equals(name, $"{VariantValuePrefix}{union}_{v.Name}", StringComparison.Ordinal))?.Name;
    }

    internal void AssertVariantDomain(Expr subject, string union, IReadOnlyList<EffectiveVariant> variants) =>
        RecordVariantAxioms(subject, union, variants);

    private void RecordVariantAxioms(
        Expr subject, string union, IReadOnlyList<EffectiveVariant> variants)
    {
        if (variants.Count == 0)
        {
            throw new EncoderUnknownException(
                $"match over `{union}` is not encoded by the SMT expression encoder: the union "
                + "has no effective variants, so the subject's domain is empty");
        }
        if (!_domainAxiomSeen.Add(("match:" + union, subject))) return;

        var recognisers = new BoolExpr[variants.Count];
        for (var i = 0; i < variants.Count; i++)
        {
            recognisers[i] = (BoolExpr)_ctx.MkApp(
                RecogniserFor(subject, union, variants[i].Name), subject);
        }

        // Exhaustiveness: the value IS one of the variants.
        _domainAxioms.Add(recognisers.Length == 1 ? recognisers[0] : (BoolExpr)_ctx.MkOr(recognisers));

        for (var i = 0; i < recognisers.Length; i++)
        {
            for (var j = i + 1; j < recognisers.Length; j++)
            {
                _domainAxioms.Add((BoolExpr)_ctx.MkNot(_ctx.MkAnd(recognisers[i], recognisers[j])));
            }
        }
    }

}
