using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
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
    private readonly Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? _fallback;

    private readonly List<BoolExpr> _domainAxioms = new();
    private readonly HashSet<(string Kind, Expr Term)> _domainAxiomSeen = new();

    public IReadOnlyList<BoolExpr> DomainAxioms => _domainAxioms;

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
        SeedBaseType(result, "Rational");
        return result;
    }

    private ArithExpr EncodeRounded(RoundedExpr rounded, IReadOnlyDictionary<string, Expr> env)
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
        var tie = rounded.RoundingMode switch
        {
            "HalfEven" => _ctx.MkEq(_ctx.MkMod(floor, _ctx.MkInt(2)), _ctx.MkInt(1)),
            "HalfUp" => positive,
            _ => _ctx.MkNot(positive),
        };
        Expr selected = rounded.RoundingMode switch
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

    private readonly Dictionary<AstNode, OutcomeKey> _guardLeaves = new(ReferenceEqualityComparer.Instance);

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
            SeedBaseType(result, "Rational");
        return result;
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

    public Func<AstNode, string?>? TableBase { get; init; }

    public Func<AstNode, bool>? TableWidens { get; init; }

    public Func<AstNode, int, bool>? ReadsAliasValue { get; init; }

    public Func<AstNode, bool>? ReadsOptionPayload { get; init; }

    public Func<QualifiedIdentifierExpr, bool>? ReadsVariant { get; init; }

    public Func<AstNode, (string Union, string Case)?>? TableCase { get; init; }

    public Func<AstNode, string?>? BareUnion { get; init; }

    public Func<AstNode, bool>? CallsFunction { get; init; }

    public Func<string, string, string?>? MemberReadRefusal { get; init; }
    public Func<string, string, Trulic.Compiler.Analysis.CheckedType?>? MemberRecordOf { get; init; }

    /// <summary>The typed IR of the module whose values this encoder reads; a value of another module's check reads
    /// the typed IR of that module (<see cref="BoundModule.Owning"/>).</summary>
    internal BoundModule? Hir { get; init; }

    private int _recordDepth;
    private const int MaxRecordDepth = 3;

    internal void AssumeRecordChecks(Expr record, Trulic.Compiler.Analysis.CheckedType? recordType)
    {
        if (recordType is not { IsRecord: true, Checks.Count: > 0 } type
            || !IsInput(record) || _recordDepth >= MaxRecordDepth
            || !_domainAxiomSeen.Add(("record", record)))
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
                    var read = new HashSet<string>(StringComparer.Ordinal);
                    Trulic.Compiler.Analysis.Binding.FreeIdentifiers.CollectEvaluatedHeads(check.Condition, read);
                    var env = new Dictionary<string, Expr>(StringComparer.Ordinal);
                    foreach (var field in type.Fields)
                        if (read.Contains(field.Name))
                            env[field.Name] = EncodeProjection(record, field.Name);
                    if (Encode(check.Condition, env) is not BoolExpr holds)
                        continue;
                    axioms.Add(holds);
                    for (int i = mark; i < _overflowObligations.Count; i++)
                        axioms.Add(InRange(_overflowObligations[i]));
                    _domainAxioms.AddRange(axioms);
                    _recordAxioms.AddRange(axioms.Select(axiom => (axiom, type.Name)));
                }
                catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                {
                    // A check Z3 does not read is no fact about the record.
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

    private readonly Func<string, string, IReadOnlyList<CheckClause>>? _memberChecks;

    private readonly DeclaredEqualityModel? _equality;

    private readonly MatchVariantModel? _variants;

    public SmtExprEncoder(Context ctx)
        : this(ctx, fallback: null) { }

    public SmtExprEncoder(
        Context ctx,
        Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? fallback)
        : this(ctx, fallback, memberType: null) { }

    public SmtExprEncoder(
        Context ctx,
        Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? fallback,
        Func<string, string, string?>? memberType)
        : this(ctx, fallback, memberType, equality: null) { }

    public SmtExprEncoder(
        Context ctx,
        Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? fallback,
        Func<string, string, string?>? memberType,
        DeclaredEqualityModel? equality)
        : this(ctx, fallback, memberType, equality, memberChecks: null, variants: null) { }

    public SmtExprEncoder(
        Context ctx,
        Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? fallback,
        Func<string, string, string?>? memberType,
        DeclaredEqualityModel? equality,
        Func<string, string, IReadOnlyList<CheckClause>>? memberChecks,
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
        AstNode node, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType = null, bool beforeCase = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(env);

        if (ReadsOptionPayload?.Invoke(node) == true)
            throw new EncoderUnknownException("this tier states no payload of an `Option` that a guard proves holds one");
        var term = EncodeTerm(node, env, expectedBaseType);
        if (term is IntExpr whole && TableWidens?.Invoke(node) == true)
            term = _ctx.MkInt2Real(whole);
        Encoded?.Invoke(node, term);
        if (OutcomeEntered is not null && _guardLeaves.TryGetValue(node, out var leaf) && term is BoolExpr holds)
        {
            OutcomeEntered(leaf, (BoolExpr)_ctx.MkNot(holds), [node.Location.Line]);
            OutcomeEntered(leaf with { OutcomeId = leaf.OutcomeId + 1 }, holds, [node.Location.Line]);
        }
        return !beforeCase && TableCase?.Invoke(node) is { } toCase ? ConstructCase(term, toCase.Union, toCase.Case) : term;
    }

    internal Action<AstNode, Expr>? Encoded { get; set; }

    internal int PathDepth => _pathStack.Count;

    internal void TrimPath(int depth)
    {
        if (depth >= 0 && depth < _pathStack.Count)
        {
            _pathStack.RemoveRange(depth, _pathStack.Count - depth);
            _pathLines.RemoveRange(depth, _pathLines.Count - depth);
        }
    }

    private static bool IsConversionCall(CallExpr call) =>
        call.Arguments.Count == 0
        && CalleeNameOf(call) is ("toDecimalExact" or "toIntegerExact")
        && HasMemberCallReceiver(call);

    private static string? RemainderCallName(CallExpr call) =>
        call.Arguments.Count == 1
        && CalleeNameOf(call) is ("mod" or "rem") and var name
        && HasMemberCallReceiver(call)
            ? name
            : null;

    private static bool HasMemberCallReceiver(CallExpr call) => call.Target is
        MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 };

    private Expr EncodeMemberCallReceiver(CallExpr call, IReadOnlyDictionary<string, Expr> env) => call.Target switch
    {
        MemberAccessExpr member => Encode(member.Object, env),
        QualifiedIdentifierExpr { Parts.Count: >= 2 } path => EncodeQualifiedProjection(path, env, path.Parts.Count - 1),
        _ => throw new EncoderUnknownException($"call target `{call.Target.GetType().Name}` has no receiver"),
    };

    private ArithExpr EncodeRemainder(string name, CallExpr call, IReadOnlyDictionary<string, Expr> env)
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

    private Expr EncodeTerm(AstNode node, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType)
    {
        if ((expectedBaseType ?? TableBase?.Invoke(node)) == "Decimal"
            && LiteralShapes.AsNumericLiteral(node) is { } literal)
        {
            var sign = node is UnaryExpr { Operator: "-" } ? "-" : "";
            var value = _ctx.MkReal(sign + literal.RawValue);
            _overflowObligations.Add(new OverflowObligation(value, DecimalRange, CurrentPathGuard(),
                Condition: HeldExactly(value), Kind: DefectKind.NonRepresentableConversion));
            return value;
        }
        switch (node)
        {
            case CallExpr conversion when IsConversionCall(conversion):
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
            case CallExpr remainder when RemainderCallName(remainder) is { } remainderName:
                return EncodeRemainder(remainderName, remainder, env);
            case LiteralExpr lit:
                return EncodeLiteral(lit, expectedBaseType
                    ?? TableBase?.Invoke(lit));
            case IdentifierExpr id:
                if (env.TryGetValue(id.Name, out var bound))
                    return bound;
                if (VariantValueNamed(id, env) is var (bareUnion, bareCase)
                    && TryEncodeVariantValue(bareUnion, bareCase) is { } bareValue)
                    return bareValue;
                throw new EncoderUnknownException($"identifier `{id.Name}` is not bound");
            case BinaryExpr b:
                return EncodeBinary(b, env, expectedBaseType);
            case UnaryExpr u:
                return EncodeUnary(u, env);
            case IfExpr ife:
                return EncodeIfExpr(ife, env);
            case MemberAccessExpr m when ReadsAliasValue?.Invoke(m, 0) == true:
                return Encode(m.Object, env);
            case MemberAccessExpr m:
                return EncodeProjection(Encode(m.Object, env), m.MemberName);
            case QualifiedIdentifierExpr q:
                return EncodeQualifiedProjection(q, env);
            case MatchExpr m:
                return EncodeMatch(m, env);
            case WithExpr w:
                return EncodeWith(w, env);
            case CallExpr or ConstructExpr when _variants is not null
                && PayloadCaseConstruction.Of(
                    node, _variants.VariantsOf, BareUnion ?? (_ => null), CallsFunction ?? (_ => false), env.ContainsKey) is { } built:
                return EncodePayloadCase(built, env);
            case ConstructExpr { Type.TypeArgs.Count: 0 } record
                when _equality?.DeclaredFieldsOf(record.Type.Name) is { Count: > 0 } declared:
                return EncodeRecordLiteral(record, declared, env);
            case RoundedExpr rounded:
                return EncodeRounded(rounded, env);
            default:
                if (_fallback is not null)
                {
                    return _fallback(node, env);
                }
                throw new EncoderUnknownException(
                    CalleeNameOf(node) is { } callee
                        ? $"call to `{callee}` is not encoded by the SMT expression encoder"
                        : $"expression form `{node.GetType().Name}` is not encoded by the SMT expression encoder");
        }
    }

    private static string? CalleeNameOf(AstNode node) => node switch
    {
        CallExpr { Target: MemberAccessExpr member } => member.MemberName,
        CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 1 } qualified } => qualified.Parts[^1],
        CallExpr { Target: IdentifierExpr identifier } => identifier.Name,
        _ => null,
    };

    public BoolExpr EncodeBool(AstNode node, IReadOnlyDictionary<string, Expr> env)
    {
        var encoded = Encode(node, env);
        if (encoded is not BoolExpr bexpr)
        {
            throw new EncoderUnknownException(
                $"expression `{node.GetType().Name}` did not encode as Boolean");
        }
        return bexpr;
    }

    private Expr EncodeLiteral(LiteralExpr lit, string? expectedBaseType) => lit.Kind switch
    {
        LiteralKind.Integer => _ctx.MkNumeral(lit.RawValue, expectedBaseType is "Rational" or "Decimal" ? _ctx.RealSort : _ctx.IntSort),
        LiteralKind.Decimal => _ctx.MkNumeral(lit.RawValue, _ctx.RealSort),
        LiteralKind.Boolean => lit.RawValue is "true" ? _ctx.MkTrue() : _ctx.MkFalse(),
        LiteralKind.String => EncodeStringLiteral(lit, expectedBaseType),
        _ => throw new EncoderUnknownException($"literal kind `{lit.Kind}` is not encoded"),
    };

    private ArithExpr EncodeStringLiteral(LiteralExpr lit, string? expectedBaseType)
    {
        if (SmtTimeLiteral.WholeNumberFor(expectedBaseType, lit.RawValue) is { } count)
            return TimeLiteralTerm(expectedBaseType!, count);

        throw new EncoderRefusalException(
            expectedBaseType is null
                ? $"the literal `\"{lit.RawValue}\"` is refused: nothing in this position "
                  + "declares a type for it, and a bare `String` is an uninterpreted sort with "
                  + "no term that names one element (ADR-0028)"
                : $"the literal `\"{lit.RawValue}\"` is refused: it names no `{expectedBaseType}` "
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
        BinaryExpr b, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType)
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

    private static bool IsStringLiteral(AstNode node) =>
        node is LiteralExpr { Kind: LiteralKind.String };

    private Expr EncodeBinary(
        BinaryExpr b, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType = null)
    {
        if (b.Operator is "&&" or "||")
        {
            return EncodeShortCircuit(b, env);
        }

        if (b.Operator is "==" or "!=" && TryEncodeVariantTest(b, env) is { } test)
        {
            return b.Operator == "==" ? test : _ctx.MkNot(test);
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
            "!=" => _ctx.MkNot(
                Equate(left, right, SharedBaseType("!=", BaseTypeOf(left), BaseTypeOf(right)))),
            "<" => Compare("<", left, right, _ctx.MkLt),
            "<=" => Compare("<=", left, right, _ctx.MkLe),
            ">" => Compare(">", left, right, _ctx.MkGt),
            ">=" => Compare(">=", left, right, _ctx.MkGe),
            _ => throw new EncoderUnknownException($"binary operator `{b.Operator}` is not encoded"),
        };
    }

    private BoolExpr EncodeShortCircuit(BinaryExpr b, IReadOnlyDictionary<string, Expr> env)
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

    public BoolExpr Equate(Expr left, Expr right, string? declaredTypeName = null)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var budget = MaxEqualityConjuncts;
        return Equate(left, right, path: null, visiting: null, budget: ref budget, declaredTypeName);
    }

    private const int MaxEqualityConjuncts = 4096;

    private BoolExpr Equate(
        Expr left, Expr right, string? path, HashSet<string>? visiting, ref int budget,
        string? declaredTypeName = null)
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

        if (VariantEquality(left, right, typeName, path, visiting, ref budget) is { } sameVariant)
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
            throw new EncoderRefusalException(
                $"equality at `{path}` is refused: type `{typeName}` has no declared equality the SMT "
                + $"encoder can expand (§3.7.5) — {plan.Note}, so the obligation is not discharged",
                VerificationFailureReason.EqualityInexpressible);
        }

        visiting ??= new HashSet<string>(StringComparer.Ordinal);
        if (!visiting.Add(typeName))
        {
            throw new EncoderRefusalException(
                $"equality at `{path}` is refused: type `{typeName}` transitively contains itself, and "
                + "the encoder's single-uninterpreted-sort model cannot unfold a recursive envelope",
                VerificationFailureReason.EqualityInexpressible);
        }

        try
        {
            var conjuncts = new List<BoolExpr>(plan.Fields.Count);
            foreach (var field in plan.Fields)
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
                    fieldType));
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
        if (!SortsMeet(left, right) && (IsTierDecline(left) || IsTierDecline(right)))
        {
            throw MismatchedSorts("an equality compares", left, right,
                VerificationFailureReason.EqualityInexpressible);
        }

        return _ctx.MkEq(left, right);
    }

    private bool IsOpaque(Sort sort)
        => sort != _ctx.IntSort && sort != _ctx.RealSort && sort != _ctx.BoolSort;

    private Expr EncodeUnary(UnaryExpr u, IReadOnlyDictionary<string, Expr> env)
    {
        var inner = Encode(u.Operand, env);
        return u.Operator switch
        {
            "-" => TrackArithmetic(_ctx.MkUnaryMinus(ToArith(inner)), WidthOf(inner)),
            "!" or "not" => _ctx.MkNot(ToBool(inner)),
            _ => throw new EncoderUnknownException($"unary operator `{u.Operator}` is not encoded"),
        };
    }

    internal Expr EncodeCondition(AstNode condition, IReadOnlyDictionary<string, Expr> env, BranchSiteKind kind = BranchSiteKind.Condition)
    {
        if (kind != BranchSiteKind.Check && condition is not BinaryExpr { Operator: "&&" or "||" }) return Encode(condition, env);
        var leaves = GuardLeaves.Of(condition);
        try
        {
            for (var i = 0; i < leaves.Count; i++)
                _guardLeaves[leaves[i]] = OutcomeKey.At(condition.Location, kind, 2 * i);
            return Encode(condition, env);
        }
        finally
        {
            foreach (var leaf in leaves) _guardLeaves.Remove(leaf);
        }
    }

    private Expr EncodeIfExpr(IfExpr ife, IReadOnlyDictionary<string, Expr> env)
    {
        var cond = EncodeCondition(ife.Condition, env);
        if (cond is not BoolExpr bcond)
        {
            throw new EncoderUnknownException("if expression condition is not Boolean");
        }

        var conditionLine = new[] { ife.Condition.Location.Line };
        PushPathGuard(bcond, conditionLine);
        Expr thenE;
        try
        {
            OutcomeEntered?.Invoke(OutcomeKey.At(ife.Location, BranchSiteKind.If, 1), null, []);
            thenE = Encode(ife.ThenBranch, env);
        }
        finally { PopPathGuard(); }

        PushPathGuard((BoolExpr)_ctx.MkNot(bcond), conditionLine);
        Expr elseE;
        try
        {
            OutcomeEntered?.Invoke(OutcomeKey.At(ife.Location, BranchSiteKind.If, 0), null, []);
            elseE = Encode(ife.ElseBranch, env);
        }
        finally { PopPathGuard(); }

        return Ite(bcond, thenE, elseE);
    }

    public Expr Ite(
        BoolExpr cond, Expr thenBranch, Expr elseBranch, string yields = "an `if` yields")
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

    private Expr EncodeQualifiedProjection(
        QualifiedIdentifierExpr qualified, IReadOnlyDictionary<string, Expr> env, int? partCount = null)
    {
        var count = partCount ?? qualified.Parts.Count;
        if (!env.TryGetValue(qualified.Parts[0], out var current)
            || (count == qualified.Parts.Count && ReadsVariant?.Invoke(qualified) == true))
        {
            if (count == qualified.Parts.Count && VariantValueNamed(qualified, env) is var (union, variant)
                && TryEncodeVariantValue(union, variant) is { } variantValue) return variantValue;
            throw new EncoderUnknownException(
                $"qualified name `{string.Join(".", qualified.Parts.Take(count))}` is not a bound value projection");
        }
        for (int i = 1; i < count; i++)
        {
            if (ReadsAliasValue?.Invoke(qualified, i) == true)
                continue;
            current = EncodeProjection(current, qualified.Parts[i]);
        }
        return current;
    }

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
            ["Last"] =
                "`Last` returns an `Option` from a `List`, and the encoder has no term that "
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
            _memberChecks is null ? Array.Empty<CheckClause>() : _memberChecks(receiverBase, memberName));
        if (nonNegative) RecordHostSizeDomain(projected, receiverBase, memberName);
        // A field that holds a record holds a valid one (#751).
        AssumeRecordChecks(projected, MemberRecordOf?.Invoke(receiverBase, memberName));
        return projected;
    }

    private Expr RecordProjectionDomain(
        Expr app,
        string describedMember,
        string? baseTypeName,
        IntWidth width,
        bool nonNegative,
        IReadOnlyList<CheckClause> aliasChecks)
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
                        if (Encode(check.Condition, valueEnv) is not BoolExpr axiom)
                        {
                            throw new EncoderUnknownException(
                                $"`check` on the type of `{describedMember}` did not encode as Boolean");
                        }
                        _domainAxioms.Add(axiom);
                    }
                    for (int i = checkMark; i < _overflowObligations.Count; i++)
                    {
                        _domainAxioms.Add(InRange(_overflowObligations[i]));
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

    private static bool IsLiteralOne(AstNode node)
    {
        if (node is not LiteralExpr lit) return false;
        if (lit.Kind is not (LiteralKind.Integer or LiteralKind.Decimal)) return false;
        var raw = lit.RawValue;
        if (raw is "1" or "1.0") return true;
        if (raw.Length >= 2 && raw[0] == '1' && raw[1] == '.')
        {
            for (int i = 2; i < raw.Length; i++)
            {
                if (raw[i] != '0') return false;
            }
            return true;
        }
        return false;
    }

    // ---- match (#897) -------------------------------------------------------

    private readonly Dictionary<(uint Sort, string Union, string Variant), FuncDecl> _recognisers = new();
    private readonly Dictionary<(uint Sort, string Union, string Variant, string Field), FuncDecl> _payloadAccessors = new();

    private const string UnmatchedPrefix = "__match_unmatched_";

    private int _unmatchedSerial;

    private Expr EncodeMatch(MatchExpr match, IReadOnlyDictionary<string, Expr> env)
    {
        RefuseHandlingForm(match);
        var subject = Encode(match.Subject, env);

        var liveArms = LiveArms(match);
        var union = UnionNamedByArms(liveArms);
        IReadOnlyList<EffectiveVariant>? variants = null;
        if (union is not null)
        {
            if (_variants?.VariantsOf(union) is not { } resolved)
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
        if (!(Hir?.Owning(match).ClosedByUnguardedArms(match, variantNames)
                ?? MatchArmSubsumption.ClosedByUnguardedArms(match, variantNames, subjectIsBoolean: false)))
        {
            throw new EncoderUnknownException(
                "match arms do not close the subject's domain, so the value of an unmatched "
                + "subject is not encoded by the SMT expression encoder");
        }

        var conditions = new List<BoolExpr>(match.Arms.Count);
        var bodies = new List<Expr>(match.Arms.Count);
        var unmatchedSoFar = new List<BoolExpr>(match.Arms.Count);
        var conditionLines = new List<int>(match.Arms.Count);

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
                    _guardLeaves[leaves[leaf]] = OutcomeKey.At(arm.Guard!.Location, BranchSiteKind.Guard, 2 * leaf);
                if (arm.Guard is not null)
                    guard = EncodeBool(arm.Guard, armEnv);
            }
            finally
            {
                foreach (var leaf in leaves)
                    _guardLeaves.Remove(leaf);
                PopPathGuard();
            }
            var condition = guard is null ? pattern : (BoolExpr)_ctx.MkAnd(pattern, guard);
            PushPathGuard(
                guard is null ? reached : (BoolExpr)_ctx.MkAnd(reached, guard),
                arm.Guard is null ? reachedLines : [.. reachedLines, arm.Guard.Location.Line]);
            Expr body;
            try
            {
                OutcomeEntered?.Invoke(OutcomeKey.At(match.Location, BranchSiteKind.Match, armIndex), null, []);
                body = Encode(ArmValue(arm), armEnv);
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

        var unmatched = _ctx.MkConst(
            $"{UnmatchedPrefix}{_unmatchedSerial++}", bodies[^1].Sort);
        _computed.Add(unmatched);

        var result = unmatched;
        for (var i = bodies.Count - 1; i >= 0; i--)
        {
            result = Ite(conditions[i], bodies[i], result, "a `match` arm yields");
        }
        return result;
    }

    internal BoolExpr ArmCoverage(
        MatchExpr match,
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
        Expr subject, string union, EffectiveVariant variant)
    {
        ArgumentNullException.ThrowIfNull(variant);
        var readings = new List<(string? Field, Expr Value)>();
        if (variant.Holds is null)
        {
            foreach (var field in variant.PayloadFields)
                AddReading(readings, field, () => BindPayloadField(subject, union, variant.Name, field));
            return readings;
        }
        if (_variants?.TypeCaseBaseType(union, variant.Name) is not { } caseBase)
            return readings;
        var held = CaseValue(subject, union, variant.Name, caseBase);
        if (_equality?.DeclaredFieldsOf(caseBase) is { Count: > 0 } fields)
        {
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

    private static AstNode ArmValue(MatchArm arm) => arm.Body switch
    {
        ExprStatement statement => statement.Expression,
        Block => throw new EncoderUnknownException(
            "match arm body form `Block` is not encoded by the SMT expression encoder"),
        var other => other,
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

    internal void RefuseHandlingForm(MatchExpr match)
    {
        if (Hir?.Owning(match).HandlingOf(match) is { } handling)
            throw new EncoderUnknownException(HandlingFormRefusal(handling));
    }

    private IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(MatchExpr match) =>
        Hir?.Owning(match).LiveArms(match) ?? MatchArmSubsumption.LiveArms(match);

    private static string HandlingFormRefusal(RejectionHandling handling) =>
        $"match over `{handling.Errors.Name}` kinds and a success value of type `{handling.Success.Name}` "
        + "(a match over a rejecting call) is not encoded by the SMT expression encoder: the "
        + "subject is the call's outcome, which this tier has no sort for";

    private string? UnionNamedByArms(IReadOnlyList<(MatchArm Arm, int Index)> arms)
    {
        string? union = null;
        foreach (var (arm, _) in arms)
        {
            // A case that binds names its union as the bare case does (#1241, D16).
            var head = arm.Pattern is BindingPattern binding ? binding.Case : arm.Pattern;
            if (!TryReadVariantPattern(head, out var owner, out _, out _)) continue;
            if (union is null) { union = owner; continue; }
            if (!string.Equals(union, owner, StringComparison.Ordinal))
            {
                throw new EncoderUnknownException(
                    $"match arms name two unions (`{union}` and `{owner}`), so the subject's "
                    + "domain is not encoded by the SMT expression encoder");
            }
        }
        return union;
    }

    /// <summary>The union and case <paramref name="pattern"/> tests, with its payload patterns as written. A case the
    /// engine builds is spelled <c>Union.Variants.Case</c>; a written case is read from the typed IR, and only when it
    /// names a case of the union of the value it meets.</summary>
    private bool TryReadVariantPattern(
        AstNode pattern, out string union, out string variant, out IReadOnlyList<AstNode> payload)
    {
        if (TryReadBuiltVariantPattern(pattern, out union, out variant, out payload))
            return true;
        if (Hir?.Owning(pattern) is not { } hir
            || WrittenCases.OfPattern(pattern, hir, name => _variants?.VariantsOf(name)) is not var (owner, name))
            return false;
        union = owner;
        variant = name;
        payload = pattern switch
        {
            CallExpr call => call.Arguments,
            ConstructExpr construct => construct.Assignments,
            _ => Array.Empty<AstNode>(),
        };
        return true;
    }

    private static bool TryReadBuiltVariantPattern(
        AstNode pattern, out string union, out string variant, out IReadOnlyList<AstNode> payload)
    {
        union = string.Empty;
        variant = string.Empty;
        payload = Array.Empty<AstNode>();

        var (path, arguments) = pattern switch
        {
            QualifiedIdentifierExpr q => (q.Parts, (IReadOnlyList<AstNode>)Array.Empty<AstNode>()),
            CallExpr { Target: QualifiedIdentifierExpr q } call => (q.Parts, call.Arguments),
            ConstructExpr construct => (
                (IReadOnlyList<string>)construct.Type.Name.Split('.'),
                (IReadOnlyList<AstNode>)construct.Assignments),
            _ => (null, Array.Empty<AstNode>()),
        };

        if (path is not { Count: >= 3 }) return false;
        if (!string.Equals(path[^2], "Variants", StringComparison.Ordinal)) return false;

        union = path[^3];
        variant = path[^1];
        payload = arguments;
        return true;
    }

    internal BoolExpr SubjectMatches(AstNode pattern, Expr subject) =>
        PatternPredicate(pattern, subject, new Dictionary<string, Expr>(StringComparer.Ordinal));

    internal BoolExpr PatternPredicate(
        AstNode pattern, Expr subject, Dictionary<string, Expr> bindings)
    {
        if (PatternSyntax.IsWildcard(pattern)) return _ctx.MkTrue();

        if (pattern is BindingPattern binding)
        {
            var matched = PatternPredicate(binding.Case, subject, bindings);
            bindings[binding.Name.Name] =
                TryReadVariantPattern(binding.Case, out var caseOwner, out var caseName, out _)
                    ? WholeCaseBinding(subject, caseOwner, caseName)
                    : subject;
            return matched;
        }

        if (ComparisonPatterns.IsLeadingOperatorPattern(pattern))
        {
            var comparison = (BinaryExpr)pattern;
            var threshold = Encode(comparison.Right, bindings, BaseTypeOf(subject));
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

        if (pattern is LiteralExpr literal)
        {
            return Equate(subject, EncodeLiteral(literal, BaseTypeOf(subject)), BaseTypeOf(subject));
        }

        if (TryReadVariantPattern(pattern, out var owner, out var variant, out var payload))
        {
            var recogniser = (BoolExpr)_ctx.MkApp(RecogniserFor(subject, owner, variant), subject);
            BindPayload(subject, owner, variant, payload, bindings);
            return recogniser;
        }

        if (Hir?.Owning(pattern).Pattern(pattern) is BoundRecordPattern { Scalar: not null })
        {
            var fields = new List<BoolExpr>();
            foreach (var field in ((ConstructExpr)pattern).Assignments)
            {
                if (PatternSyntax.IsWildcard(field.Value)) continue;
                var member = EncodeProjection(subject, field.Path[^1]);
                if (field.Value is IdentifierExpr binder && PatternSyntax.IsBinder(binder))
                    bindings[binder.Name] = member;
                else
                    fields.Add(PatternPredicate(field.Value, member, bindings));
            }
            return fields.Count == 0 ? _ctx.MkTrue() : _ctx.MkAnd(fields);
        }

        throw new EncoderUnknownException(
            $"match arm pattern `{pattern.GetType().Name}` is not encoded by the SMT expression encoder");
    }

    internal void BindCase(
        Expr subject, string union, string? caseName, string? whole,
        IReadOnlyList<AstNode> payload, Dictionary<string, Expr> bindings)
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
            var (field, slot) = payload[i] switch
            {
                FieldAssignment { Path.Count: 1 } named => (named.Path[0], named.Value),
                _ when fields is not null && i < fields.Count => (fields[i], payload[i]),
                _ => (null, payload[i]),
            };
            if (field is not null && slot is IdentifierExpr binder && !PatternSyntax.IsWildcard(binder))
                bindings[binder.Name] = BindPayloadField(subject, union, caseName, field);
        }
    }

    private Expr WholeCaseBinding(Expr subject, string union, string caseName) =>
        _variants?.TypeCaseBaseType(union, caseName) is { } caseBase
            ? CaseValue(subject, union, caseName, caseBase)
            : subject;

    private void BindPayload(
        Expr subject,
        string union,
        string variant,
        IReadOnlyList<AstNode> payload,
        Dictionary<string, Expr> bindings)
    {
        if (payload.Count == 0) return;

        if (_variants?.TypeCaseBaseType(union, variant) is { } caseBase)
        {
            var held = CaseValue(subject, union, variant, caseBase);
            foreach (var item in payload)
            {
                if (item is not FieldAssignment { Path.Count: 1 } named)
                {
                    throw new EncoderUnknownException(
                        $"match arm destructures the type case `{union}.{variant}` positionally, so the "
                        + "binding names no field and is not encoded by the SMT expression encoder");
                }
                if (PatternSyntax.IsWildcard(named.Value)) continue;
                if (named.Value is not IdentifierExpr fieldBinder)
                {
                    throw new EncoderUnknownException(
                        $"match arm payload pattern `{named.Value.GetType().Name}` is not encoded by the "
                        + "SMT expression encoder");
                }
                bindings[fieldBinder.Name] = EncodeProjection(held, named.Path[0]);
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
            var (fieldName, slot) = payload[i] switch
            {
                FieldAssignment { Path.Count: 1 } named => (named.Path[0], named.Value),
                _ when i < fields.Count => (fields[i], payload[i]),
                _ => throw new EncoderUnknownException(
                    $"match arm destructures `{union}.{variant}` past its payload, so the binding "
                    + "names no field and is not encoded by the SMT expression encoder"),
            };

            if (PatternSyntax.IsWildcard(slot)) continue;
            if (slot is not IdentifierExpr binder)
            {
                throw new EncoderUnknownException(
                    $"match arm payload pattern `{slot.GetType().Name}` is not encoded by the "
                    + "SMT expression encoder");
            }

            bindings[binder.Name] = BindPayloadField(subject, union, variant, fieldName);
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
            _variants.PayloadAliasChecks(union, variant, field)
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
                ? Array.Empty<CheckClause>()
                : _variants.TypeCaseAliasChecks(union, caseName)
                    ?? throw new EncoderUnknownException(
                        $"the alias checks of the case `{union}.{caseName}` do not read in this module"));
    }

    private FuncDecl CaseValueFor(Sort unionSort, string union, string caseName, Sort caseSort)
    {
        var key = (unionSort.Id, union, caseName, "\u0000case");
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

    private Expr EncodePayloadCase(PayloadCaseConstruction.Built built, IReadOnlyDictionary<string, Expr> env)
    {
        var (union, variant, arguments) = (built.Union, built.Case.Name, built.Values);
        var fields = built.Case.PayloadFields;
        var values = new Expr[fields.Count];
        var sorts = new Sort[fields.Count];
        var bases = new string[fields.Count];
        for (var i = 0; i < fields.Count; i++)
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

    private BoolExpr? TryEncodeVariantTest(BinaryExpr b, IReadOnlyDictionary<string, Expr> env)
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
        AstNode value, IReadOnlyDictionary<string, Expr> env, string baseType, string field)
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
        ConstructExpr record, IReadOnlyList<string> fields, IReadOnlyDictionary<string, Expr> env)
    {
        var typeName = record.Type.Name;
        if (record.Assignments.Any(a => a.Path.Count != 1 || a.IsMapEntry)
            || record.Assignments.Select(a => a.Path[0]).Distinct(StringComparer.Ordinal).Count() != record.Assignments.Count
            || !fields.All(f => record.Assignments.Any(a => a.Path[0] == f)))
        {
            throw new EncoderRefusalException(
                $"a record literal of `{typeName}` that does not name each declared field once is not encoded "
                + "by the SMT expression encoder",
                VerificationFailureReason.RefusedOperator);
        }

        var result = _ctx.MkConst($"{RecordPrefix}{_recordSerial++}", SmtTypeMapping.SortFor(_ctx, typeName));
        SeedBaseType(result, typeName);
        _computed.Add(result);
        foreach (var assignment in record.Assignments)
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

    private Expr EncodeWith(WithExpr with, IReadOnlyDictionary<string, Expr> env)
    {
        var baseTerm = Encode(with.Base, env);
        var typeName = BaseTypeOf(baseTerm)
            ?? (IsOpaque(baseTerm.Sort) ? SmtTypeMapping.TypeNameForOpaqueSort(baseTerm.Sort) : null);
        if (typeName is null || _equality?.DeclaredFieldsOf(typeName) is not { Count: > 0 } fields)
        {
            throw new EncoderUnknownException(
                "expression form `WithExpr` is not encoded over a value that is not a shape or entity this module can see");
        }

        var updates = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        foreach (var assignment in with.Assignments)
        {
            if (assignment is not FieldAssignment { Path.Count: 1 } field)
            {
                throw new EncoderUnknownException(
                    "expression form `WithExpr` is not encoded with a nested or indexed field path");
            }
            updates[field.Path[0]] = field.Value;
        }

        var result = _ctx.MkConst($"{WithPrefix}{_withSerial++}", baseTerm.Sort);
        SeedBaseType(result, typeName);
        _computed.Add(result);
        foreach (var name in fields)
        {
            var read = EncodeProjection(result, name);
            var value = updates.TryGetValue(name, out var update)
                ? Encode(update, env, _equality.FieldBaseType(typeName, name))
                : EncodeProjection(baseTerm, name);
            if (read is RealExpr && value is IntExpr whole) value = _ctx.MkInt2Real(whole);
            if (read.Sort != value.Sort)
            {
                throw MismatchedSorts("a `with` update sets", read, value,
                    VerificationFailureReason.RefusedOperator);
            }
            _domainAxioms.Add(_ctx.MkEq(read, value));
            if (update is not null && value is ArithExpr computed && FieldRange(computed, BaseTypeOf(read)) is { } range)
                _overflowObligations.Add(new OverflowObligation(computed, range, CurrentPathGuard()));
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
    private (string Union, string Variant)? VariantValueNamed(AstNode node, IReadOnlyDictionary<string, Expr> env)
    {
        if (Hir?.Owning(node) is { } hir && WrittenCases.OfValue(node, hir) is { } named)
            return named;
        if (node is QualifiedIdentifierExpr { Parts: [.., var builtUnion, "Variants", var builtCase] })
            return (builtUnion, builtCase);
        return node is QualifiedIdentifierExpr { Parts.Count: >= 2 } q && !env.ContainsKey(q.Parts[0])
            ? (q.Parts[^2], q.Parts[^1])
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
        Expr left, Expr right, string union, string? path, HashSet<string>? visiting, ref int budget)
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
            throw new EncoderRefusalException(
                $"equality at `{path}` is refused: type `{union}` transitively contains itself, and "
                + "the encoder's single-uninterpreted-sort model cannot unfold a recursive envelope",
                VerificationFailureReason.EqualityInexpressible);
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
                        caseBase));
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
                        fieldBase));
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
