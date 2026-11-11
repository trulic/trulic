using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Coverage;

namespace Trulic.Verification.Smt;

/// <summary>
/// Shared Trulic-AST → Z3 expression encoder (ADR-0003 §Encoder
/// substrate). Owns the operator / projection / `/ 1` short-circuit
/// logic that every Z3-discharging caller in the verification cluster
/// needs.
///
/// <para>Used directly by the module-VC claim-family generators (which
/// feed raw expressions and a pre-built environment), and via
/// composition by <see cref="SmtEncoder"/> for proof discharge — the
/// proof encoder supplies the small extra surface (call inlining,
/// <c>ReturnStatement</c> unwrapping) through the
/// <see cref="_fallback"/> hook so the operator and projection
/// encoding stays in one place. Failure mode is uniform: any
/// unsupported node form raises <see cref="EncoderUnknownException"/>,
/// which the caller maps to the four-state outcome.</para>
/// </summary>
internal sealed class SmtExprEncoder
{
    /// <summary>
    /// The seeded encoder fault (#1049): while a scope from
    /// <see cref="SeedMultiplyFault"/> is open, <c>*</c> encodes as
    /// <c>+</c>. The cross-check tests prove that the run catches it.
    /// </summary>
    private static readonly System.Threading.AsyncLocal<bool> SeededMultiplyFault = new();

    internal static IDisposable SeedMultiplyFault()
    {
        SeededMultiplyFault.Value = true;
        return new SeededFaultScope();
    }

    private sealed class SeededFaultScope : IDisposable
    {
        public void Dispose() => SeededMultiplyFault.Value = false;
    }

    private readonly Context _ctx;
    private readonly Dictionary<(Sort Sort, string DeclaringType, string Member), FuncDecl> _projections = new();
    // Each field read off an input, in the order the encoding made it, so a
    // counter-example can show the input by the fields it reads (#1241).
    private readonly List<(uint Receiver, string ReceiverType, string Member, Expr Read)> _inputFieldReads = new();
    private readonly Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? _fallback;

    // Universally-true facts about projections encoded as uninterpreted
    // functions — specifically `Length >= 0` (and collection-size
    // non-negativity) for a built-in `.Length` / `.count` / `.size` projection
    // that fell back to the name heuristic (#500). Without them the solver
    // treats `Content.Length` as a free integer and can satisfy `== -1`,
    // reporting an uninhabited type as inhabited. Callers assert these
    // alongside the formula they build. De-duplicated by kind and term so a
    // projection encoded twice contributes one axiom.
    private readonly List<BoolExpr> _domainAxioms = new();
    // Keyed on the AXIOM KIND plus the term. An `Expr` compares as Z3's
    // hash-consed term, and a key holds its term: Z3 gives a freed term's id
    // to the next term it makes, so a bare id can name another term
    // (EncoderTermKeyTests). Every map below keyed by a term holds it the
    // same way.
    private readonly HashSet<(string Kind, Expr Term)> _domainAxiomSeen = new();

    /// <summary>Domain axioms accumulated while encoding (#500). Empty until a
    /// non-negative built-in projection is encoded.</summary>
    public IReadOnlyList<BoolExpr> DomainAxioms => _domainAxioms;

    private readonly List<ArithExpr> _decimalInputs = new();
    private readonly HashSet<Expr> _decimalInputSeen = new();

    /// <summary>
    /// Every term encoded so far that holds a <c>Decimal</c> input: a
    /// parameter or binding (<see cref="NoteDecimalInput"/>) and each
    /// <c>Decimal</c> field projected from one. The encoding reads a
    /// <c>Decimal</c> as a real, and a real model can hold a value no
    /// <c>Decimal</c> can (5e-29), so a reachability answer reads its model
    /// of these back (#1276, Copilot r4439292420).
    /// </summary>
    public IReadOnlyList<ArithExpr> DecimalInputs => _decimalInputs;

    /// <summary>Record <paramref name="term"/> as a <c>Decimal</c> input (<see cref="DecimalInputs"/>).</summary>
    public void NoteDecimalInput(ArithExpr term)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (_decimalInputSeen.Add(term))
            _decimalInputs.Add(term);
    }

    /// <summary>The domain axioms <see cref="AssumeRecordChecks"/> states, each
    /// with the record whose check it is, so the reachability domain can name
    /// the record a dead outcome's reason rests on (#1276).</summary>
    public IReadOnlyList<(BoolExpr Term, string Record)> RecordAxioms => _recordAxioms;

    private readonly List<(BoolExpr Term, string Record)> _recordAxioms = new();

    /// <summary>
    /// Record an inlined callee's <c>check</c> as a fact about every value the
    /// call produces (#499).
    /// </summary>
    /// <remarks>
    /// The module-VC tier has no claim antecedent to fold a precondition into,
    /// so it rides the domain-axiom seam its discharges already drain. De-duped
    /// on the encoded fact, because one call term encoded twice states the same
    /// thing twice. The proof tier keeps its own assumption list, which carries
    /// the unsat-core evidence and the defect-freedom floors only a proof has.
    /// </remarks>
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

    // The domain axioms that hold only where the code that recorded them ran
    // (a callee's check, a divisor that did not throw). Every
    // other axiom is true of the values it names everywhere.
    private readonly HashSet<Expr> _guardedFacts = new();

    /// <summary>Whether a domain axiom holds only on the path that recorded
    /// it, so a reader that walked that code without its path condition must
    /// not assume it (the landing proof gate).</summary>
    internal bool IsGuardedFact(BoolExpr fact) => _guardedFacts.Contains(fact);

    /// <summary>Called with every fact that holds only where the code that
    /// states it ran, each time it is stated, before the axiom list drops a
    /// repeat. The landing proof gate (#751) reads which code stated which
    /// fact, so a fact stated where a landing runs is used only where that
    /// code is known to have run.</summary>
    internal Action<BoolExpr>? PathFactRecorded { get; set; }

    // ---------------------------------------------------------------------
    // Host rounding (R2.11, #751)
    // ---------------------------------------------------------------------

    /// <summary>
    /// One value the host rounds: the exact result Z3 reads and the rounded
    /// one the program holds. <see cref="Places"/> is null for the host's own
    /// rounding of a <c>Decimal</c> result past 28 places or 96 bits, and the
    /// decimal places of a <c>rounded … to N</c>.
    /// </summary>
    public readonly record struct Rounding(ArithExpr Exact, ArithExpr Rounded, int? Places, string? Mode);

    private readonly List<Rounding> _roundings = new();
    private readonly Dictionary<Expr, Rounding> _roundingByApp = new();
    private readonly Dictionary<string, FuncDecl> _roundingFunctions = new(StringComparer.Ordinal);

    /// <summary>Every rounded value encoded so far, in encoding order.</summary>
    public IReadOnlyList<Rounding> Roundings => _roundings;

    // The domain axioms that state only what the host's rounding of a value
    // is (its range, its distance from the exact value, its monotone facts).
    // The host's rounding satisfies each of them for every exact value, so a
    // question that reads no rounded value is unchanged without them.
    private readonly HashSet<Expr> _roundingAxioms = new();

    /// <summary>Whether <paramref name="axiom"/> is a domain axiom that states
    /// only what a rounded value is, which the host's rounding satisfies for
    /// every exact value it rounds.</summary>
    internal bool StatesRoundingOnly(BoolExpr axiom) => _roundingAxioms.Contains(axiom);

    private void MarkRoundingAxiomsSince(int mark)
    {
        for (var i = mark; i < _domainAxioms.Count; i++)
            _roundingAxioms.Add(_domainAxioms[i]);
    }

    /// <summary>
    /// Encode an inexact <c>Decimal</c> <c>+ - *</c> as the host's rounding
    /// <c>rnd(t)</c> of its exact result <c>t</c> (R2.11) instead of refusing
    /// it. <c>rnd</c> is uninterpreted: Z3 knows it keeps a value the host holds
    /// exactly, keeps the sign, and is monotone against each constant a
    /// comparison names. A law that survives rounding (<c>a + b == b + a</c>)
    /// then proves; a model that leans on a value the host would round is
    /// refused by the caller (<see cref="RoundingRefinement"/>).
    /// </summary>
    public bool RoundsInexactArithmetic { get; init; }

    /// <summary>
    /// Encode <c>/</c> and <c>rounded … to N</c> as rounded values (the
    /// landing proof gate only). A zero divisor throws before the quotient is
    /// read, so the quotient's path carries a nonzero divisor. The proof tier
    /// keeps its #268 refusal, because a claim must answer for the inputs on
    /// which the division throws.
    /// </summary>
    public bool ReadsRoundedDivision { get; init; }

    private ArithExpr Round(ArithExpr exact, int? places = null, string? mode = null)
    {
        var name = places is null ? RoundingPrefix : $"{RoundingPrefix}{mode}!{places}";
        if (!_roundingFunctions.TryGetValue(name, out var function))
        {
            function = _ctx.MkFuncDecl(name, _ctx.RealSort, _ctx.RealSort);
            _roundingFunctions[name] = function;
        }
        var real = exact is IntExpr whole ? _ctx.MkInt2Real(whole) : exact;
        // A constant result the rounding keeps is its own rounding.
        if (real.Simplify() is ArithExpr { IsNumeral: true } folded
            && RoundingRefinement.Keeps(folded.ToString(), places))
            return folded;
        var app = (ArithExpr)_ctx.MkApp(function, real);
        if (_roundingByApp.ContainsKey(app))
            return app;
        var rounding = new Rounding(real, app, places, mode);
        _roundings.Add(rounding);
        _roundingByApp[app] = rounding;
        var axiomMark = _domainAxioms.Count;
        SeedBaseType(app, "Decimal");
        // Every host rounding is monotone and keeps zero, so it keeps the
        // sign; and it keeps each constant the exact result is built from.
        RecordMonotone(rounding, _ctx.MkReal(0));
        // The rounding stays near the exact value: the host keeps a result
        // that fits the Decimal range to at least whole units, so it moves it
        // by less than one unit; `rounded … to N` moves it by less than one
        // step of 10^-N. (An exact value past the range throws, and its
        // overflow is a defect the caller reads from `t` itself.)
        var step = places is null ? _ctx.MkReal(1) : _ctx.MkReal("1/" + System.Numerics.BigInteger.Pow(10, places.Value).ToString(System.Globalization.CultureInfo.InvariantCulture));
        _domainAxioms.Add(_ctx.MkLe(_ctx.MkSub(app, real), step));
        _domainAxioms.Add(_ctx.MkLe(_ctx.MkSub(real, app), step));
        if (places is null)
        {
            // The host's own rounding is also relative: |rnd(t) − t| ≤
            // max(|t|·10^-28, 10^-28). A result rounded at scale 28 moves by
            // at most half of 10^-28; one rounded to fit the 96-bit mantissa
            // keeps a mantissa of at least about 7.9·10^27, so it moves by at
            // most about 6.3·10^-29·|t|. HostRoundingBoundTests checks the
            // bound against the host.
            var ulp = _ctx.MkReal("1/" + System.Numerics.BigInteger.Pow(10, 28).ToString(System.Globalization.CultureInfo.InvariantCulture));
            // Three cases, so each is linear: t ≥ 1, t ≤ −1, and between.
            BoolExpr Within(ArithExpr near) =>
                _ctx.MkAnd(_ctx.MkLe(_ctx.MkSub(app, real), near), _ctx.MkLe(_ctx.MkSub(real, app), near));
            var one = _ctx.MkReal(1);
            var minusOne = _ctx.MkReal(-1);
            _domainAxioms.Add(_ctx.MkImplies(_ctx.MkGe(real, one), Within((ArithExpr)_ctx.MkMul(real, ulp))));
            _domainAxioms.Add(_ctx.MkImplies(_ctx.MkLe(real, minusOne), Within((ArithExpr)_ctx.MkMul(_ctx.MkUnaryMinus(real), ulp))));
            _domainAxioms.Add(_ctx.MkImplies(
                _ctx.MkAnd(_ctx.MkGt(real, minusOne), _ctx.MkLt(real, one)), Within(ulp)));
        }
        foreach (var operand in OperandsUnder(real))
            if (Kept(operand, places))
                RecordMonotone(rounding, operand);
        MarkRoundingAxiomsSince(axiomMark);
        return app;
    }

    /// <summary>The constants and values the exact result is built from:
    /// <c>a + b ≥ a</c> gives <c>rnd(a + b) ≥ a</c> for a value <c>a</c> the
    /// host holds.</summary>
    private static IEnumerable<ArithExpr> OperandsUnder(Expr term)
    {
        if (term.IsAdd || term.IsSub || term.IsMul || term.IsUMinus || term.IsDiv)
        {
            foreach (var arg in term.Args)
                foreach (var operand in OperandsUnder(arg))
                    yield return operand;
            yield break;
        }
        if (term is ArithExpr operandTerm)
            yield return operandTerm;
    }

    /// <summary>The monotone facts against a value <paramref name="bound"/>
    /// the rounding keeps: <c>t ≥ s ⇒ r ≥ s</c> and <c>t ≤ s ⇒ r ≤ s</c>.</summary>
    private void RecordMonotone(Rounding rounding, ArithExpr bound)
    {
        var real = bound is IntExpr whole ? _ctx.MkInt2Real(whole) : bound;
        if (!_domainAxiomSeen.Add(("monotone", _ctx.MkEq(rounding.Rounded, real))))
            return;
        var mark = _domainAxioms.Count;
        _domainAxioms.Add(_ctx.MkImplies(_ctx.MkGe(rounding.Exact, real), _ctx.MkGe(rounding.Rounded, real)));
        _domainAxioms.Add(_ctx.MkImplies(_ctx.MkLe(rounding.Exact, real), _ctx.MkLe(rounding.Rounded, real)));
        MarkRoundingAxiomsSince(mark);
    }

    /// <summary>Whether <paramref name="value"/> is one the rounding keeps:
    /// a constant it holds, or, for the host's own rounding, any value the
    /// program holds (an input, a field, a call's result, another rounded
    /// value, a whole number). A model that gives such a value one the host
    /// cannot hold is excluded by <see cref="RoundingRefinement"/>, so the
    /// fact never holds of a value no run computes.</summary>
    private static bool Kept(Expr value, int? places)
    {
        if (value is not ArithExpr)
            return false;
        if (value.IsNumeral)
            return RoundingRefinement.Keeps(value.ToString(), places);
        return places is null
            && (value.IsIntToReal
                || value is IntExpr
                || (value.IsApp && value.FuncDecl.DeclKind == Z3_decl_kind.Z3_OP_UNINTERPRETED));
    }

    /// <summary>
    /// The facts a comparison of a rounded value with a value the rounding
    /// keeps gives: the rounding is monotone, and keeps such a value, so
    /// <c>t ≥ s ⇒ rnd(t) ≥ s</c> and <c>t ≤ s ⇒ rnd(t) ≤ s</c>.
    /// </summary>
    internal void RecordMonotoneFacts(Expr left, Expr right)
    {
        Record(left, right);
        Record(right, left);

        void Record(Expr rounded, Expr other)
        {
            if (_roundingByApp.TryGetValue(rounded, out var rounding)
                && other is ArithExpr bound
                && Kept(other, rounding.Places))
                RecordMonotone(rounding, bound);
        }
    }

    private ArithExpr Divide(Expr left, Expr right)
    {
        var numerator = ToArith(left);
        var divisor = ToArith(right);
        var realNumerator = numerator is IntExpr wn ? _ctx.MkInt2Real(wn) : numerator;
        var realDivisor = divisor is IntExpr wd ? _ctx.MkInt2Real(wd) : divisor;
        var nonzero = _ctx.MkNot(_ctx.MkEq(realDivisor, _ctx.MkReal(0)));
        var guard = CurrentPathGuard();
        var fact = guard is null ? nonzero : _ctx.MkImplies(guard, nonzero);
        PathFactRecorded?.Invoke(fact);
        if (_domainAxiomSeen.Add(("divisor", fact)))
        {
            _domainAxioms.Add(fact);
            _guardedFacts.Add(fact);
        }
        return Round((ArithExpr)_ctx.MkDiv(realNumerator, realDivisor));
    }

    private ArithExpr EncodeRounded(RoundedExpr rounded, IReadOnlyDictionary<string, Expr> env)
    {
        if (rounded.Increment is not null)
            throw new EncoderUnknownException($"`rounded {rounded.RoundingMode} by …` is not encoded");
        var operand = ToArith(Encode(rounded.Operand, env));
        return Round(operand, rounded.DecimalPlaces, rounded.RoundingMode);
    }

    // ADR-0009 defect-freedom: every integer `+ - *` (and unary `-`) result is
    // a runtime `checked long`/`int` that THROWS on overflow, but Z3 models it
    // over unbounded ℤ. So the solver can discharge a claim that is false the
    // instant the intermediate exceeds the machine width. Each integer
    // arithmetic node records an overflow obligation here — the result term and
    // the runtime width the operands imply — which SmtEncoder discharges as a
    // side-condition (MIN ≤ term ≤ MAX). Append-only (no cross-scope dedup):
    // SmtEncoder slices this list per assertion row so each obligation is
    // discharged under exactly that row's preconditions, and de-duplicates
    // within a scope — folding duplicates here would let one row's precondition
    // excuse an identical term reached under a weaker sibling-row precondition.
    private readonly List<OverflowObligation> _overflowObligations = new();

    /// <summary>Integer width a runtime arithmetic operation is checked at.
    /// <c>Integer</c> is the only whole number and lowers to a C# <c>long</c>
    /// at every slot (ADR-0038), so a term either carries that width or none
    /// yet.</summary>
    public enum IntWidth
    {
        /// <summary>No width committed yet — an integer literal or a term whose
        /// operands were all width-neutral. A pure-literal result is checked
        /// at <see cref="Bits64"/>.</summary>
        Unset,

        /// <summary><c>Integer</c> → C# <c>long</c>.</summary>
        Bits64,
    }

    /// <summary>The closed range a runtime arithmetic result must stay inside,
    /// and the name the refusal hint prints for it (ADR-0009). The range is the
    /// integer width for an ordinary integer, and the host timeline domain for a
    /// timeline result — an <c>Instant</c> holds far less than an
    /// <c>Integer</c>, and <c>checked</c> does not catch the difference.</summary>
    /// <para>The bounds are <see cref="decimal"/> so one shape carries both
    /// sorts: every <c>Integer</c> is a <c>Decimal</c> exactly, and the
    /// <c>Decimal</c> range does not fit an <c>Integer</c>.</para>
    public readonly record struct RuntimeRange(decimal Min, decimal Max, string Name);

    /// <summary>An arithmetic result that must stay within its runtime range
    /// (ADR-0009). <see cref="Term"/> is the Z3 term; <see cref="Range"/> is the
    /// MIN/MAX bound SmtEncoder checks it against; <see cref="PathGuard"/>
    /// is the branch/path condition under which the term is actually evaluated at
    /// runtime (null = unconditional). SmtEncoder discharges the bound only where
    /// the guard holds, so an overflow in an unreachable <c>if</c> branch can't
    /// refuse a real proof.</summary>
    /// <para>A <see cref="Scale"/> obligation is the other half of the
    /// <c>Decimal</c> contract (#910): the term's exact value has at most 28
    /// decimal places, so the host holds it without rounding. It rides the same
    /// list, slices and path guards, and it is never assumed: a position that
    /// would assume it refuses instead.</para>
    public readonly record struct OverflowObligation(
        ArithExpr Term, RuntimeRange Range, BoolExpr? PathGuard, bool Scale = false);

    /// <summary>The refusal a <c>Decimal</c> result the solver cannot prove
    /// exact reports. The census reads its opening words.</summary>
    public const string InexactArithmeticRefusal =
        "`+`, `-` or `*` over Decimal is refused when its exact result can need more digits than a Decimal "
        + "holds (28 decimal places in a 96-bit mantissa), which the host rounds";

    /// <summary>Which <c>+ - *</c> nodes need a <see cref="OverflowObligation.Scale"/>
    /// obligation: those whose operands do not bound their digits to what a
    /// <c>Decimal</c> holds. Null records none.</summary>
    public Func<BinaryExpr, bool>? NeedsPrecisionProof { get; init; }

    /// <summary>Overflow obligations accumulated while encoding (ADR-0009).
    /// Empty until a <c>+ - *</c> (or unary <c>-</c>) is encoded: an integer
    /// result against its slot's WIDTH, a <c>Real</c> one against the
    /// <c>Decimal</c> VALUE bound (#910).</summary>
    public IReadOnlyList<OverflowObligation> OverflowObligations => _overflowObligations;

    /// <summary>
    /// Discard the obligations recorded since <paramref name="mark"/>.
    /// <para><see cref="SmtEncoder"/> uses it for the claim's ANTECEDENT, whose
    /// obligations it has just turned into assumptions: an input the antecedent
    /// itself cannot be evaluated on is outside the claim's domain.</para>
    /// <para>A term the body also evaluates records the obligation again,
    /// hash-consed to the SAME term — so the antecedent's assumption discharges
    /// it, which is the domain rule and not a leak. A term the antecedent does
    /// not name keeps its bound.</para>
    /// </summary>
    public void DropObligationsSince(int mark)
    {
        if (mark < 0 || mark > _overflowObligations.Count) return;
        _overflowObligations.RemoveRange(mark, _overflowObligations.Count - mark);
    }

    // Width tag per encoded Z3 term, keyed by the hash-consed term so
    // structurally identical terms share one entry. Seeded by SmtEncoder for
    // parameter / forall consts (whose Trulic type fixes the width) and by the
    // projection encoder for member fields; integer literals stay Unset.
    private readonly Dictionary<Expr, IntWidth> _intWidth = new();

    // Alias-collapsed Trulic base-type name per encoded Z3 term, keyed the same
    // way. Seeded by SmtEncoder for parameter / forall consts and by the
    // projection encoder, and set again on a temporal arithmetic result. It
    // answers what the width tag and the Z3 sort cannot: which timeline a term
    // lives on, so its overflow obligation carries the host range rather than
    // the whole Integer range (#796); and which type an `==` over it expands the
    // declared equality of, where the sort is shared (#367).
    private readonly Dictionary<Expr, string> _baseTypeName = new();

    // The conditions that reach the point being encoded (ADR-0009): an `if`
    // branch's condition, its negation on the else side, a `&&`'s left operand,
    // and a `||`'s left operand NEGATED — that operator's right side runs when
    // the left is false. An arithmetic term encoded under these is only
    // evaluated at runtime when they all hold, so its overflow obligation
    // carries their conjunction as a reachability guard, and an inlined callee's
    // `check` is assumed under the same conjunction (§6.9.2). A branch CONDITION
    // and a left operand are encoded before their guard is pushed, so neither is
    // ever guarded by itself.
    private readonly List<BoolExpr> _pathStack = new();

    // Parallel to _pathStack: the source lines each guard was written on, so a
    // reader of an unsat core can name the conditions it used.
    private readonly List<IReadOnlyList<int>> _pathLines = new();

    /// <summary>Push the condition that reaches the code encoded until the
    /// matching <see cref="PopPathGuard"/>. Pushed here for a short-circuit
    /// operand, and by SmtEncoder when it lowers an if-statement to a
    /// value.</summary>
    public void PushPathGuard(BoolExpr guard) => PushPathGuard(guard, []);

    /// <summary><see cref="PushPathGuard(BoolExpr)"/>, naming the source lines
    /// the guard states.</summary>
    internal void PushPathGuard(BoolExpr guard, IReadOnlyList<int> lines)
    {
        ArgumentNullException.ThrowIfNull(guard);
        _pathStack.Add(guard);
        _pathLines.Add(lines);
    }

    /// <summary>Pop the most recently pushed branch guard.</summary>
    public void PopPathGuard()
    {
        if (_pathStack.Count > 0)
        {
            _pathStack.RemoveAt(_pathStack.Count - 1);
            _pathLines.RemoveAt(_pathLines.Count - 1);
        }
    }

    /// <summary>The guards pushed now, outermost first, each with the lines it
    /// states.</summary>
    internal IReadOnlyList<(BoolExpr Term, IReadOnlyList<int> Lines)> PathTerms() =>
        _pathStack.Select((term, i) => (term, _pathLines[i])).ToList();

    /// <summary>
    /// Called as the encoder enters each decision outcome it encodes (an
    /// <c>if</c> side, a match arm, a guard leaf's false or true side), with
    /// the outcome, an extra condition the outcome adds beyond the pushed path
    /// guards (a guard leaf's value, or its negation), and the lines that
    /// condition states. The path guards that reach it are
    /// <see cref="PathTerms"/> at the time of the call. Null when no caller
    /// reads outcome reachability.
    /// </summary>
    internal Action<OutcomeKey, BoolExpr?, IReadOnlyList<int>>? OutcomeEntered { get; set; }

    // The leaves of the match guard being encoded, by reference, with the key
    // of the leaf's false outcome (its true outcome is the next id).
    private readonly Dictionary<AstNode, OutcomeKey> _guardLeaves = new(ReferenceEqualityComparer.Instance);

    /// <summary>The conjunction of the branch conditions that reach the point
    /// being encoded, or null at the top level. An inlined callee's <c>check</c>
    /// is a fact only where the call is reached, so <c>SmtEncoder</c> assumes it
    /// under this guard (#979).</summary>
    public BoolExpr? CurrentPathGuard() => _pathStack.Count switch
    {
        0 => null,
        1 => _pathStack[0],
        _ => _ctx.MkAnd(_pathStack.ToArray()),
    };

    /// <summary>Record the runtime integer width of an encoded const so
    /// arithmetic over it carries the right overflow bounds (ADR-0009). No-op
    /// for non-integer sorts. Called by SmtEncoder when it binds a parameter or
    /// forall const whose Trulic base type is <c>Integer</c>.</summary>
    public void SeedIntWidth(Expr expr, IntWidth width)
    {
        ArgumentNullException.ThrowIfNull(expr);
        if (width == IntWidth.Unset) return;
        if (expr is IntExpr)
            _intWidth[expr] = width;
    }

    /// <summary>Record the alias-collapsed Trulic base type of an encoded term.
    /// Timeline arithmetic over it then carries the host range rather than the
    /// <c>Integer</c> one (#796, ADR-0029), and an <c>==</c> over it expands the
    /// right declared equality (#367). No-op for a null name.</summary>
    public void SeedBaseType(Expr expr, string? baseTypeName)
    {
        ArgumentNullException.ThrowIfNull(expr);
        if (baseTypeName is null) return;
        _baseTypeName[expr] = _baseTypeName.TryGetValue(expr, out var existing)
            ? NarrowerDomain(existing, baseTypeName)
            : baseTypeName;
    }

    // The THIRD consumer of "which name does this term carry", and it is a
    // path, not a guard. `Ite` seeds its result from BOTH branches, so two
    // names meet here whenever an `if` yields one type on one side and another
    // on the other. `Ite` is reached from a `where` clause, from an
    // if-statement in a BODY, and from an inlined callee.
    //
    // Comparing host RANGES and keeping the narrower drops the `Duration`
    // tag, because `Duration` has no range row. `at + (if (c) { w } else { n })`
    // then finds no arithmetic row and the obligation falls back to `Integer`.
    //
    // Preferring the "tighter" tag by a total order is not sound either.
    // TIGHTNESS IS A PROPERTY OF THE PAIR, NOT OF THE TAG: for `at + tag` the
    // tight answer is `Duration`, because `Instant + Duration` is a row and
    // `Instant + Instant` is not; for `tag - w` it is `Instant`, for the mirror
    // reason. No total order over the two is tight in both, so any ordering
    // just moves the hole.
    //
    // So the merge keeps NO tag when two timeline names disagree. The pair
    // `{Instant, LocalDateTime}` gets no exemption either, although C# converts a
    // `System.DateTime` to a `DateTimeOffset` implicitly: the host compiles it
    // without preserving it. The conversion reads `TimeZoneInfo.Local`: it
    // shifts the ticks by the machine offset, and it throws at the top of the
    // range. `SortFamily` keeps `LocalDateTime` off the Int sort entirely, so the
    // pair cannot arrive here (#831).
    //
    // Another path reaches this merge and the host unifies nothing there: two
    // `forall` bindings may share a name, which analysis accepts, and
    // both seed one hash-consed const. Refusing is the conservative answer, and
    // the duplicate binding is its own latent defect.
    //
    // Every disagreement over a timeline name is a pair the host cannot unify,
    // so the encoder refuses rather than guessing which range the term has.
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

    /// <summary>The alias-collapsed Trulic base type of an encoded term, or null
    /// where nothing seeded one (a literal, or an arithmetic result of a
    /// non-timeline kind).</summary>
    public string? BaseTypeOf(Expr e) =>
        _baseTypeName.TryGetValue(e, out var n) ? n : null;

    private IntWidth WidthOf(Expr e) =>
        e is IntExpr && _intWidth.TryGetValue(e, out var w) ? w : IntWidth.Unset;

    private static IntWidth CombineWidth(IntWidth a, IntWidth b)
    {
        // An `Integer` operand commits the operation; two neutrals stay Unset
        // (a pure-literal result), checked at the `Integer` range at
        // obligation time.
        if (a == IntWidth.Bits64 || b == IntWidth.Bits64) return IntWidth.Bits64;
        return IntWidth.Unset;
    }

    // Record `result`'s width and an overflow obligation for it (ADR-0009).
    // Both sorts the tier does arithmetic over throw when a result leaves the
    // range the host can hold, so both carry one: an integer takes its runtime
    // width, and a Real takes the Decimal value bound (#910).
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

        if (result is ArithExpr realResult && realResult.IsReal)
        {
            // No arithmetic row in `ClassifyTemporalArithmetic` yields a
            // timeline result over Real operands, so `temporalResult` is null
            // here by construction and this range is the only one a Real term
            // takes. The seam declines rather than checking a `Duration`
            // against a range 2³³ times its own. Unreachable, and no surface
            // describes it as behaviour.
            _overflowObligations.Add(temporalResult is null
                ? new OverflowObligation(realResult, DecimalRange, CurrentPathGuard())
                : throw new EncoderRefusalException(
                    $"a `{temporalResult}` result of Real arithmetic has no runtime range the "
                    + "encoder can state",
                    VerificationFailureReason.RefusedOperator));
        }
        return result;
    }

    // A `Decimal` result whose operands do not bound its digits carries a
    // precision obligation beside its range obligation (#910, #751).
    private Expr TrackPrecision(BinaryExpr node, Expr result)
    {
        if (result is ArithExpr { IsReal: true } real && NeedsPrecisionProof?.Invoke(node) == true)
        {
            if (RoundsInexactArithmetic)
                return Round(real);
            _overflowObligations.Add(new OverflowObligation(real, DecimalRange, CurrentPathGuard(), Scale: true));
        }
        return result;
    }

    /// <summary>
    /// The fact that <paramref name="term"/>'s exact value is one a host
    /// <c>Decimal</c> holds: at some scale <c>k ≤ 28</c>, <c>term × 10ᵏ</c> is
    /// a whole number of magnitude at most <c>2⁹⁶ − 1</c>. A value with 28
    /// places and 30 significant digits is not one: the host rounds it.
    /// </summary>
    public BoolExpr HeldExactly(ArithExpr term)
    {
        var mantissa = _ctx.MkReal(Numeral(SmtTypeMapping.DecimalCoefficientBound));
        var negated = (ArithExpr)_ctx.MkUnaryMinus(mantissa);
        var scales = new BoolExpr[29];
        var power = System.Numerics.BigInteger.One;
        for (var k = 0; k < scales.Length; k++, power *= 10)
        {
            var scaled = (ArithExpr)_ctx.MkMul(term, _ctx.MkReal(power.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            scales[k] = _ctx.MkAnd(
                _ctx.MkIsInteger((RealExpr)scaled), _ctx.MkLe(scaled, mantissa), _ctx.MkGe(scaled, negated));
        }
        return _ctx.MkOr(scales);
    }

    /// <summary>
    /// The places every <c>Decimal</c> value under <paramref name="term"/>
    /// holds: each real leaf — an input, a field, a call result — is a host
    /// <c>Decimal</c>, so it has at most 28 places. The leaves are read off the
    /// term rather than tracked at each binding, so no position that mints a
    /// value can be missed.
    /// </summary>
    public IReadOnlyList<BoolExpr> LeafScaleFacts(Expr term)
    {
        var facts = new List<BoolExpr>();
        var seen = new HashSet<uint>();
        void Walk(Expr e)
        {
            if (!seen.Add(e.Id) || e.IsNumeral) return;
            if (e.IsAdd || e.IsSub || e.IsMul || e.IsUMinus || e.IsITE)
            {
                foreach (var arg in e.Args)
                    if (arg is ArithExpr { IsReal: true }) Walk(arg);
                return;
            }
            if (e is ArithExpr { IsReal: true } leaf && !e.IsIntToReal)
                facts.Add(HeldExactly(leaf));
        }
        Walk(term);
        return facts;
    }

    /// <summary>The range a <c>Real</c> arithmetic result is checked against
    /// (#910). One range serves <c>Decimal</c> and every alias collapsed to it,
    /// whose magnitude
    /// §3.1.4 states as <c>2⁹⁶ − 1</c>.</summary>
    public static RuntimeRange DecimalRange { get; } = BuildDecimalRange();

    private RatNum RealNumeral(decimal bound) => _ctx.MkReal(Numeral(bound));

    /// <summary>
    /// The values a term of <paramref name="baseTypeName"/> can hold at run
    /// time: an integer width's range, or the <c>Decimal</c> magnitude bound.
    /// Null for a type with no such bound. A run never holds a value outside
    /// it, so asserting it narrows a search to values that exist.
    /// </summary>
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
        return InRange(new OverflowObligation(arith, range, null));
    }

    /// <summary>The fact an obligation states when it is ASSUMED rather than
    /// proved: the term sits inside its runtime range, under its own path guard
    /// where it has one.
    /// <para>One owner, because the domain rule reaches an obligation in three
    /// positions — a <c>where</c> clause, a binding's refined-alias
    /// <c>check</c> clauses, and a field's (language reference §6.9.3) — and
    /// the three must state the same fact. The numeral shares the term's sort,
    /// for the reason <see cref="Numeral"/> gives.</para></summary>
    public BoolExpr InRange(OverflowObligation obligation)
    {
        // An exact product is never ASSUMED. Where a position would assume it —
        // a claim's antecedent, a field's alias check — the host may have
        // evaluated the rounded product, so the fact would exclude inputs the
        // claim covers.
        if (obligation.Scale)
            throw new EncoderRefusalException(
                InexactArithmeticRefusal + "; a `where` clause or a `check` the proof assumes cannot state it",
                VerificationFailureReason.RefusedOperator);
        var (min, max) = obligation.Term.IsReal
            ? ((ArithExpr)_ctx.MkReal(Numeral(obligation.Range.Min)),
               (ArithExpr)_ctx.MkReal(Numeral(obligation.Range.Max)))
            : ((ArithExpr)_ctx.MkInt(Numeral(obligation.Range.Min)),
               (ArithExpr)_ctx.MkInt(Numeral(obligation.Range.Max)));
        var inRange = _ctx.MkAnd(_ctx.MkGe(obligation.Term, min), _ctx.MkLe(obligation.Term, max));
        return obligation.PathGuard is null
            ? inRange
            : (BoolExpr)_ctx.MkImplies(obligation.PathGuard, inRange);
    }

    /// <summary>The text Z3 reads a bound as, on either sort. Every bound this
    /// tier states is a whole number, so the invariant-culture rendering is the
    /// numeral; a bound that ever needs a fraction takes <c>MkReal</c>'s
    /// <c>num/den</c> form and changes this.</summary>
    public static string Numeral(decimal bound) =>
        bound.ToString("F0", CultureInfo.InvariantCulture);

    private static RuntimeRange BuildDecimalRange()
    {
        var domain = SmtTypeMapping.DecimalDomain(SmtTypeMapping.RealRangeName)
            ?? throw new InvalidOperationException(
                $"`{SmtTypeMapping.RealRangeName}` must encode as a Real");
        return new RuntimeRange(domain.Min, domain.Max, SmtTypeMapping.RealRangeName);
    }

    /// <summary>The range an arithmetic result is checked against. A timeline
    /// result takes its host domain; everything else takes its integer width.
    /// <c>Duration</c> resolves through the width arm on purpose — a
    /// <c>TimeSpan</c> spans the whole <c>Integer</c> tick range, so narrowing
    /// <c>Instant - Instant</c> by its operands would refuse a window no run can
    /// overflow. The RESULT type is the only question here (#796).</summary>
    public static RuntimeRange RangeFor(IntWidth width, string? temporalResult = null)
    {
        if (temporalResult is not null && SmtTypeMapping.TemporalDomain(temporalResult) is { } domain)
            return new RuntimeRange(domain.Min, domain.Max, temporalResult);
        // Unset (pure-literal / untyped) is checked at the `Integer` range too.
        return new RuntimeRange(long.MinValue, long.MaxValue, "Integer");
    }

    // Resolves (declaring-type name, member name) → the member's declared
    // base-type name, so a projection's range sort is driven by the field's
    // actual type instead of a field-name guess (#364). Null → no type
    // context available; the encoder falls back to the name heuristic.
    private readonly Func<string, string, string?>? _memberType;

    /// <summary>The built-in base the typed table records for a node
    /// (#1241), or null where it holds none. A text literal whose position
    /// the caller does not name reads the scalar it spells from here, as the
    /// checker and the emitter read it.</summary>
    public Func<AstNode, string?>? TableBase { get; init; }

    /// <summary>Whether the typed table records that a node widens an
    /// <c>Integer</c> to the <c>Decimal</c> its slot holds (#1241, AC4). The
    /// encoder states that conversion on the term, so an integer value at a
    /// decimal slot is a real there, as the host's cast makes it.</summary>
    public Func<AstNode, bool>? TableWidens { get; init; }

    /// <summary>Whether the typed table reads <c>Value</c> off an alias at a
    /// member read: the <see cref="MemberAccessExpr"/> itself, or a dotted
    /// path with the count of parts its receiver spans. The encoder states an
    /// alias as its base value, so the read is that value, and the facts the
    /// alias's checks state about it hold for the read too.</summary>
    public Func<AstNode, int, bool>? ReadsAliasValue { get; init; }

    /// <summary>Whether the typed table reads a bare <c>Option</c> as its
    /// payload, under a guard that proves it holds one (#1360). This tier
    /// states no <c>Option</c> sort with a payload, so such a read is
    /// refused rather than encoded as the option itself.</summary>
    public Func<AstNode, bool>? ReadsOptionPayload { get; init; }

    /// <summary>Whether a dotted name the binder reads as a union's case is
    /// one, though its head also names a bound value: a field named like its
    /// union type (<c>Phase: Phase</c>) beside the case <c>Phase.Open</c>
    /// (Codex round 3 on #1286).</summary>
    public Func<QualifiedIdentifierExpr, bool>? ReadsVariant { get; init; }

    /// <summary>The case of a union the typed table records a node fills at
    /// its slot (#1241, D8), by the union's base name and the case's name;
    /// null where it records none. The encoder states the conversion as the
    /// case's constructor of the union's sort.</summary>
    public Func<AstNode, (string Union, string Case)?>? TableCase { get; init; }

    /// <summary>The union a bare case spelling (<c>Hold(n)</c>,
    /// <c>Checking { … }</c>) builds, by the typed table (#744); null where
    /// it records none, and the spelling is then no case this encoder builds.</summary>
    public Func<AstNode, string?>? BareUnion { get; init; }

    /// <summary>Whether the typed table resolved a call to a function
    /// (<see cref="PayloadCaseConstruction.CallsOf"/>, #744; Codex
    /// 4408706838): such a call is the function's, inlined or refused, and
    /// never the case its name spells. Null reads every call by its
    /// spelling.</summary>
    public Func<AstNode, bool>? CallsFunction { get; init; }

    /// <summary>Why a member read keyed by its receiver's name would read
    /// another declaration than the one the field binds
    /// (<see cref="ModuleAnalysis.MemberReadRefusal"/>, #1276), or null. A
    /// reason refuses the read. Null reads every member by name.</summary>
    public Func<string, string, string?>? MemberReadRefusal { get; init; }
    /// <summary>
    /// The shape or the entity with checks a member of a type holds, by the
    /// type's name and the member's, or null (#751, plan step 5). A record no
    /// path builds invalid: the guard runs at every construction, every
    /// Trulic <c>with</c> and every host entry. So an input of its type (a
    /// parameter, a <c>forall</c> binding, a field read off an input) passes
    /// its checks, and <see cref="AssumeRecordChecks"/> states them. The
    /// member's type is the one its declaration writes, read in the module
    /// that writes it, never a record of this module spelled alike (Codex P2
    /// on #1286). Null leaves fields' records unassumed.
    /// </summary>
    public Func<string, string, Trulic.Compiler.Analysis.CheckedType?>? MemberRecordOf { get; init; }

    /// <summary>The analysis whose typed table owns pattern classification.</summary>
    internal ModuleAnalysis? PatternAnalysis { get; init; }

    // How deep a record's checks are being stated: a check that reads a field
    // holding a record of its own type would otherwise state them forever.
    private int _recordDepth;
    private const int MaxRecordDepth = 3;

    /// <summary>
    /// States the checks of <paramref name="recordType"/>, the record of
    /// <paramref name="record"/> as domain axioms, each field the checks read
    /// as the projection a member access encodes, when the term is an input.
    /// A value the body computed is what the computation produced, and its
    /// landing owes the checks instead (the landing gate). A check Z3 does
    /// not read gives no fact, and its arithmetic is assumed in range, as a
    /// field's alias check is: the guard evaluated it.
    /// </summary>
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
                catch (Exception ex) when (ex is EncoderUnknownException or Z3Exception)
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

    // Resolves (declaring-type name, member name) → the `check` clauses the
    // member's declared alias chain carries, each against a `value` binding.
    // Null → the projection ranges over its whole base sort (#946); a null
    // answer → the checks do not read in this module, and the read refuses.
    private readonly Func<string, string, IReadOnlyList<CheckClause>>? _memberChecks;

    // The §3.7.5 declared-equality algebra (#367): which fields an `==` over a
    // shape / entity expands to. Null → no module context, in which case an
    // equality over an opaque sort refuses rather than assume Z3's `=` matches
    // the declared equality.
    private readonly DeclaredEqualityModel? _equality;

    // The binder's answer to which variants a union has and what a payload
    // field carries. Null where a caller built no model, and a `match` over a
    // union then refuses rather than guess the domain.
    private readonly MatchVariantModel? _variants;

    public SmtExprEncoder(Context ctx)
        : this(ctx, fallback: null) { }

    /// <summary>
    /// Construct with a fallback handler invoked for node forms this
    /// encoder doesn't natively recognise. The fallback is responsible
    /// for either returning an encoded <see cref="Expr"/> or throwing an
    /// <see cref="EncoderUnknownException"/>; it lets <see cref="SmtEncoder"/>
    /// add proof-only constructs (call inlining, return unwrapping) on
    /// top of the shared substrate without forking the operator layer.
    /// </summary>
    public SmtExprEncoder(
        Context ctx,
        Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? fallback)
        : this(ctx, fallback, memberType: null) { }

    /// <summary>
    /// Construct with both a fallback handler and a member-type resolver.
    /// The resolver maps a value's declaring-type name plus a member name to
    /// the member's declared base type (e.g. <c>("Order", "Rate")</c> →
    /// <c>"Decimal"</c>), letting member-access projections pick a sound Z3
    /// range sort from the declared type rather than the member's name.
    /// </summary>
    public SmtExprEncoder(
        Context ctx,
        Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? fallback,
        Func<string, string, string?>? memberType)
        : this(ctx, fallback, memberType, equality: null) { }

    /// <summary>
    /// Construct with the declared-equality model as well (#367), so an
    /// <c>==</c> over a shape / entity expands to the fields §3.7.5 says decide
    /// it — an entity by its identity projection. Without a model, equality
    /// over an opaque sort refuses instead of falling back to Z3's <c>=</c>,
    /// which is not the declared equality for any composite.
    /// </summary>
    public SmtExprEncoder(
        Context ctx,
        Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? fallback,
        Func<string, string, string?>? memberType,
        DeclaredEqualityModel? equality)
        : this(ctx, fallback, memberType, equality, memberChecks: null, variants: null) { }

    /// <summary>
    /// Construct with a member-check resolver as well (#946), so a projection
    /// whose declared field type is a refined alias carries the alias chain's
    /// <c>check</c> clauses as domain axioms — the same seam a timeline field's
    /// host range travels through. Without it a refined field ranges over the
    /// whole base sort, and the solver
    /// answers a true claim with a total the type excludes.
    /// <para>The variant model (#897) says which variants a union has and what a
    /// payload field carries, so a <c>match</c> in an encoded position states
    /// its arms instead of refusing. Without it a match over a union refuses:
    /// the encoder will not assert an exhaustiveness axiom over a variant list
    /// it cannot get from the binder.</para>
    /// </summary>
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

    /// <param name="expectedBaseType">
    /// The alias-collapsed Trulic type this position DECLARES, where the caller
    /// knows it. A time literal carries no type of its own — `"PT0S"` is a
    /// `String` to the lexer — so the slot, the sibling operand or the declared
    /// result is the only thing that says which unit its count is in (#828,
    /// ADR-0029). Null everywhere the declared type is unknown, which leaves
    /// every other literal kind exactly as it was.
    /// </param>
    public Expr Encode(
        AstNode node, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(env);

        if (ReadsOptionPayload?.Invoke(node) == true)
            throw new EncoderUnknownException("this tier states no payload of an `Option` that a guard proves holds one");
        var term = EncodeTerm(node, env, expectedBaseType);
        if (term is IntExpr whole && TableWidens?.Invoke(node) == true)
            term = _ctx.MkInt2Real(whole);
        // A landing reads the value itself, before a conversion to a union
        // case wraps it (#1241, D8).
        Encoded?.Invoke(node, term);
        if (OutcomeEntered is not null && _guardLeaves.TryGetValue(node, out var leaf) && term is BoolExpr holds)
        {
            OutcomeEntered(leaf, (BoolExpr)_ctx.MkNot(holds), [node.Location.Line]);
            OutcomeEntered(leaf with { OutcomeId = leaf.OutcomeId + 1 }, holds, [node.Location.Line]);
        }
        return TableCase?.Invoke(node) is { } toCase ? ConstructCase(term, toCase.Union, toCase.Case) : term;
    }

    /// <summary>Called with every node this encoder encodes and its term,
    /// innermost first, under the path guard that reaches it. The proof tier
    /// reads the landings a body makes off it (#751), at every position an
    /// expression can land a value: an argument, a field, a `let`, a return.</summary>
    internal Action<AstNode, Expr>? Encoded { get; set; }

    /// <summary>How many path guards are pushed now. A caller that catches an
    /// encoder exception trims back to the depth it saw before the call.</summary>
    internal int PathDepth => _pathStack.Count;

    /// <summary>Pop the path guards pushed past <paramref name="depth"/>.</summary>
    internal void TrimPath(int depth)
    {
        if (depth >= 0 && depth < _pathStack.Count)
        {
            _pathStack.RemoveRange(depth, _pathStack.Count - depth);
            _pathLines.RemoveRange(depth, _pathLines.Count - depth);
        }
    }

    private Expr EncodeTerm(AstNode node, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType)
    {
        switch (node)
        {
            case LiteralExpr lit:
                return EncodeLiteral(lit, expectedBaseType
                    ?? (lit.Kind == LiteralKind.String ? TableBase?.Invoke(lit) : null));
            case IdentifierExpr id:
                if (!env.TryGetValue(id.Name, out var bound))
                {
                    throw new EncoderUnknownException($"identifier `{id.Name}` is not bound");
                }
                return bound;
            // Constant arithmetic runs as its exactly folded value, spelled at
            // its slot (Binding.WholeNumberConstants), so no intermediate
            // overflows. A value past `Integer` is a decimal constant at a
            // `Decimal` slot; elsewhere it keeps the operation-by-operation
            // encoding and its obligations.
            case BinaryExpr or UnaryExpr
                when Trulic.Compiler.Analysis.Binding.WholeNumberConstants.IsArithmetic(node)
                     && Trulic.Compiler.Analysis.Binding.WholeNumberConstants.Fold(node) is { } folded
                     && (folded >= long.MinValue && folded <= long.MaxValue
                         || expectedBaseType == "Decimal"
                         && folded >= new System.Numerics.BigInteger(decimal.MinValue)
                         && folded <= new System.Numerics.BigInteger(decimal.MaxValue)):
                return _ctx.MkNumeral(
                    folded.ToString(System.Globalization.CultureInfo.InvariantCulture), _ctx.IntSort);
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
            case RoundedExpr rounded when ReadsRoundedDivision:
                return EncodeRounded(rounded, env);
            default:
                if (_fallback is not null)
                {
                    return _fallback(node, env);
                }
                // Name the CALLEE a call wanted, not just the node form. Every
                // unencodable call is a `CallExpr` here, so one form name
                // answered for `xs.fold(...)`, `m.containsKey(k)` and
                // `s.contains("@")` alike, and a census over these messages
                // could not tell a collection gap from a string one (#897).
                // Both spellings, because a bare-identifier receiver parses as a
                // qualified target rather than a member access and the two must
                // report the same construct.
                throw new EncoderUnknownException(
                    CalleeNameOf(node) is { } callee
                        ? $"call to `{callee}` is not encoded by the SMT expression encoder"
                        : $"expression form `{node.GetType().Name}` is not encoded by the SMT expression encoder");
        }
    }

    /// <summary>
    /// The name a call names, for either spelling, or null when the node is not
    /// a call. <c>xs.fold(...)</c> is a member access target and
    /// <c>Codes.containsKey(k)</c> is a two-part qualified target, so a reading
    /// of one spelling alone answers for half the calls written.
    /// </summary>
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
        LiteralKind.Integer => _ctx.MkNumeral(lit.RawValue, _ctx.IntSort),
        LiteralKind.Decimal => _ctx.MkNumeral(lit.RawValue, _ctx.RealSort),
        LiteralKind.Boolean => lit.RawValue is "true" ? _ctx.MkTrue() : _ctx.MkFalse(),
        LiteralKind.String => EncodeStringLiteral(lit, expectedBaseType),
        _ => throw new EncoderUnknownException($"literal kind `{lit.Kind}` is not encoded"),
    };

    /// <summary>
    /// A string literal in a position whose declared type spells one: the whole
    /// number its unit gives, carrying that declared type (#828, ADR-0029).
    /// <para>
    /// The count rides a CONSTANT named for the (type, count) pair and pinned to
    /// the numeral by a domain axiom, because a Z3 numeral is hash-consed: the
    /// term `"PT0S"` encodes to would otherwise be the same node as every other
    /// `0` in the module, and tagging it would retype all of them — the hazard
    /// <c>RefuseSlotMismatch</c> names one level up. Naming the constant for the
    /// PAIR keeps two spellings of one moment on one term while leaving an
    /// `Instant` count and a `Duration` count of equal size apart.
    /// </para>
    /// <para>
    /// The tag is what the timeline rules read, and they read it from the
    /// OPERANDS: <c>ClassifyTemporalArithmetic</c> answers `(false, null)` the
    /// moment either side carries no name, which records an `Instant` shift's
    /// overflow obligation at the operand width instead of the host range. A
    /// slot can hand its declared type to the value it binds, but it cannot hand
    /// it to the arithmetic two levels down, so the term carries it instead.
    /// <c>EncoderTypeContextTests.AnInstantRowInputShiftedOverAnUnboundedWindow_IsNotVerified</c>
    /// is the claim that needs it.
    /// </para>
    /// <para>
    /// Every other string literal REFUSES rather than reporting undischarged. A
    /// `String` is an uninterpreted sort with no way to build one named element,
    /// so this is an encoder gap, and an encoder gap is a warning that leaves
    /// the claim undecided — not an error that fails the build on a correct
    /// program (#828).
    /// </para>
    /// </summary>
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

    /// <summary>
    /// Prefix of the constant a time literal is pinned to. `!` is not an
    /// identifier character, so the name cannot collide with a user's binding.
    /// <para>
    /// A pinned constant is a MODEL constant, so it reaches every consumer that
    /// reads a model — <c>SmtEncoder.IsEncoderInternal</c> is the one that has
    /// to tell it apart from a witness the author can act on.
    /// </para>
    /// </summary>
    public const string TimeLiteralPrefix = "lit!";

    /// <summary>The prefix of the host rounding functions (R2.11): no Trulic
    /// name holds a <c>!</c>, so a model never confuses one with an
    /// input.</summary>
    public const string RoundingPrefix = "rnd!";

    // One name per (type, count) makes the term stable across every position
    // that spells the same value.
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

    /// <summary>
    /// Both operands, with a time literal taking its unit from the SIBLING
    /// (#828). `w >= "PT0S"` says nothing about the literal on its own; the
    /// other side is already tagged with the timeline it lives on, and that tag
    /// is what names the unit. The typed side is encoded first for that reason.
    /// <para>
    /// The reorder is reachable only where one side is a string literal, which
    /// encoded to nothing at all before, so no existing obligation changes the
    /// order it is recorded in.
    /// </para>
    /// </summary>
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
        // Both sides spell one, or neither does. Either way no sibling names a
        // unit, so the position is the only source left. It changes no measured
        // outcome — a comparison of two literals types both as `String` in the
        // language too, and the analyzer target-types a literal operand only
        // against a sibling that names a type — but without it this arm drops
        // an answer it was handed.
        return (Encode(b.Left, env, expectedBaseType), Encode(b.Right, env, expectedBaseType));
    }

    private static bool IsStringLiteral(AstNode node) =>
        node is LiteralExpr { Kind: LiteralKind.String };

    private Expr EncodeBinary(
        BinaryExpr b, IReadOnlyDictionary<string, Expr> env, string? expectedBaseType = null)
    {
        // `/ 1` short-circuit mirrors SmtEncoder's only accepted `/` form
        // so identical surface syntax produces identical encoder behaviour
        // across module-VC and proof discharge.
        if (b.Operator == "/" && IsLiteralOne(b.Right))
        {
            var encoded = Encode(b.Left, env);
            if (encoded is IntExpr intLeft) return _ctx.MkInt2Real(intLeft);
            return encoded;
        }

        // `&&` and `||` short-circuit, so this is the only place they encode.
        // The parser mints `&&` and `||` alone; the keyword spellings are here
        // because `SmtExprEncoderTests` builds them directly and this method is
        // the whole of the operator vocabulary.
        if (b.Operator is "&&" or "and" or "||" or "or")
        {
            return EncodeShortCircuit(b, env);
        }

        // A union value compared with one of its payload-free variants
        // (`reason == FailureReason.Permanent`, #744) is a test of the variant,
        // the recogniser a match arm reads, not an equality over the union.
        if (b.Operator is "==" or "!=" && TryEncodeVariantTest(b, env) is { } test)
        {
            return b.Operator == "==" ? test : _ctx.MkNot(test);
        }

        var (left, right) = EncodeOperands(b, env, expectedBaseType);

        // Runtime width the result is checked at (ADR-0009). Only meaningful
        // for integer operands; Real arithmetic passes it through unused.
        var width = CombineWidth(WidthOf(left), WidthOf(right));

        // The timeline the result lives on, from the one table that owns the
        // question (#796). `Instant + Duration` is an `Instant`, and an
        // `Instant` holds ~34x less than an `Integer`; null here means the width
        // bound above is already the true range.
        var temporal = Trulic.Compiler.Analysis.Binding.ExpressionTypes
            .ClassifyTemporalArithmetic(b.Operator, BaseTypeOf(left), BaseTypeOf(right)).Result;

        return b.Operator switch
        {
            "+" => TrackPrecision(b, TrackArithmetic(_ctx.MkAdd(ToArith(left), ToArith(right)), width, temporal)),
            "-" => TrackPrecision(b, TrackArithmetic(_ctx.MkSub(ToArith(left), ToArith(right)), width, temporal)),
            "*" when SeededMultiplyFault.Value => TrackPrecision(b, TrackArithmetic(_ctx.MkAdd(ToArith(left), ToArith(right)), width, temporal)),
            "*" => TrackPrecision(b, TrackArithmetic(_ctx.MkMul(ToArith(left), ToArith(right)), width, temporal)),
            // The #268 decline, not a missing case. The message says so, and it
            // says it in the words `ProofRefusalPredicate` uses for the same
            // operator, so the two tiers report one boundary rather than two:
            // read as "no case", this arm made a language decision look like an
            // encoder gap (#897).
            "/" when ReadsRoundedDivision => Divide(left, right),
            "/" => throw new EncoderUnknownException(
                "`/` is refused unless the operands are statically exact: under the "
                + "Decimal-as-Real encoding the solver would accept a model the runtime "
                + "rounds or rejects (#268)"),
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

    // The guard the right operand carries reaches two consumers: an inlined
    // callee's `check`, which `SmtEncoder` assumes as `guard ⇒ check` (§6.9.2),
    // and the right operand's own overflow obligations, which ADR-0009
    // discharges under it — `x < 1000 && x * x < 1000000` states the bound the
    // product needs, and the emitted C# short-circuits the same way.
    //
    // A `match` arm, a decision-table row and a lambda body carry no guard
    // here, and this tier encodes none of the three in any position, so no
    // callee `check` is ever assumed inside one. Teaching the encoder one of
    // those forms means pushing its guard here too, or declining the claim.
    private BoolExpr EncodeShortCircuit(BinaryExpr b, IReadOnlyDictionary<string, Expr> env)
    {
        var isAnd = b.Operator is "&&" or "and";
        // The left operand is evaluated first and unconditionally, so it is
        // encoded outside the guard — its own arithmetic is not guarded by
        // itself, the rule `EncodeIfExpr` follows for a branch condition.
        var left = ToBool(Encode(b.Left, env));
        PushPathGuard(isAnd ? left : (BoolExpr)_ctx.MkNot(left), [b.Left.Location.Line]);
        Expr right;
        try { right = Encode(b.Right, env); }
        finally { PopPathGuard(); }

        return isAnd
            ? _ctx.MkAnd(left, ToBool(right))
            : _ctx.MkOr(left, ToBool(right));
    }

    // An ordering comparison asks the same question `==` does, so it runs the
    // same host-range test before it builds the term.
    private BoolExpr Compare(
        string op, Expr left, Expr right, Func<ArithExpr, ArithExpr, BoolExpr> build)
    {
        SharedBaseType(op, BaseTypeOf(left), BaseTypeOf(right));
        var (orderableLeft, orderableRight) = OrderableOperands(op, left, right);
        RecordMonotoneFacts(orderableLeft, orderableRight);
        return build(orderableLeft, orderableRight);
    }

    // Two operands never meet in one comparison when either is on the timeline
    // and the names differ. The `verify … forall` claim surface is never emitted, so Roslyn
    // does not type-check it, and the analyzer does not either. An `Integer`
    // compared to an `Instant` equated two terms the consumers read
    // differently, and a false `Verified` followed (ADR-0029).
    //
    // The test is the NAME, over `SmtTypeMapping.IsTimelineName`. Keying on the
    // host RANGE passed `Instant` against `LocalDateTime`, whose ranges are equal
    // and whose arithmetic rows are not. Two names OFF the timeline still
    // compare, so `Integer` against an alias over it is untouched.
    // The row-expectation operator in `SmtEncoder.BuildComparison` reaches the
    // same question, and it knows the row's DECLARED result type. A term tag is
    // the wrong source there: `TrackArithmetic` writes one only when
    // `ClassifyTemporalArithmetic` answers, so a body of `n + 0` erases it and
    // the comparison went unchecked.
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

    /// <summary>The operators that ask for an ORDERING rather than a value.</summary>
    internal static bool IsOrdering(string op) => op is "<" or "<=" or ">" or ">=";

    /// <summary>
    /// The refusal for a comparison this tier declines, typed by what the
    /// operator ASKED for. An ordering carries its own exception so the outcome
    /// reports <c>RefusedOperator</c>.
    /// <para>
    /// The timeline exit above is this one's caller. The other two exits of the
    /// ordering path raise the ordering exception directly, because each already
    /// knows the operator is an ordering: the guard is only reached from a
    /// comparison, and <see cref="MismatchedOrderingSorts"/> is the ordering
    /// site's own entry. All three carry one reason, which is the property that
    /// matters — a reason a consumer routes on cannot hold on one exit and not
    /// the others (#908) — and `EveryOrderingRefusal_CarriesTheOrderingReason`
    /// holds it.
    /// </para>
    /// </summary>
    internal static EncoderRefusalException Decline(string op, string message) =>
        IsOrdering(op)
            ? new EncoderOrderingRefusalException(message)
            : new EncoderRefusalException(message, VerificationFailureReason.EqualityInexpressible);

    /// <summary>
    /// Trulic <c>==</c> between two encoded values, expanded to the §3.7.5
    /// declared equality of their type (#367). A primitive sort carries its own
    /// value, so Z3 <c>=</c> is exact; a shape expands to the conjunction of
    /// its declared fields' equalities; an entity expands to its identity
    /// projection (<c>eq(a, b) ⇔ id(a) = id(b)</c>), which is what makes an
    /// equality-bearing proof over entities sound rather than a claim about
    /// two opaque sort elements. A position with no expandable declared
    /// equality throws <see cref="EncoderRefusalException"/> so the obligation
    /// Refuses instead of discharging against an opaque sort.
    ///
    /// <para>The expansion is an <em>iff</em> with the runtime semantics, so it
    /// is exact in both polarities: as a <c>where</c> antecedent and as a goal.</para>
    /// </summary>
    /// <param name="declaredTypeName">
    /// The operands' ALIAS-COLLAPSED base type, when the caller knows it. The
    /// fallback reads the Z3 sort's name, which carries a Trulic type only for
    /// an opaque sort — every declared name that reaches <c>Int</c>, <c>Real</c>
    /// or <c>Bool</c> shares the sort with the built-in, so a declared
    /// <c>union Duration</c> compared as an <c>Int</c> would discharge a claim
    /// about two union values. Alias-collapsed is the form
    /// <see cref="DeclaredEqualityModel.PlanFor"/> takes; passing the DECLARED
    /// name would refuse <c>type Quantity: Integer</c>, whose runtime equality
    /// really is the integer one.
    /// </param>
    public BoolExpr Equate(Expr left, Expr right, string? declaredTypeName = null)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var budget = MaxEqualityConjuncts;
        return Equate(left, right, path: null, visiting: null, budget: ref budget, declaredTypeName);
    }

    // The expansion unfolds a type GRAPH, so a diamond (`shape Li { A: L(i-1),
    // B: L(i-1) }`) doubles per level even though the cycle guard never fires:
    // depth 18 is a quarter-million conjuncts, which Z3 turns into a timeout —
    // a decidable obligation degrading into an Unverified. Cap the leaf
    // comparisons one `==` may expand to and Refuse past it, so the boundary is
    // reported as a boundary. Comfortably above any hand-written model: a
    // 20-field shape of 20-field shapes of 10-field shapes is 4000.
    private const int MaxEqualityConjuncts = 4096;

    /// <param name="declaredTypeName">
    /// The TRULIC type name of the operands, when the caller knows it. The
    /// fallback reads the Z3 sort's name, which matched the Trulic type only
    /// because an opaque value got an uninterpreted sort NAMED after its type —
    /// a coincidence, not a fact. A `List` now encodes as a sequence, whose
    /// sort is called `Seq`, so a refusal that fell back reported a type name
    /// appearing nowhere in the user's program (#729).
    /// </param>
    private BoolExpr Equate(
        Expr left, Expr right, string? path, HashSet<string>? visiting, ref int budget,
        string? declaredTypeName = null)
    {
        // Two operands of DIFFERENT sorts are a type error the encoder does not
        // model; leave them to Z3's own sort check rather than invent a
        // comparison.
        //
        // The TYPE NAME decides the rest, and a sort does not carry one back.
        // Every name that reaches an interpreted sort shares it. So a declared
        // `union Duration` reads as `Int`, exactly like an `Integer` does.
        // Where the caller knows the declared name, ask the policy for it.
        // Where nobody knows it, the value is a literal or an arithmetic
        // result. `=` over Int / Real / Bool IS the declared equality there.
        var typeName = declaredTypeName
            ?? (IsOpaque(left.Sort) ? SmtTypeMapping.TypeNameForOpaqueSort(left.Sort) : null);
        if (typeName is null || left.Sort != right.Sort)
        {
            return Leaf(left, right, path, ref budget);
        }
        path ??= typeName;

        if (_equality is null)
        {
            // No module context at all (the bare encoder): the name alone is not
            // evidence of anything — it may be a built-in scalar, or a shape,
            // entity, union or trait whose declared equality is something else
            // entirely. Refusing is the honest reading of no evidence.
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

        // A self-referential type would expand forever; the encoder models an
        // envelope as one opaque sort, so refuse it the same way the recursive
        // envelope gate does (#399) rather than bound the unfolding arbitrarily.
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
                // The field's declared base type must resolve, or the projection
                // range sort below is a name-heuristic guess and comparing it
                // would be comparing the wrong thing.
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
                    // The field's declared type is already resolved here, so the
                    // recursion never has to guess it from a sort.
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

    // An "opaque" sort is one whose elements the encoder cannot read as values:
    // everything that is not Int / Real / Bool. Mirrors the sort-family policy —
    // SmtTypeMapping maps exactly those three families to interpreted sorts.
    private bool IsOpaque(Sort sort)
        => sort != _ctx.IntSort && sort != _ctx.RealSort && sort != _ctx.BoolSort;

    private Expr EncodeUnary(UnaryExpr u, IReadOnlyDictionary<string, Expr> env)
    {
        var inner = Encode(u.Operand, env);
        return u.Operator switch
        {
            // Unary minus overflows at exactly one point — `-(MIN)` — so it is a
            // checked-integer defect site too (ADR-0009).
            "-" => TrackArithmetic(_ctx.MkUnaryMinus(ToArith(inner)), WidthOf(inner)),
            "!" or "not" => _ctx.MkNot(ToBool(inner)),
            _ => throw new EncoderUnknownException($"unary operator `{u.Operator}` is not encoded"),
        };
    }

    internal Expr EncodeCondition(AstNode condition, IReadOnlyDictionary<string, Expr> env, BranchSiteKind kind = BranchSiteKind.Condition)
    {
        if (kind != BranchSiteKind.Check && condition is not BinaryExpr { Operator: "&&" or "||" }) return Encode(condition, env);
        var leaves = ExpressionEmitter.GuardLeaves(condition);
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
        // The condition is evaluated before either branch, so encode it OUTSIDE
        // the pushed guard — its own arithmetic is not guarded by itself.
        var cond = EncodeCondition(ife.Condition, env);
        if (cond is not BoolExpr bcond)
        {
            throw new EncoderUnknownException("if expression condition is not Boolean");
        }

        // Each branch's arithmetic runs only when the branch is taken, so guard
        // its overflow obligations by the branch condition (its negation for the
        // else). An overflow in an unreachable branch is then discharged under an
        // unsatisfiable guard and can't refuse a real proof (ADR-0009).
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

    /// <summary>
    /// Build a conditional (ITE) whose integer width AND timeline are propagated
    /// from its branches (ADR-0009): an <c>Instant</c> flowing through one
    /// keeps the result an <c>Instant</c>. Later arithmetic is then checked
    /// against the right range instead of defaulting to the whole
    /// <c>Integer</c> range. Callers that
    /// lower an if-statement to a value (SmtEncoder) route through here too, and
    /// a callee whose body is an <c>if</c> inlines to exactly this node — so a
    /// timeline dropped here is dropped across a call boundary as well.
    /// </summary>
    /// <param name="yields">What the refusal calls the construct when the two
    /// branches land on sorts that do not meet. A `match` folds to the same
    /// node as an `if`, and a message naming an `if` names a construct the
    /// author did not write.</param>
    public Expr Ite(
        BoolExpr cond, Expr thenBranch, Expr elseBranch, string yields = "an `if` yields")
    {
        // Z3 needs ONE sort across the two branches. A branch whose type this
        // tier leaves on the uninterpreted family — `LocalDateTime`, `Zone`,
        // `CalendarDuration`, a map — carries its own sort, and `MkITE` then
        // raises a Z3 error naming Z3's sorts instead of the author's types.
        // Refuse first, and name what the author wrote (#831).
        //
        if (!SortsMeet(thenBranch, elseBranch))
        {
            throw MismatchedSorts(yields, thenBranch, elseBranch,
                VerificationFailureReason.RefusedOperator);
        }

        var result = _ctx.MkITE(cond, thenBranch, elseBranch);
        SeedIntWidth(result, CombineWidth(WidthOf(thenBranch), WidthOf(elseBranch)));
        // Seeding both branches merges through `NarrowerDomain`. This is the
        // path that makes two names meet on one term.
        SeedBaseType(result, BaseTypeOf(thenBranch));
        SeedBaseType(result, BaseTypeOf(elseBranch));
        return result;
    }

    // The author's type name for a term, falling back to Z3's sort where
    // nothing seeded one.
    private string DescribeSort(Expr e) => BaseTypeOf(e) ?? NameForSort(e.Sort);

    // A literal seeds no base type, so the interpreted sorts must map back to
    // the name the author would have written. Reporting Z3's `Int` for a `5`
    // names a type appearing nowhere in the program — the #729 defect, and the
    // very thing these refusals exist to avoid.
    private string NameForSort(Sort sort)
    {
        if (sort == _ctx.IntSort) return "Integer";
        if (sort == _ctx.RealSort) return "Decimal";
        if (sort == _ctx.BoolSort) return "Boolean";
        if (sort is SeqSort) return "List";
        // An uninterpreted sort is built as `MkUninterpretedSort(typeName)`, so
        // it already carries the author's name.
        return sort.ToString();
    }

    /// <summary>
    /// Whether Z3 models these two terms under ONE sort.
    /// <para>
    /// The question is NOT whether the two <c>Sort</c> handles are the same
    /// object, and keying on the handle was a defect: `Int` and `Real` are
    /// distinct handles that Z3 unifies by coercing the `Int` side with
    /// <c>to_real</c>, which is exact. The emitted C# widens the `long` to
    /// `decimal`, which is exact too. So `if (c) { n } else { d }` over an
    /// `Integer` and a `Decimal` compiles, runs, and must still discharge.
    /// Two arithmetic terms always meet; everything else must match exactly.
    /// </para>
    /// </summary>
    internal static bool SortsMeet(Expr a, Expr b) =>
        (a is ArithExpr && b is ArithExpr) || a.Sort == b.Sort;

    /// <summary>
    /// Whether this term carries the ONE name #831 took off the Int sort, which
    /// this tier therefore has no ARITHMETIC for. Such a proof is a widenable
    /// can't-yet, so it reports `Refused` — a warning, and the build passes.
    /// <para>
    /// The key is the NAME here, because the answer this predicate feeds is
    /// about `+ - *`, and no property of the sort says which names the tier
    /// intends to add arithmetic for. Ordering is a DIFFERENT question with a
    /// different owner: <see cref="OrderableOperands"/> answers it from the
    /// sort, because the tier orders arithmetic terms and nothing else (#908).
    /// </para>
    /// <para>
    /// Deciding which types the language gives arithmetic needs a rule the
    /// language does not have yet — the same gap as the return-position rule
    /// (#835). Until it exists, this stays ONE name with one reason rather than
    /// a guess over a whole sort family.
    /// </para>
    /// </summary>
    internal bool IsTierDecline(Expr e) =>
        e.Sort is UninterpretedSort
        && string.Equals(BaseTypeOf(e), "LocalDateTime", StringComparison.Ordinal);

    /// <summary>
    /// The two terms an ordering compares, or a refusal naming what it refuses.
    /// `&lt;` asks for an ORDERING, not for arithmetic, and a reason must be
    /// true of what it refuses — <see cref="ToArith"/> answers with the wrong
    /// word, and the wrong word failed the build on a correct program (#908).
    /// <para>
    /// The guard is the PROPERTY, not a list of names: this tier states an
    /// ordering with `MkLt` and its siblings, which take arithmetic terms, so a
    /// term that is not arithmetic carries no ordering here whatever name it
    /// wears. A name the sort mapping leaves uninterpreted therefore cannot
    /// take the arithmetic path in silence.
    /// </para>
    /// <para>
    /// This says what the TIER can state, never which types the LANGUAGE
    /// orders. `ScalarArithmeticAnalyzer` and `TemporalArithmeticAnalyzer` own
    /// that rule, from
    /// <see cref="Trulic.Compiler.Analysis.Binding.ExpressionTypes.ClassifyScalarArithmetic"/>
    /// and its temporal sibling; `ComparisonOperatorAnalyzer` lowers a ROW to
    /// the comparison it states and hands it to them, so a row and its `where`
    /// twin get one answer. A `Boolean`, `Uuid`, `Bytes` or `CalendarDuration`
    /// ordering is an error before any obligation is built, so this guard never
    /// sees one.
    /// </para>
    /// </summary>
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

        // Both sides are unorderable, and `left` names them. A pair with exactly
        // one arithmetic side fails `SortsMeet` and left as a mismatch above, so
        // reaching here means the two share one sort that carries no ordering.
        var sort = DescribeSort(left);
        var article = Compiler.Analysis.TypeProse.ArticleFor(sort)
            ?? (sort.Length > 0 && "AEIOU".Contains(sort[0], StringComparison.Ordinal) ? "an" : "a");
        throw new EncoderOrderingRefusalException(
            $"this tier cannot state `{op}` over {article} `{sort}`: the sort it "
            + "encodes carries no ordering");
    }

    /// <summary>
    /// The one refusal for two terms Z3 has no common sort for, named for the
    /// author's types. Every site that would otherwise hand Z3 two incompatible
    /// sorts raises this instead, so the tier gives ONE answer rather than a
    /// solver error on one route and a refusal on another (#831).
    /// <para>
    /// This overload is for a site with NO operator to speak of — an <c>if</c>
    /// whose branches disagree, and the equality expansion. The two report
    /// DIFFERENT reasons, so the caller names its own (#897): the expansion is
    /// an <c>==</c> the encoder cannot state and reports
    /// <c>EqualityInexpressible</c>; an <c>if</c> reaches no equality and
    /// reports <c>RefusedOperator</c>. <see cref="MismatchedOrderingSorts"/> is
    /// the ordering site's own entry, rather than a sentinel operator passed to
    /// this one.
    /// </para>
    /// </summary>
    internal EncoderRefusalException MismatchedSorts(
        string what, Expr a, Expr b, VerificationFailureReason reason) =>
        new(MismatchedSortsMessage(what, a, b), reason);

    /// <summary>
    /// <see cref="MismatchedSorts"/> for an ORDERING, so the refusal carries
    /// <c>RefusedOperator</c> like the ordering path's other two exits (#908).
    /// </summary>
    internal EncoderOrderingRefusalException MismatchedOrderingSorts(string op, Expr a, Expr b) =>
        new(MismatchedSortsMessage($"`{op}` compares", a, b));

    private string MismatchedSortsMessage(string what, Expr a, Expr b) =>
        $"{what} `{DescribeSort(a)}` on one side and `{DescribeSort(b)}` on the "
        + "other, and this tier encodes no common sort for the two";

    private Expr EncodeQualifiedProjection(
        QualifiedIdentifierExpr qualified, IReadOnlyDictionary<string, Expr> env)
    {
        // A dotted name such as `order.Rate` or `outer.Inner.Rate` is a member
        // projection only when its head is a bound value (a field / parameter /
        // forall binding). The atom parser folds a bare `head.member` chain into
        // a QualifiedIdentifierExpr (MemberAccessExpr is reserved for projections
        // off a non-atom object like `f(x).m`), so a shape check `check Inner.Rate
        // > 0` arrives here rather than as a MemberAccessExpr. Project each
        // segment in turn, reusing the same uninterpreted-function encoding.
        //
        // A head that is not bound is a qualified *name* reference — an enum
        // variant (`OrderStatus.Draft`) or a module-qualified constant — which
        // the SMT tier does not model. Refuse it so the four-state contract stays
        // honest instead of inventing a value for it.
        // A case the binder reads as one is the case, though its head also
        // names a bound value: `Phase.Open` beside a field `Phase: Phase`.
        if (!env.TryGetValue(qualified.Parts[0], out var current) || ReadsVariant?.Invoke(qualified) == true)
        {
            if (TryEncodeVariantValue(qualified) is { } variantValue) return variantValue;
            throw new EncoderUnknownException(
                $"qualified name `{string.Join(".", qualified.Parts)}` is not a bound value projection");
        }
        for (int i = 1; i < qualified.Parts.Count; i++)
        {
            if (ReadsAliasValue?.Invoke(qualified, i) == true)
                continue;
            current = EncodeProjection(current, qualified.Parts[i]);
        }
        return current;
    }

    /// <summary>
    /// The reason a member cannot be modelled, or <c>null</c> when it can
    /// (ADR-0028, ADR-0029).
    /// <para>
    /// ONE table, consulted by both paths. A member reached as a call
    /// (`s.slice(0, 1)`) and a member reached as a projection
    /// (`xs.Reverse`) must give the same answer: when only the call form
    /// refused, the parenless form fell through to an uninterpreted projection
    /// and Z3 ANSWERED a claim the encoder cannot model — a counter-example on
    /// a construct that should have declined (#729).
    /// </para>
    /// </summary>
    internal static string? RefusalReasonFor(string memberName) =>
        NameKeyedRefusals.TryGetValue(memberName, out var reason) ? reason : null;

    /// <summary>
    /// The table above, keyed by member name. A DICTIONARY rather than a
    /// <c>switch</c> so the NAMES are readable: a gate over "every member this
    /// table refuses" then derives its axis instead of predicting each
    /// addition, which is the enumeration that let <c>in</c> join the table
    /// with nothing crossing it.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> NameKeyedRefusals =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Reverse"] =
                "Z3's sequence theory has no reverse, and a recursive definition over an "
                + "unbounded sequence returns unknown — which reports unverified and fails the "
                + "build rather than declining (ADR-0028)",
            // Says what the encoder ACTUALLY does before saying why widening it
            // would not help. Naming the array first described a model this
            // encoder does not build — the same mistake as a refusal that named
            // the Z3 sort `Seq` where the user wrote `List`.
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
            // The zone conversion. A `Zone` holds a table of transition dates.
            // Reading one is not linear integer arithmetic. So no term over the
            // instant's tick count gives the civil label (ADR-0029).
            ["in"] =
                "a `Zone` carries a table of daylight-saving transitions, and reading it is not "
                + "linear integer arithmetic. So no term over the instant's ticks gives the "
                + "civil label a zone puts on it (ADR-0029)",
            // The calendar shift. A `CalendarDuration` carries MONTHS, and a
            // month is not a fixed number of days — which is the whole reason it
            // is a different type from `Duration`, and the reason this refuses
            // where `Duration` discharges (#798, ADR-0029).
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

    /// <summary>
    /// The reason a member of a <paramref name="receiverBase"/> cannot be
    /// modelled, or null when it can. The RECEIVER is what the name-keyed table
    /// above cannot ask about, and every civil component needs it: a range or a
    /// refusal keyed on `Year` alone would answer for a user shape's own `Year`
    /// field too (#827).
    /// </summary>
    private string? ProjectionRefusal(string receiverBase, string memberName)
    {
        // Asked before anything reads the member by name: the answers below
        // are about the declaration the name gives, and this asks whether it
        // is the one the field binds.
        if (MemberReadRefusal?.Invoke(receiverBase, memberName) is { } misread) return misread;

        // A DECLARED member wins, and it wins over BOTH tables below: a module
        // may declare `shape Date` with its own `Year`, and that field is an
        // ordinary integer with an ordinary range. Asked first so the refusal
        // is keyed on the receiver throughout — a name-keyed answer consulted
        // ahead of it would refuse a declared member of that name whatever the
        // receiver, which is #827's own objection on a different member set.
        if (_memberType?.Invoke(receiverBase, memberName) is not null) return null;

        // The ordering holds for this table too: since #1249 a value member
        // is PascalCase, so a shape may declare a field `Reverse` or `Keys`,
        // and that field is read as declared.
        // `EncoderTypeContextTests.AMemberTheNameKeyedTableRefuses_IsNoLegalFieldName_OrLosesToTheDeclaredField`
        // pins it.
        if (RefusalReasonFor(memberName) is { } named) return named;

        // Reading a component off a time value is CIVIL CONVERSION, and civil
        // conversion is not linear integer arithmetic, so it refuses (ADR-0029).
        // Asked of the one table that owns the members a time value carries, so
        // a member added there lands on a deliberate answer here rather than
        // falling through to an unconstrained uninterpreted function — which is
        // what let Z3 answer `Field_Year(d) = 0` for a `Date` (#827).
        return TemporalMembers.Of(receiverBase, memberName) is not null
            ? $"reading `{memberName}` off a `{receiverBase}` is civil conversion, and civil "
              + "conversion is not linear integer arithmetic, so no term over the count the "
              + "value encodes as gives the component (ADR-0029)"
            : null;
    }

    private Expr EncodeProjection(Expr obj, string memberName)
    {
        // The receiver's DECLARED type, never its Z3 sort. #831 put the four
        // timeline names on `IntSort`, so a `Date` receiver's sort is `Int` and
        // its NAME answers nothing about the type. The base-type tag is the one
        // source that survived that move, and asking it is what lets the two
        // questions below be asked at all.
        //
        // An untagged Int-sorted receiver therefore has NO source, and falling
        // back to the sort name reads `Int` — which names no Trulic type, so
        // the temporal table answers null and the member lands on exactly the
        // unconstrained `Field_…` this seam exists to remove (#836). Refusing
        // is the conservative arm; degrading silently is the shape of the
        // defect. An uninterpreted sort still carries its Trulic name, so a
        // shape or entity receiver is unaffected, and `Int` is the only other
        // sort the question arises for: `Real` and `Bool` carry names with no
        // members at all, and a `List`'s `.Length` is answered below off the
        // sequence itself.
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

        // `.Length` over a SEQUENCE is the sequence's own length, not an
        // uninterpreted projection of it. Both spellings must reach the same
        // term: `xs.take(n).Length` encodes through the member-intrinsic path
        // as `seq.len`, and leaving the parenless `xs.Length` on `Field_length`
        // made the two disagree — Z3 then produced a "counter-example" that was
        // really the encoder modelling one member two ways (#729).
        // Guarded on the SORT, not the CLR type: a seq-sorted constant comes
        // back as a plain Expr, so an `is SeqExpr` test silently never fires.
        // `seq.len` is a mathematical integer with no upper bound, so a
        // length is an UNBOUNDED intermediate. Comparing two lengths is free;
        // doing arithmetic on one meets ADR-0009's Integer-range obligation
        // and refuses until the proof bounds it with a `where` clause or a
        // `check` precondition. That is the existing mechanism for any
        // unbounded intermediate, not a rule this member invents.
        if (obj.Sort is SeqSort && string.Equals(memberName, "Length", StringComparison.Ordinal))
            return _ctx.MkLength((SeqExpr)obj);

        // A field of a conditional record (an `if`, a `match`, a
        // transition's arrows) is read branch by branch, so each branch's
        // read is an input's, with its range, or a computed one, without
        // (IsInput). One read off the whole conditional would carry one
        // answer for both.
        if (obj.IsITE && obj.Sort is UninterpretedSort)
        {
            var arms = obj.Args;
            return Ite((BoolExpr)arms[0], EncodeProjection(arms[1], memberName), EncodeProjection(arms[2], memberName));
        }

        // A field of a union value's inline case is that case's payload,
        // read through the one accessor a `match` arm, a fact's head, a
        // source pattern, a built case and an equality read
        // (CasePayloadRead; #744, Codex 4421475692).
        if (CasePayloadRead(obj, receiverBase, memberName) is { } payloadRead)
            return payloadRead;

        // Member access on uninterpreted-sort values is encoded as an
        // uninterpreted function `Field_<Member>(obj)` with a per-name range
        // sort. The range is driven by the member's *declared type* when a
        // type resolver is available (#364): the object's Z3 sort is the
        // uninterpreted sort named after its Trulic type, so the resolver maps
        // (typeName, member) → the field's base type and we encode that.
        // Picking the sort by field name instead let a `Decimal` field whose
        // name wasn't in the allow-list be reasoned about as an unbounded
        // integer, which could discharge a proof that is false over the reals.
        var (rangeSort, nonNegative, width, baseTypeName) =
            ResolveProjectionRange(receiverBase, memberName);

        // Keyed on the DECLARED type, because that is what fixed the range
        // above. #831 put every timeline name on one sort, so two
        // differently-declared receivers share it — and a key that read the
        // sort would hand the second one a `FuncDecl` whose range was chosen
        // for the first. The sort stays in the key because it is the function's
        // domain.
        var key = (obj.Sort, receiverBase, memberName);
        if (!_projections.TryGetValue(key, out var func))
        {
            func = _ctx.MkFuncDecl($"Field_{memberName}", obj.Sort, rangeSort);
            _projections[key] = func;
        }
        var app = _ctx.MkApp(func, obj);
        // A field's range is assumed only of an input (IsInput). Read off a
        // value the body computed, it is what the computation produced, and
        // assuming it would narrow the computation, and through it the
        // input, to the values that fit (#744): the computation owes it
        // instead (EncodeWith, TrackArithmetic). The read keeps its width and
        // base type, so arithmetic over it is still checked.
        if (!IsInput(obj))
        {
            SeedIntWidth(app, width);
            SeedBaseType(app, baseTypeName);
            return app;
        }
        _inputs.Add(app);
        _inputFieldReads.Add((obj.Id, receiverBase, memberName, app));
        // An integer-typed field carries a runtime width, so arithmetic over it
        // gets the right overflow bounds (ADR-0009).
        var projected = RecordProjectionDomain(
            app, memberName, baseTypeName, width, nonNegative,
            _memberChecks is null ? Array.Empty<CheckClause>() : _memberChecks(receiverBase, memberName));
        // A field that holds a record holds a valid one (#751).
        AssumeRecordChecks(projected, MemberRecordOf?.Invoke(receiverBase, memberName));
        return projected;
    }

    /// <summary>
    /// Record everything a minted projection-like application carries: its
    /// runtime width, its base type, and the domain axioms its declared type
    /// implies.
    /// </summary>
    /// <remarks>
    /// <b>Every uninterpreted function this tier applies to a value goes
    /// through here.</b> A field projection and a match payload accessor are
    /// the same thing — a function of an opaque value whose range the declared
    /// type fixes — so they must carry the same facts. A second site that minted
    /// an application and recorded none of this let a payload of refined-alias
    /// type range over its whole base sort, and an uninhabited type reported
    /// INHABITED (#897, the same loss #946 closed for a field).
    /// </remarks>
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

        // A built-in size projection is non-negative by construction; record
        // `app >= 0` so callers can constrain the otherwise-free integer (#500).
        if (nonNegative && app is ArithExpr sizeApp && _domainAxiomSeen.Add(("size", app)))
        {
            _domainAxioms.Add(_ctx.MkGe(sizeApp, _ctx.MkInt(0)));
        }

        // A timeline FIELD carries its host range the same way a timeline
        // PARAMETER does (ADR-0029). SmtEncoder bounds parameters and `forall`
        // bindings only, so without this a true claim over two `Date` fields
        // reported a counter-example ten thousand years before
        // `DateOnly.MinValue` — a date the host cannot build (#796).
        if (baseTypeName is not null
            && SmtTypeMapping.TemporalDomain(baseTypeName) is { } fieldDomain
            && app is ArithExpr timeApp
            && _domainAxiomSeen.Add(("temporal", app)))
        {
            _domainAxioms.Add(_ctx.MkGe(timeApp, (ArithExpr)_ctx.MkInt(fieldDomain.Min)));
            _domainAxioms.Add(_ctx.MkLe(timeApp, (ArithExpr)_ctx.MkInt(fieldDomain.Max)));
        }

        // An integer FIELD holds a value of its width, as an integer PARAMETER
        // does (SmtEncoder's input width bound). Without it a guard that only
        // a value past the `Integer` range fails reported a match over an
        // `Integer` payload open (#605).
        if (baseTypeName is not null
            && app is ArithExpr { IsReal: false } intApp
            && WidthForBaseType(baseTypeName) != IntWidth.Unset
            && RepresentableRange(intApp, baseTypeName) is { } widthAxiom
            && _domainAxiomSeen.Add(("width", app)))
        {
            _domainAxioms.Add(widthAxiom);
        }

        // A `Decimal` FIELD is as representable as a `Decimal` PARAMETER, so it
        // carries the same value bound (#910). SmtEncoder bounds parameters and
        // `forall` bindings; a projection is built here, and without the axiom
        // scaling a field DOWN refuses on a magnitude no run can hold.
        if (baseTypeName is not null
            && SmtTypeMapping.DecimalDomain(baseTypeName) is not null
            && app is ArithExpr realApp && realApp.IsReal
            && _domainAxiomSeen.Add(("decimal", app)))
        {
            _domainAxioms.Add(_ctx.MkGe(realApp, RealNumeral(DecimalRange.Min)));
            _domainAxioms.Add(_ctx.MkLe(realApp, RealNumeral(DecimalRange.Max)));
            NoteDecimalInput(realApp);
        }

        // A field of refined-alias type carries its alias chain's `check`
        // clauses the same way (#946). A `forall` binding of that type gets
        // them from SmtEncoder (#458); a projection is built here, so this is
        // the one place that sees it. Marked seen BEFORE encoding: a check
        // that reads a same-typed member of `value` would otherwise recurse.
        if (_domainAxiomSeen.Add(("alias", app)))
        {
            var checks = aliasChecks;
            if (checks.Count > 0)
            {
                var valueEnv = new Dictionary<string, Expr>(StringComparer.Ordinal) { ["value"] = app };
                // A field's alias `check` states the field's DOMAIN, the third
                // position the rule reaches (§6.9.3). Its own arithmetic is
                // therefore assumed in range rather than proved: no `Box` a run
                // can build holds a value the check cannot be evaluated on, so
                // proving it refuses a claim over values that do not exist.
                //
                // The OUTER path is suspended for the encoding, and the reason
                // is that the axiom is recorded once for every path. A guard
                // taken from the branch that happened to read the field first
                // would leave the same term unproved on every other branch. A
                // guard the CHECK's own `&&`/`||` pushes is different — it says
                // which values the check evaluates that term for, and dropping
                // it would assume a fact the check does not establish, over
                // values the other operand admits.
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


    // Member names whose built-in projection denotes a length / cardinality and
    // is therefore never negative. Matched only on the heuristic-fallback path,
    // so a user-declared shape field that happens to share one of these names
    // (resolved to its declared type) is unaffected.
    private static bool IsSizeProjection(string memberName) =>
        memberName is "Length" or "count" or "Count" or "size" or "Size";

    private (Sort Sort, bool NonNegative, IntWidth Width, string? BaseType) ResolveProjectionRange(
        string declaringType, string memberName)
    {
        // Prefer the declared field type. `declaringType` is the receiver's
        // alias-collapsed Trulic type; SmtTypeMapping maps the field's base
        // type to the matching Z3 sort (Integer→Int, Decimal→Real, …). A
        // resolved field carries no domain axiom — a user field named
        // `Count: Integer` is an ordinary integer and may legitimately be
        // negative.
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

        // No type context: fall back to the name heuristic. Members named like
        // value projections are Real; everything else stays Integer to keep
        // the direct-encoder corpus (module VCs) stable. A built-in size
        // projection carries a non-negativity axiom (#500). Width is Unset —
        // an untyped integer projection defaults to the 64-bit Integer bound.
        return memberName switch
        {
            "Total" or "Amount" or "Value" => (_ctx.RealSort, NonNegative: false, IntWidth.Unset, null),
            _ => (_ctx.IntSort, IsSizeProjection(memberName), IntWidth.Unset, null),
        };
    }

    /// <summary>Runtime integer width for a Trulic base type name (ADR-0009);
    /// <see cref="IntWidth.Unset"/> for non-integer types.</summary>
    public static IntWidth WidthForBaseType(string baseTypeName) => baseTypeName switch
    {
        "Integer" => IntWidth.Bits64,
        _ => IntWidth.Unset,
    };

    private ArithExpr ToArith(Expr e)
    {
        if (e is ArithExpr a) return a;

        // `LocalDateTime` reaches here as its own sort because #831 took the name
        // off the Int sort. That is a TIER BOUNDARY this PR created, not a
        // construct the encoder failed to read, so it refuses with the author's
        // type name — the same answer `Ite` gives for the same cause. Every
        // other name keeps its previous answer; see `IsTierDecline`.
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

    // Recogniser and payload-accessor functions per (subject sort, union,
    // variant). Cached so two arms over one union — and two matches over one
    // subject — read the SAME function: a second `is_Circle` would let the
    // solver answer differently in two places about one value.
    private readonly Dictionary<(uint Sort, string Union, string Variant), FuncDecl> _recognisers = new();
    private readonly Dictionary<(uint Sort, string Union, string Variant, string Field), FuncDecl> _payloadAccessors = new();

    private const string UnmatchedPrefix = "__match_unmatched_";

    // Serial for the constant a match falls through to. Named per match so two
    // matches never share one, which would relate two unrelated fall-throughs.
    private int _unmatchedSerial;

    /// <summary>
    /// Encode a <c>match</c> as a conditional chain over the arms.
    /// </summary>
    /// <remarks>
    /// <para>The subject is encoded ONCE and every arm reads that term, so an
    /// arm's predicate and an arm's payload accessor speak about one value. The
    /// arms fold right-to-left into <c>ite(pattern ∧ guard, body, rest)</c>,
    /// which is first-match semantics: arm <c>i</c> is reached only where no
    /// earlier arm matched, exactly as the emitted <c>switch</c> runs.</para>
    /// <para>A union subject stays on the UNINTERPRETED family: this widens
    /// what the encoder can READ off a union, not how it compares two of them
    /// (ADR-0028's warning applied to datatypes). Equality reads the same
    /// functions: two values are equal exactly when the same recogniser holds
    /// of both and each payload field is equal by its declared equality
    /// (<see cref="VariantEquality"/>, #744). Each variant gets an uninterpreted recogniser
    /// <c>is_U_V(subject)</c>, and each payload field an uninterpreted accessor
    /// <c>U_V_Field(subject)</c>. Two axioms are recorded for the subject:
    /// EXCLUSIVITY (no two recognisers hold) and EXHAUSTIVENESS (some recogniser
    /// holds), over the EFFECTIVE variant list the binder answers with.</para>
    /// <para><b>Both axioms are soundness, not precision.</b> The existential VC
    /// a <c>check</c> clause discharges asks whether SOME value satisfies the
    /// checks, so every model the encoding admits is a value the type is claimed
    /// to have. Without exhaustiveness the solver may set every recogniser false;
    /// the match then falls through to the unconstrained constant below, which it
    /// picks freely, and an uninhabited type reports INHABITED. Without
    /// exclusivity it may set two recognisers at once — a value no union has —
    /// and report inhabited on it. The chain's fall-through constant is what
    /// makes the first of those reachable, so it is minted only where the arms
    /// close the subject's domain: <c>MatchArmSubsumption.ClosedByUnguardedArms</c>
    /// answers that, and a match it does not close refuses rather than invent a
    /// value for the unmatched case.</para>
    /// <para>Nested patterns, and any pattern form not listed in
    /// <see cref="PatternPredicate"/>, refuse with the form named.</para>
    /// </remarks>
    private Expr EncodeMatch(MatchExpr match, IReadOnlyDictionary<string, Expr> env)
    {
        RefuseHandlingForm(match);
        var subject = Encode(match.Subject, env);

        var union = UnionNamedByArms(match);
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

        // The compiler's own answer to "what closes a match" (#601). Asking it
        // keeps this tier, the emitter's dead-arm drop and TRULIC2097 reasoning
        // over one definition, and it is what lets the fall-through constant
        // below be unreachable rather than free.
        //
        // TRULIC2097 already refuses an open match, so no analysis-clean module
        // reaches this line. It stays because the discharge must be a sound
        // function of the match ON ITS OWN: the constant below is
        // unconstrained, so a caller that ever hands this encoder an open match
        // has to get a refusal rather than a free value.
        // `MatchEncodingTests.ArmsThatDoNotCloseTheDomain_Refuse` drives it.
        if (!MatchArmSubsumption.ClosedByUnguardedArms(
                match,
                variants is null ? null : variants.Select(v => v.Name).ToList(),
                match.SubjectIsBoolean,
                subjectDomain: match.CoverageDomain as MatchArmSubsumption.CoverageDomain,
                analysis: PatternAnalysis?.AnalysisOwning(match)))
        {
            throw new EncoderUnknownException(
                "match arms do not close the subject's domain, so the value of an unmatched "
                + "subject is not encoded by the SMT expression encoder");
        }

        var conditions = new List<BoolExpr>(match.Arms.Count);
        var bodies = new List<Expr>(match.Arms.Count);
        var unmatchedSoFar = new List<BoolExpr>(match.Arms.Count);
        // The lines of the conditions that decide which arm is reached: an
        // arm's pattern (unless it matches every subject) and its guard.
        var conditionLines = new List<int>(match.Arms.Count);

        for (var armIndex = 0; armIndex < match.Arms.Count; armIndex++)
        {
            var arm = match.Arms[armIndex];
            var bindings = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var pattern = PatternPredicate(arm.Pattern, subject, bindings);
            var armEnv = bindings.Count == 0 ? env : ChildEnvironment(env, bindings);

            // The arm is reached only where no earlier arm matched. Its guard
            // runs only where the pattern also holds, and its body only where
            // the guard holds too, so each is encoded under its own condition:
            // an overflow in an arm the subject never reaches cannot refuse a
            // real proof (ADR-0009), and a callee's check or a landing in the
            // body is a fact only where the body runs.
            var reached = Conjoin(unmatchedSoFar, pattern);
            if (!pattern.IsTrue) conditionLines.Add(arm.Location.Line);
            var reachedLines = conditionLines.ToArray();
            PushPathGuard(reached, reachedLines);
            BoolExpr? guard = null;
            var leaves = arm.Guard is not null && OutcomeEntered is not null
                ? ExpressionEmitter.GuardLeaves(arm.Guard)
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

        // The value of a subject no arm matched. The closer above has
        // established that the arms cover the domain, so every model puts some
        // condition true and this constant is unreachable; it exists because Z3
        // needs a total term, not because the match has a default.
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

    /// <summary>
    /// The condition under which SOME arm of a match covers the subject: the
    /// disjunction of (pattern &#8743; guard) over every arm. Records the
    /// subject's variant axioms on the way, so a caller that negates this is
    /// searching a domain the union really has.
    /// </summary>
    /// <remarks>
    /// <para>The module-VC match-exhaustiveness tier asks a different question
    /// from <see cref="EncodeMatch"/> — "is any value covered by no arm",
    /// rather than "what value does this match yield" — but the two must agree
    /// about what an ARM covers, or a match could discharge as exhaustive and
    /// then yield the wrong branch. <see cref="PatternPredicate"/> is that one
    /// answer, and this method is how the other tier reaches it (#897).</para>
    /// <para>First-match order is deliberately absent. Coverage is "some arm
    /// matches", and an earlier arm shadowing a later one changes which arm
    /// runs, never whether one does. The value-producing encoder needs the
    /// order and carries it there.</para>
    /// <para><paramref name="subjectUnion"/> is the union the SUBJECT's
    /// declared type names, which is what makes a Verified exhaustiveness a
    /// promise about the EFFECTIVE constructor set rather than about the set
    /// the arms happen to mention. Arms naming a different union are refused
    /// rather than merged: two exhaustiveness axioms over one term would
    /// contradict, and a contradiction discharges every coverage question
    /// vacuously.</para>
    /// </remarks>
    internal BoolExpr ArmCoverage(
        MatchExpr match,
        Expr subject,
        IReadOnlyDictionary<string, Expr> env,
        string? subjectUnion,
        IReadOnlyList<EffectiveVariant>? subjectVariants)
    {
        ArgumentNullException.ThrowIfNull(match);
        RefuseHandlingForm(match);

        // Read the arms BEFORE recording anything. A mismatch refuses, and a
        // refusal that had already written axioms would leave the encoder
        // carrying facts about a discharge that did not happen.
        var named = UnionNamedByArms(match);
        if (named is not null
            && subjectUnion is not null
            && !string.Equals(named, subjectUnion, StringComparison.Ordinal))
        {
            throw new EncoderUnknownException(
                $"match arms name `{named}` while the subject is a `{subjectUnion}`, so the "
                + "subject's domain is not encoded by the SMT expression encoder");
        }

        // The mismatch check is skipped when the SUBJECT names no union — an
        // integer or Decimal with variant arms. That shape is unreachable in an
        // analysis-clean module, because such an arm does not type against such
        // a subject, and it is the conservative direction if it ever were: the
        // recognisers would be minted with no exhaustiveness axiom, so the
        // solver could put every one of them false and report a gap. A false
        // `Failed`, never a false `Verified`.
        if (subjectUnion is not null && subjectVariants is not null)
            RecordVariantAxioms(subject, subjectUnion, subjectVariants);

        var disjuncts = new List<BoolExpr>(match.Arms.Count);
        foreach (var arm in match.Arms)
        {
            var bindings = new Dictionary<string, Expr>(StringComparer.Ordinal);
            var pattern = PatternPredicate(arm.Pattern, subject, bindings);
            if (arm.Guard is null)
            {
                disjuncts.Add(pattern);
                continue;
            }

            // A guard runs only where its pattern holds, so its own obligations
            // are discharged under that condition (ADR-0009) — an overflow in a
            // guard the subject never reaches must not refuse the coverage
            // question.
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

    /// <summary>
    /// The variant a model gives the subject, or null when the model names
    /// none.
    /// </summary>
    /// <remarks>
    /// Read through the same recognisers the axioms constrain, so the name a
    /// counter-example reports is the one the formula was written over. A model
    /// that names none can only come from a subject no axiom reached, which is
    /// why the caller treats null as "no variant to name" rather than as a
    /// defect.
    /// </remarks>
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

    /// <summary>
    /// What a counter-example shows of <paramref name="variant"/> when a
    /// union input <paramref name="subject"/> is that case (#1241, D8): each
    /// payload field of an inline case, by name; each declared field of the
    /// shape or entity a type case holds, by name; or, for a type case over
    /// any other type, the held value itself, with no name. A reading this
    /// tier cannot encode is left out, and the case is then shown with what
    /// remains. The terms are read off the input as a match arm reads them,
    /// so the facts their declared types carry are the ones a match assumes.
    /// </summary>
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
            catch (EncoderUnknownException)
            {
                // Left out: the counter-example shows the case without it.
            }
        }
    }

    /// <summary>The expression an arm yields. An arm body parses to a statement
    /// wrapper; a block-bodied arm is a statement sequence this tier does not
    /// lower to a value.</summary>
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
        // Lexical scoping, the same shape the proof tier uses for a call: the
        // arm's bindings shadow the enclosing scope for this arm only, and the
        // outer environment is left untouched for the arms beside it. An arm
        // binder legally reuses an enclosing name (#596), so copying the outer
        // scope and overwriting is the behaviour, not an accident.
        var child = new Dictionary<string, Expr>(outer, StringComparer.Ordinal);
        foreach (var binding in bindings) child[binding.Key] = binding.Value;
        return child;
    }

    /// <summary>
    /// Refuses the handling form (language reference §4.2), a <c>match</c> over
    /// a rejecting call. Its subject is the call's outcome, which has no sort
    /// here, and its arms are kinds of the error union and one binding of the
    /// success value. Read as an ordinary match, a kind arm would test the
    /// success value and the binding would refuse as an unknown pattern.
    /// </summary>
    internal static void RefuseHandlingForm(MatchExpr match)
    {
        if (RejectionSites.HandlingOf(match) is { } handling)
            throw new EncoderUnknownException(HandlingFormRefusal(handling));
    }

    private static string HandlingFormRefusal(RejectionHandling handling) =>
        $"match over `{handling.Errors.Name}` kinds and a success value of type `{handling.Success.Name}` "
        + "(a match over a rejecting call) is not encoded by the SMT expression encoder: the "
        + "subject is the call's outcome, which this tier has no sort for";

    /// <summary>
    /// The union a match's arms name, or null when no arm carries a variant
    /// pattern. Two unions in one match is a program this tier cannot read, so
    /// it refuses rather than pick one.
    /// </summary>
    private static string? UnionNamedByArms(MatchExpr match)
    {
        string? union = null;
        foreach (var arm in match.Arms)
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

    /// <summary>
    /// The owner-qualified variant a pattern names, with its payload sub-patterns.
    /// </summary>
    /// <remarks>
    /// The spelling is the one <c>UfcsRewriter</c> produces once it has typed
    /// the subject: <c>Union.Variants.Variant</c>, optionally module-qualified.
    /// Reading the QUALIFIED form is what makes the union name a fact the binder
    /// supplied rather than a guess from the bare variant name, which several
    /// unions may share.
    /// </remarks>
    private static bool TryReadVariantPattern(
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

    /// <summary>Whether <paramref name="subject"/> matches
    /// <paramref name="pattern"/>, as a <c>match</c> arm reads it; the names the
    /// pattern binds are not returned. Throws
    /// <see cref="EncoderUnknownException"/> for a pattern this tier does not
    /// state. The landing proof gate (#751) reads an arm's recorded pattern
    /// through it, so the gate and the arm agree on what the arm covers.</summary>
    internal BoolExpr SubjectMatches(AstNode pattern, Expr subject) =>
        PatternPredicate(pattern, subject, new Dictionary<string, Expr>(StringComparer.Ordinal));

    /// <summary>
    /// The condition under which an arm's pattern matches, binding any payload
    /// names the pattern introduces.
    /// </summary>
    /// <remarks>
    /// Five forms are encoded: the wildcard, a literal, a bare variant, a
    /// variant with payload bindings in either spelling, and a field pattern
    /// over a built-in scalar, whose fields read the member as its member
    /// access does. A payload sub-pattern
    /// that is itself a pattern — a nested variant, a literal inside a payload —
    /// is NOT encoded: matching it needs a recogniser over the payload's own
    /// sort, which this tier does not mint, so it refuses with the form named
    /// rather than dropping the condition and matching too often.
    /// </remarks>
    private BoolExpr PatternPredicate(
        AstNode pattern, Expr subject, Dictionary<string, Expr> bindings)
    {
        if (ExpressionTypes.IsWildcard(pattern)) return _ctx.MkTrue();

        // A case that binds, or a name at the top (the wildcard case): the
        // name is the subject the case matches (#1241, D16).
        if (pattern is BindingPattern binding)
        {
            var matched = PatternPredicate(binding.Case, subject, bindings);
            bindings[binding.Name.Name] =
                TryReadVariantPattern(binding.Case, out var caseOwner, out var caseName, out _)
                    ? WholeCaseBinding(subject, caseOwner, caseName)
                    : subject;
            return matched;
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

        // A field over a built-in scalar reads its member as `subject.member`
        // does, and refuses where that read refuses (#1249).
        if (PatternAnalysis?.AnalysisOwning(pattern) is { } analysis
            && analysis.Typed.ScalarPatternOf(pattern) is not null)
        {
            var fields = new List<BoolExpr>();
            foreach (var field in ((ConstructExpr)pattern).Assignments)
            {
                if (ExpressionTypes.IsWildcard(field.Value)) continue;
                var member = EncodeProjection(subject, field.Path[^1]);
                if (field.Value is IdentifierExpr binder && ExpressionTypes.IsBinder(binder))
                    bindings[binder.Name] = member;
                else
                    fields.Add(PatternPredicate(field.Value, member, bindings));
            }
            return fields.Count == 0 ? _ctx.MkTrue() : _ctx.MkAnd(fields);
        }

        throw new EncoderUnknownException(
            $"match arm pattern `{pattern.GetType().Name}` is not encoded by the SMT expression encoder");
    }

    /// <summary>
    /// What a transition's fact head or source binds over
    /// <paramref name="subject"/>, a value known to be the case
    /// <paramref name="caseName"/> of <paramref name="union"/> (#744; Codex
    /// 4398829154). <paramref name="whole"/>, the name of the whole value,
    /// reads what a <c>match</c> arm's does (<see cref="PatternPredicate"/>):
    /// the value a type case holds, or the union value of an inline case.
    /// A type case's payload is its held value's fields, as an arm's is
    /// (<see cref="BindPayload"/>). An inline case's payload binder reads
    /// the case's payload accessor, the term a whole binding's
    /// <c>.Field</c> and a <c>match</c> over it read too
    /// (<see cref="CasePayloadRead"/>), so two members of one fact that bind
    /// it whole, by position or through a match read one amount (Codex
    /// 4396674802, 4421475692). The patterns are written unqualified, so the
    /// caller names the case and asserts it. A null
    /// <paramref name="caseName"/> is the wildcard case: the name is the
    /// subject.
    /// </summary>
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
            if (field is not null && slot is IdentifierExpr binder && !ExpressionTypes.IsWildcard(binder))
                bindings[binder.Name] = BindPayloadField(subject, union, caseName, field);
        }
    }

    /// <summary>The value a name bound to a whole case reads: a type case
    /// binds the value it holds, not the union (#1241, D8); an inline case,
    /// the union value.</summary>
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

        // A type case destructures through the fields of the type it holds
        // (#1241, D8): `Card { Number: n }` reads `Number` of the card.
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
                if (ExpressionTypes.IsWildcard(named.Value)) continue;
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
            // A named spelling says which field it takes; a positional one takes
            // the field at its own index. Both resolve to a FIELD NAME, so the
            // two spellings of one field reach the same accessor and the solver
            // cannot answer differently about them.
            var (fieldName, slot) = payload[i] switch
            {
                FieldAssignment { Path.Count: 1 } named => (named.Path[0], named.Value),
                _ when i < fields.Count => (fields[i], payload[i]),
                _ => throw new EncoderUnknownException(
                    $"match arm destructures `{union}.{variant}` past its payload, so the binding "
                    + "names no field and is not encoded by the SMT expression encoder"),
            };

            if (ExpressionTypes.IsWildcard(slot)) continue;
            if (slot is not IdentifierExpr binder)
            {
                throw new EncoderUnknownException(
                    $"match arm payload pattern `{slot.GetType().Name}` is not encoded by the "
                    + "SMT expression encoder");
            }

            bindings[binder.Name] = BindPayloadField(subject, union, variant, fieldName);
        }
    }

    /// <summary>
    /// <paramref name="memberName"/> read off a value of the union
    /// <paramref name="receiverBase"/> names, where an inline case declares
    /// it as a payload field: the case's payload accessor
    /// (<see cref="BindPayloadField"/>), the one term every reading of that
    /// payload reaches (#744; Codex 4421475692). A field projection of its
    /// own (<c>Field_Amount</c>) beside the accessor a <c>match</c> reads
    /// (<c>Ev_Captured_Amount</c>) left the solver free to answer the two
    /// differently, so a guard read both ways could hold one way and fail
    /// the other. Where several cases declare the field, the read is the
    /// accessor of the case the value is in. Cases that give it different
    /// sorts are refused rather than read through one of them. Null where
    /// the receiver is no union or no inline case declares the member.
    /// </summary>
    private Expr? CasePayloadRead(Expr obj, string receiverBase, string memberName)
    {
        if (_variants?.VariantsOf(receiverBase) is not { Count: > 0 } variants)
            return null;
        var owners = variants
            .Where(v => v.Holds is null && v.PayloadFields.Contains(memberName, StringComparer.Ordinal))
            .ToList();
        // A payload whose declared type has no sort here (a union's own
        // type parameter) is read as before; its accessor refuses, so a
        // match or a head over it refuses rather than meeting this read.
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

    /// <summary>
    /// The term a payload binding reads, carrying the facts its DECLARED type
    /// implies.
    /// </summary>
    /// <remarks>
    /// A payload accessor is a projection: an uninterpreted function of an
    /// opaque value whose range the declared type fixes. So it goes through
    /// <see cref="RecordProjectionDomain"/>, the one owner of what such an
    /// application carries. Minting it without that recording let a payload of
    /// refined-alias type range over its whole base sort, and a `check` that
    /// excludes every value the alias admits reported its type INHABITED.
    /// </remarks>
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
        // As a field's range (EncodeProjection), a payload's is assumed only
        // of an input's.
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
            // A payload field is a declared field, never a built-in size
            // projection, so it carries no non-negativity of its own.
            nonNegative: false,
            _variants.PayloadAliasChecks(union, variant, field)
                ?? throw new EncoderUnknownException(
                    $"the alias checks of `{union}.{variant}.{field}` do not read in this module"));
    }

    /// <summary>
    /// The value a type case of <paramref name="union"/> holds (#1241, D8):
    /// an accessor from the union's sort to the case type's, the inverse of
    /// the case's constructor (<see cref="ConstructCase"/>).
    /// </summary>
    /// <remarks>
    /// The held value is a payload like any other, so it carries the facts
    /// its declared type implies the way <see cref="BindPayloadField"/>'s
    /// read does, through <see cref="RecordProjectionDomain"/>: its width,
    /// and the <c>check</c> clauses of a refined alias it holds. Held by an
    /// input it is an input, so the fields read off it, and the case values
    /// of a union it is, carry theirs in turn. Minting it bare let the case
    /// <c>Positive</c> of <c>union Only(Positive)</c> range over every
    /// integer, and a check no positive value meets reported its type
    /// INHABITED. Held by a value the body computed, it is what the
    /// computation put there (<see cref="ConstructCase"/>), and assumes
    /// nothing.
    /// </remarks>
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

    /// <summary>
    /// A value of a case type at a slot of the union that lists it (#1241,
    /// D8): the case's constructor applied to the value. A type case is a
    /// constructor of the union's sort, so the term is that case, holds the
    /// value, and is no other case: its recogniser holds, its accessor gives
    /// the value back, and the union's exhaustiveness and exclusivity axioms
    /// cover it as they cover a subject.
    /// </summary>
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

    /// <summary>
    /// A value of an inline case with a payload (#744), in either spelling
    /// (<see cref="PayloadCaseConstruction"/>): the case's constructor of the
    /// union's sort over the field values in field order. As a type case's
    /// (<see cref="ConstructCase"/>), the term is that case, and is no other
    /// case: its recogniser holds, each payload accessor gives its value back,
    /// and the union's exhaustiveness and exclusivity axioms cover it. Each
    /// value is encoded at its field's declared type, and an arithmetic one
    /// must fit that type, as a <c>with</c> update must. A field this tier
    /// cannot give a sort refuses, so the sampler answers the claim.
    /// </summary>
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

    /// <summary>
    /// <c>value == U.V</c> for a payload-free variant <c>V</c> of a union
    /// <c>U</c> this tier has the effective variants of, where <c>value</c>
    /// encodes as a term of <c>U</c>: the recogniser of <c>V</c> over the term.
    /// Null when the comparison is not that shape, so it encodes as before.
    /// </summary>
    private BoolExpr? TryEncodeVariantTest(BinaryExpr b, IReadOnlyDictionary<string, Expr> env)
    {
        foreach (var (value, named) in new[] { (b.Left, b.Right), (b.Right, b.Left) })
        {
            if (named is not QualifiedIdentifierExpr { Parts.Count: >= 2 } q || env.ContainsKey(q.Parts[0]))
                continue;
            var variant = q.Parts[^1];
            var union = q.Parts.Count >= 3 && q.Parts[^2] == "Variants" ? q.Parts[^3] : q.Parts[^2];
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

    /// <summary>
    /// A field type a built case or record does not encode (#744; recheck R5
    /// of d6450973): a container, whose value this tier has no scalar sort
    /// for. Before cases and records were built here the whole construction
    /// refused; it still does, so the sampler answers the claim.
    /// </summary>
    private static bool HasNoScalarSort(string baseType) =>
        baseType is "Option" or "List" or "Map" or "Set";

    /// <summary>
    /// A field value of a built case or record. A form this encoder does not
    /// know refuses the construction, naming the field, rather than leaving
    /// the claim undischarged: the construction refused as a whole before it
    /// was encoded, and the sampler answered (#744; recheck R5 of d6450973).
    /// </summary>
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

    /// <summary>
    /// A shape's or an entity's record literal (<c>Room { Count: 0, State:
    /// Free }</c>, #744): a fresh value of the record's sort whose every
    /// declared field reads the literal's value, each encoded at the field's
    /// declared type, the projections a member access reads. A literal that
    /// leaves a field to its default, a nested path, or a field whose type
    /// does not resolve refuses with the reason, so the sampler answers.
    /// </summary>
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

    // Serial for the record a `with` builds. Named per occurrence, so two
    // updates never share one value.
    private int _withSerial;

    // The constants this encoder mints for a value the body computes: a
    // `with`'s record and a `match`'s unmatched value. Every other
    // constant is a free input of the question asked.
    private readonly HashSet<Expr> _computed = new();

    // The reads already found to be inputs' (IsInput).
    private readonly HashSet<Expr> _inputs = new();

    /// <summary>
    /// Whether <paramref name="term"/> is an INPUT, the only kind of value
    /// whose declared range is assumed (#744): a free constant the question
    /// quantifies over (a parameter, a <c>forall</c> binding, a generator's
    /// input) that this encoder did not mint for a computed value, a field
    /// or payload read off an input, or a conditional whose branches are all
    /// inputs. A literal time constant is pinned to its value, so it is one
    /// too. Everything else is computed: a <c>with</c>, a conditional with a
    /// computed branch, a field of a computed record, an inlined call's
    /// result, arithmetic. Its range is not assumed; where the host would
    /// throw on leaving it, the computation records an obligation.
    /// <para>The rule is an allow-list on purpose. A computed value that
    /// reached an assumed range by a route the old deny-list did not name
    /// (a nested field, a conditional, a call) hid a reachable overflow;
    /// here an unnamed route only loses an assumption, which can refuse a
    /// claim but never prove a false one.</para>
    /// </summary>
    private bool IsInput(Expr term)
    {
        if (_inputs.Contains(term)) return true;
        if (_computed.Contains(term)) return false;
        if (term.IsConst && term.FuncDecl.DeclKind == Z3_decl_kind.Z3_OP_UNINTERPRETED)
            return true;
        if (term.IsITE) return IsInput(term.Args[1]) && IsInput(term.Args[2]);
        return false;
    }

    /// <summary>
    /// <c>base with { F: v, … }</c> over a shape or entity: a fresh value of
    /// the record's sort whose every declared field reads the update, or the
    /// base's own field where the update names none (#744). The field reads
    /// are the projections a member access encodes as, so a row comparing the
    /// result field by field, or by its declared equality, reads the same
    /// terms. A nested path or an indexed update refuses with the form named.
    /// </summary>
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
            // The field holds the update only if the update fits it: an
            // obligation under the path that evaluates the update, as an
            // arithmetic result's is (ADR-0009). A field the update leaves
            // keeps the base's value, which is in range already.
            if (update is not null && value is ArithExpr computed && FieldRange(computed, BaseTypeOf(read)) is { } range)
                _overflowObligations.Add(new OverflowObligation(computed, range, CurrentPathGuard()));
        }
        return result;
    }

    /// <summary>The runtime range a field of <paramref name="baseTypeName"/>
    /// holds, as <see cref="RecordProjectionDomain"/> assumes it of a field
    /// read off an input: a timeline's host domain, the <c>Decimal</c> value
    /// bound, or an integer width. Null for a type with no such bound.</summary>
    private static RuntimeRange? FieldRange(ArithExpr term, string? baseTypeName)
    {
        if (baseTypeName is null) return null;
        if (term.IsReal)
            return SmtTypeMapping.DecimalDomain(baseTypeName) is not null ? DecimalRange : null;
        if (SmtTypeMapping.TemporalDomain(baseTypeName) is not null)
            return RangeFor(IntWidth.Bits64, baseTypeName);
        return WidthForBaseType(baseTypeName) is var width && width != IntWidth.Unset ? RangeFor(width) : null;
    }

    /// <summary>The term a member read off <paramref name="obj"/> encodes as.</summary>
    internal Expr Project(Expr obj, string memberName) => EncodeProjection(obj, memberName);

    /// <summary>How many field reads off an input the encoding has made; a
    /// mark that <see cref="FieldsReadOff"/> reads from.</summary>
    internal int InputFieldReadCount => _inputFieldReads.Count;

    /// <summary>A field read off an input: its name, the term, and, when the
    /// claim reads fields off it in turn, its type and those reads.</summary>
    internal sealed record FieldRead(string Name, Expr Value, string? Type, IReadOnlyList<FieldRead> Fields);

    /// <summary>
    /// The fields the encoding read off <paramref name="receiver"/> since
    /// <paramref name="since"/>, nested reads under the field they are read
    /// off, in the receiver type's declared order (#1241). A counter-example
    /// shows an input by these values rather than by the solver's own
    /// <c>Field_…</c> functions, which name no input.
    /// </summary>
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
                // Three levels reach every record the repository nests, as
                // the record witness reads them.
                var (type, nested) = depth < 2 ? ReadsOff(r.Read.Id, since, depth + 1) : (null, []);
                return new FieldRead(r.Member, r.Read, type, nested);
            })
            .ToList();
        return (receiverType, fields);
    }

    /// <summary>The prefix of the constant a payload-free variant value
    /// encodes as; the encoder minted it, so a counter-example leaves it out.</summary>
    internal const string VariantValuePrefix = "__variant_";

    /// <summary>
    /// Whether a model symbol is one this encoder minted for its own reading
    /// of a union (a variant value, a recogniser, a payload accessor, a case
    /// constructor, a match's fall-through) or of a record (a field
    /// projection) rather than an input of the claim.
    /// </summary>
    internal bool IsMintedSymbol(string name) =>
        name.StartsWith(VariantValuePrefix, StringComparison.Ordinal)
        || name.StartsWith(UnmatchedPrefix, StringComparison.Ordinal)
        || name.StartsWith(WithPrefix, StringComparison.Ordinal)
        || name.StartsWith(RecordPrefix, StringComparison.Ordinal)
        || _recognisers.Values.Any(f => string.Equals(f.Name.ToString(), name, StringComparison.Ordinal))
        || _payloadAccessors.Values.Any(f => string.Equals(f.Name.ToString(), name, StringComparison.Ordinal))
        || _caseConstructors.Values.Any(f => string.Equals(f.Name.ToString(), name, StringComparison.Ordinal))
        || _projections.Values.Any(f => string.Equals(f.Name.ToString(), name, StringComparison.Ordinal));

    /// <summary>
    /// A payload-free variant named as a value (<c>Status.Paid</c>, or the
    /// <c>Status.Variants.Paid</c> spelling a pattern takes): one constant of
    /// the union's sort whose recogniser holds, with the union's variant
    /// axioms. Every value of that variant is that value, because the variant
    /// carries nothing to tell two apart (§3.7.5). Null when the name is not
    /// such a variant of a union this tier has the effective variants of, so
    /// the caller refuses as before (#744).
    /// </summary>
    private Expr? TryEncodeVariantValue(QualifiedIdentifierExpr q)
    {
        if (q.Parts.Count < 2) return null;
        var variant = q.Parts[^1];
        var union = q.Parts.Count >= 3 && q.Parts[^2] == "Variants" ? q.Parts[^3] : q.Parts[^2];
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

    /// <summary>
    /// Equality over a union (§3.7.5): the two values are the same variant,
    /// one recogniser holding over both, each payload field of that variant
    /// equal under its declared equality (#744), and where that variant is a
    /// type case (#1241, D8) the values it holds are equal under their own
    /// type's declared equality. A type case is not payload-free, so reading only the
    /// recognisers would make any two values of <c>union U(Integer)</c>
    /// equal. A held type whose equality this tier cannot state refuses
    /// through <see cref="Equate"/>. Over a union with a payload-bearing
    /// variant, a comparison with a payload-free variant named as a value
    /// (<c>== Paid</c>) is that variant's recogniser over the other side,
    /// since every value of the variant is that value (#744). A field whose
    /// type this tier cannot pin, a union that holds itself, and a field
    /// whose equality it cannot state refuse with the reason.
    /// </summary>
    private BoolExpr? VariantEquality(
        Expr left, Expr right, string union, string? path, HashSet<string>? visiting, ref int budget)
    {
        if (_variants?.VariantsOf(union) is not { Count: > 0 } variants)
        {
            return null;
        }
        // Over a union with a payload state, a side that names a payload-free
        // variant reads as that variant's recogniser over the other side.
        // Any other pair compares case by case, each payload field by its
        // declared equality, as a held value is (#744).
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

    /// <summary>The payload-free variant <paramref name="term"/> is the
    /// value of (<see cref="TryEncodeVariantValue"/>), or null.</summary>
    private static string? PayloadFreeVariantValue(
        Expr term, string union, IReadOnlyList<EffectiveVariant> variants)
    {
        if (!term.IsConst) return null;
        var name = term.FuncDecl.Name.ToString();
        return variants.FirstOrDefault(v => v.IsPayloadFree
            && string.Equals(name, $"{VariantValuePrefix}{union}_{v.Name}", StringComparison.Ordinal))?.Name;
    }

    /// <summary>Constrain a union-typed input to be exactly one of its
    /// effective variants, as a matched subject is (#744 guarded chains).</summary>
    internal void AssertVariantDomain(Expr subject, string union, IReadOnlyList<EffectiveVariant> variants) =>
        RecordVariantAxioms(subject, union, variants);

    /// <summary>
    /// Record the two facts that make the recognisers describe a union value
    /// rather than an arbitrary tuple of booleans.
    /// </summary>
    /// <remarks>
    /// Recorded as DOMAIN AXIOMS (#500), so every discharging caller conjoins
    /// them with the formula it builds — the same seam a <c>.Length</c>
    /// projection's non-negativity travels through. Recorded once per (subject
    /// term, union): two matches over one subject share the recognisers, so a
    /// second copy would say nothing new.
    /// </remarks>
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

        // Exclusivity: it is not two of them. Pairwise rather than a cardinality
        // constraint, because the lists here are short and a pairwise clause is
        // the one a reader of the model can check by hand.
        for (var i = 0; i < recognisers.Length; i++)
        {
            for (var j = i + 1; j < recognisers.Length; j++)
            {
                _domainAxioms.Add((BoolExpr)_ctx.MkNot(_ctx.MkAnd(recognisers[i], recognisers[j])));
            }
        }
    }

}
