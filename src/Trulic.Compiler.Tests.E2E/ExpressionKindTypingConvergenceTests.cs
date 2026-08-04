using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The convergence gate for <c>UfcsRewriter.TryResolveExprType</c> — the one
/// resolver that types a <c>match</c> subject, a <c>let</c> value and a UFCS
/// receiver (#602 review round 16).
/// <para>
/// That resolver <b>enumerates</b> the expression kinds it can type, and four
/// consecutive review rounds each found a different kind it did not: a
/// <c>let</c>-bound subject, a UFCS call, a nested aggregate hop, and finally an
/// indexed element. Every round fixed the kind in front of it and left the rest
/// of an enumeration nobody had written down. Declining is legitimate — the
/// repo's "determine positively, or decline" rule — but declining <b>by
/// omission</b> is not, because an omission is indistinguishable from an
/// oversight and its symptom is a broken emit rather than a diagnostic.
/// </para>
/// <para>
/// So the axis is DERIVED, not listed: the expression kinds are read out of
/// <c>ExpressionEmitter.Emit</c>'s IL — every node kind the emitter lowers as a
/// C# expression is a node kind that can be a subject — and each one must be
/// classified here as <c>typed</c> or <c>declined</c> with a reason. Teaching
/// the emitter a new expression kind fails this gate until the resolver is
/// taught it too, or the decline is written down.
/// </para>
/// <para>
/// The evidence is emit → Roslyn, never the annotation:
/// <c>MatchExpr.SubjectIsBoolean == false</c> means "not determined", so
/// asserting it cannot tell "correctly declined" from "failed to resolve, and
/// the emitted switch is broken". Only the C# compiler can. Every probe below
/// is a legal Trulic program whose exact classification is pinned.
/// </para>
/// </summary>
public class ExpressionKindTypingConvergenceTests
{
    /// <param name="Classification">
    /// <c>typed</c> — the resolver has a case for this kind, and the probe is a
    /// program whose emit depends on it. <c>declined</c> — the resolver returns
    /// <see langword="null"/>, and <paramref name="Reason"/> says why that is
    /// safe.
    /// </param>
    /// <param name="Probe">
    /// A legal Trulic program that puts a node of this kind on the path from a
    /// <c>match</c> subject, or — for the kinds the grammar cannot put there —
    /// the closest spelling, expected to fail parsing.
    /// </param>
    /// <param name="Expected">
    /// The exact classification: <c>clean</c>, <c>not-spellable</c>, or a
    /// violation with its full Roslyn code set. Codes are matched as a SET, so a
    /// cell that gains or loses a failure mode drifts visibly.
    /// </param>
    /// <param name="Binding">
    /// The BINDING axis (#602 review round 17). A probe whose subject contains a
    /// node of this kind in its <b>binding-establishing</b> form — a
    /// <c>match</c> arm destructuring a payload, a decision-table row with a
    /// bound column, a call carrying a lambda — or <see langword="null"/> when
    /// the kind has no such form.
    /// <para>
    /// Round 16's gate proved "is this kind typed" and was SILENT on "typed in
    /// the right scope", which is precisely the hole round 17's P1 fell through:
    /// every arm body was resolved in the ENCLOSING scope, so
    /// <c>match t { Set(enabled) =&gt; enabled, _ =&gt; false }</c> declined and
    /// the surrounding Boolean match lost its annotation — while the round-16
    /// fixture, whose arm bodies were bare literals, stayed green. A fixture
    /// with only simple bodies proves typed-ness and says nothing about scope.
    /// </para>
    /// </param>
    /// <param name="BindingNote">
    /// Why the kind has no binding-establishing form, or what its binding probe
    /// adds over the plain one. Required either way: "this kind cannot bind" is
    /// a claim, and an unstated one is the allow-list-by-omission this whole
    /// class exists to prevent.
    /// </param>
    /// <param name="ClassifiedBy">
    /// <c>resolution</c> — the kind is typed by resolving something (a scope
    /// entry, a declared type, a callee's signature). <c>name</c> — it is typed
    /// from a NAME or a segment shape, which is the classification most likely
    /// to be wrong and the one a passing fixture hides, so it is called out
    /// here and its premise is pinned by a test of its own.
    /// </param>
    private sealed record Coverage(
        string Classification,
        string Reason,
        string Probe,
        string Expected,
        string? Binding = null,
        string BindingNote = "",
        string ClassifiedBy = "resolution");

    private const string Prelude = """
        module App

        shape Settings {
          Enabled: Boolean

          example On {
            Enabled: true
          }

          example Off {
            Enabled: false
          }
        }

        pure Read(s: Settings): Boolean
          verify "reads the field" {
            (Settings.On) == true
            (Settings.Off) == false
          }
        {
          return s.Enabled;
        }

        union Toggle {
          Set(Enabled: Boolean)
          Unset
        }


        """;

    private static string Pick(string signature, string onInput, string offInput, string body) =>
        Prelude
        + $"pure Pick({signature}): Integer\n"
        + "  verify \"smoke\" {\n"
        + $"    ({onInput}) == 1\n"
        + $"    ({offInput}) == 2\n"
        + "  }\n"
        + body;

    private static string Subject(string signature, string onInput, string offInput, string subject) =>
        Pick(signature, onInput, offInput,
            $"{{\n  return match {subject} {{\n    true => 1\n    false => 2\n  }};\n}}\n");

    /// <summary>
    /// Every expression kind <c>ExpressionEmitter.Emit</c> lowers, and what the
    /// resolver does with it. The keys are asserted EQUAL to the derived set in
    /// both directions by
    /// <see cref="EveryExpressionKindTheEmitterLowers_IsTypedOrDeclinedWithAReason"/>,
    /// so neither a missing classification nor a stale one survives.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Coverage> Kinds =
        new Dictionary<string, Coverage>(StringComparer.Ordinal)
        {
            // ---- typed ------------------------------------------------------
            ["LiteralExpr"] = new("typed",
                "a Boolean literal denotes Boolean by the language's own typing rules",
                Subject("", "", "", "true"), "clean",
                Binding: null,
                BindingNote: "a literal is a leaf: it establishes no binding and contains no sub-pattern"),
            ["IdentifierExpr"] = new("typed",
                "a bound name carries its declared type in the scope the walk threads",
                Subject("b: Boolean", "true", "false", "b"), "clean",
                Binding: null,
                BindingNote: "a bare name READS a binding, it never establishes one"),
            ["QualifiedIdentifierExpr"] = new("typed",
                "a dotted path whose head is a bound value, or an aggregate's named example; "
                + "the parser produces this node rather than a member-access chain whenever the "
                + "head is capitalized, so handling only MemberAccessExpr typed one spelling of "
                + "the same path and declined the other (round 16)",
                Subject("Cfg: Settings", "Settings.On", "Settings.Off", "Cfg.Enabled"), "clean",
                Binding: null,
                BindingNote: "a dotted path is a read, like the bare name it generalises"),
            ["BinaryExpr"] = new("typed",
                "a comparison or a logical connective denotes Boolean",
                Subject("n: Integer", "1", "0", "(n > 0)"), "clean",
                Binding: null,
                BindingNote: "an operator application binds nothing; its operands are ordinary expressions"),
            ["UnaryExpr"] = new("typed",
                "a negation denotes Boolean, in both surface spellings CommonEmitter.MapOperator "
                + "accepts — a spelling one of them knows and the other does not is how a "
                + "let-bound predicate would silently lose its type",
                Subject("b: Boolean", "false", "true", "!b"), "clean",
                Binding: null,
                BindingNote: "as BinaryExpr: one operand position, which is an ordinary expression and not a binder"),
            ["CallExpr"] = new("typed",
                "a call resolves to the callee's declared return type, and a Boolean-returning "
                + "INTRINSIC member call to Boolean — the latter never reaches functionsByName, "
                + "because the UFCS lowering refuses reserved intrinsic names (round 16)",
                Subject("s: Settings", "Settings.On", "Settings.Off", "Read(s)"), "clean",
                Binding: Subject("ns: List<Integer>", "[1]", "[0]", "ns.any(n => n > 0)"),
                BindingNote: "a call's ARGUMENT can be a lambda, which binds its parameter. The kind's own "
                    + "typing does not consult that scope — a call types from the callee's signature "
                    + "— and the probe is here so that stays a measured fact rather than an "
                    + "assumption, and so a future change that types a lambda body has the fixture "
                    + "waiting",
                ClassifiedBy: "name"),
            ["MemberAccessExpr"] = new("typed",
                "a field hop, resolved through the declared TypeRef occurrence first so a hop "
                + "through a type the consumer cannot name still types",
                Subject("s: Settings", "Settings.On", "Settings.Off", "s.Enabled"), "clean",
                Binding: null,
                BindingNote: "a field hop is a read; the receiver establishes nothing"),
            ["IndexExpr"] = new("typed",
                "an element read is the collection's element type — the type ARGUMENT, which "
                + "nothing else in this resolver descends into (round 16)",
                Subject("flags: List<Boolean>", "[true]", "[false]", "flags[0]"), "clean",
                Binding: null,
                BindingNote: "a subscript is a read of an element, with no binder position"),
            ["WithExpr"] = new("typed",
                "an immutable update has its base's type; load-bearing one hop up, since a "
                + "`with` result is never itself Boolean",
                Subject("s: Settings", "Settings.On", "Settings.Off",
                    "(s with { Enabled: true }).Enabled"), "clean",
                Binding: null,
                BindingNote: "an update's assignments bind no names — the field paths are writes"),
            ["ConstructExpr"] = new("typed",
                "a construction has its written type; load-bearing one hop up for the same reason "
                + "as WithExpr",
                Subject("s: Settings", "Settings.On", "Settings.Off",
                    "(Settings { Enabled: true }).Enabled"), "clean",
                Binding: null,
                BindingNote: "in EXPRESSION position a construction binds nothing. The same node in PATTERN "
                    + "position is a named destructuring and does bind — that reading belongs to the "
                    + "MatchExpr and TableExpr cells below, whose binding probes exercise it"),
            ["IfExpr"] = new("typed",
                "the one type both branches agree on, or nothing",
                Subject("n: Integer", "1", "0", "(if (n > 0) { true } else { false })"), "clean",
                Binding: null,
                BindingNote: "an if/else narrows the path but binds no name; the branches share one scope"),
            ["MatchExpr"] = new("typed",
                "the one type every ARM BODY agrees on, or nothing — the same join as IfExpr",
                Subject("b: Boolean", "true", "false",
                    "match b {\n    true => true\n    false => false\n  }"), "clean",
                Binding: Subject("t: Toggle", "Toggle.Set(true)", "Toggle.Unset",
                    "match t {\n    Set(enabled) => enabled\n    _ => false\n  }"),
                BindingNote: "an arm's pattern DESTRUCTURES a payload, and its body reads what the pattern "
                    + "bound. Round 16's probe had bare-literal bodies, so it proved the join types "
                    + "and said nothing about the scope it types in — which is exactly where round "
                    + "17's P1 was"),
            ["TableExpr"] = new("typed",
                "the one type every ROW RESULT agrees on, or nothing — the same join again",
                Subject("b: Boolean", "true", "false",
                    "table (b) {\n    (true) => true\n    (false) => false\n  }"), "clean",
                Binding: Subject("t: Toggle", "Toggle.Set(true)", "Toggle.Unset",
                    "table (t) {\n    (Set(enabled)) => enabled\n    (_) => false\n  }"),
                BindingNote: "a row is the multi-column form of an arm: each column's pattern binds against "
                    + "its own input's type, and the row RESULT reads those bindings. It carried the "
                    + "identical defect"),
            ["ListExpr"] = new("typed",
                "List<T> for the one element type they all agree on; typed because the element "
                + "READ is, or an indexed literal would be the one element read still undetermined",
                Subject("b: Boolean", "true", "false", "[b][0]"), "clean",
                Binding: null,
                BindingNote: "elements are ordinary expressions in the enclosing scope"),
            ["ExprStatement"] = new("typed",
                "a transparent wrapper the match-arm parser puts around an expression body, and "
                + "which ExpressionEmitter.Emit unwraps the same way — without it every arm body "
                + "of a nested match types as nothing and the MatchExpr join declines for a "
                + "wrapper's sake (the probe is that nested match)",
                Subject("b: Boolean", "true", "false",
                    "match b {\n    true => true\n    false => false\n  }"), "clean",
                Binding: Subject("t: Toggle", "Toggle.Set(true)", "Toggle.Unset",
                    "match t {\n    Set(enabled) => enabled\n    _ => false\n  }"),
                BindingNote: "the wrapper the parser puts around an arm BODY, so its binding form is a "
                    + "nested match whose arm destructures — the same probe as MatchExpr, because it "
                    + "is the same position"),

            // ---- declined ---------------------------------------------------
            ["SomeExpr"] = new("declined",
                "an Option-typed subject: `Option<T>` is a wrapper no pair of literal patterns "
                + "exhausts, so the emitter's fallback stays reachable and an undetermined "
                + "`Some(...)` cannot produce CS8510. The probe's failure is #642 (literal "
                + "patterns are never type-checked against the subject), which typing this kind "
                + "would not move",
                Subject("b: Boolean", "true", "false", "Some(b)"),
                "invariant-violation CS0029",
                Binding: null,
                BindingNote: "wraps exactly one expression and introduces no name: there is no binder position in the form"),
            ["NoneExpr"] = new("declined",
                "the empty Option, for the same reason as SomeExpr — and it carries no type at "
                + "all to determine",
                Subject("", "", "", "None"),
                "invariant-violation CS8716",
                Binding: null,
                BindingNote: "a nullary literal: no sub-expression, and therefore no binder position"),
            ["RoundedDivisionExpr"] = new("declined",
                "a Decimal result. No pair of literal patterns exhausts a C# decimal, so an "
                + "undetermined rounded division cannot reach the appended fallback; its probe "
                + "fails as #642 does",
                Subject("d: Decimal", "1.0", "0.0", "(d / 2 rounded HalfUp to 2)"),
                "invariant-violation CS0029",
                Binding: null,
                BindingNote: "an operator application with two operand positions, as BinaryExpr — no binder among them"),
            ["LambdaExpr"] = new("declined",
                "a lambda is an argument to an intrinsic, never an expression the grammar admits "
                + "in a typed position of its own — the probe does not parse",
                Subject("b: Boolean", "true", "false", "(x => x)"),
                "not-spellable",
                Binding: null,
                BindingNote: "the kind IS the binding-establishing form, so its probe already is one — and "
                    + "it is the probe that does not parse, which is what the decline rests on"),
            ["FieldAssignment"] = new("declined",
                "a `with`/construct child. The WithExpr and ConstructExpr cases type the whole "
                + "expression, never an individual assignment, and the grammar admits none on "
                + "its own — the probe does not parse",
                Subject("b: Boolean", "true", "false", "(Enabled: b)"),
                "not-spellable",
                Binding: null,
                BindingNote: "a `with`/construct child in expression position writes a field; the binder "
                    + "positions of the same node in PATTERN position belong to MatchExpr's cell"),
            ["ItExpr"] = new("declined",
                "the verify subject keyword. UNSAFE, and filed rather than argued away: "
                + "`match it(x)` inside a verify row IS analysis-clean and DOES emit CS8510 "
                + "(the probe below, committed broken). It is not fixed here because "
                + "ManifestEmitter rewrites with no module set, so this pass cannot determine "
                + "whether the emitted call is wrapped in Result<,> or DomainOutcome<> — and a "
                + "WRONG annotation drops a fallback the switch needs, which is strictly worse "
                + "than a missing one. Tracked by #651",
                "module App\n\n"
                + "pure Flip(b: Boolean): Boolean\n"
                + "  verify \"it in a match subject\" {\n"
                + "    (match it(true) { true => false\n      false => true }) == true\n"
                + "  }\n"
                + "{\n  return !b;\n}\n",
                "invariant-violation CS8510",
                Binding: null,
                BindingNote: "the subject keyword is a leaf; applying it to arguments makes a CallExpr, not a binder"),
        };

    /// <summary>
    /// The gate. The kinds are read out of the EMITTER, so a new expression kind
    /// arrives here automatically instead of waiting for a reviewer to notice it
    /// is missing from the resolver.
    /// </summary>
    [Fact]
    public void EveryExpressionKindTheEmitterLowers_IsTypedOrDeclinedWithAReason()
    {
        var lowered = EmitterExpressionKinds();

        // Non-vacuity: if the IL read ever stops seeing the switch, the derived
        // set collapses and this fails loudly instead of the assertion below
        // passing over an empty axis.
        Assert.Contains("MatchExpr", lowered);
        Assert.Contains("IndexExpr", lowered);
        Assert.Contains("ItExpr", lowered);
        Assert.True(lowered.Count >= 20, $"Derived only {lowered.Count} expression kinds from the emitter.");

        var unclassified = lowered.Where(k => !Kinds.ContainsKey(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(unclassified.Count == 0,
            "Expression kind(s) ExpressionEmitter.Emit lowers have no entry in Kinds. The resolver "
            + "must either TYPE them (add a case plus a probe that emits clean) or DECLINE them "
            + "with a reason and a probe pinning what an undetermined subject of that kind does — "
            + "declining by OMISSION is what four review rounds each found one instance of: "
            + string.Join(", ", unclassified));

        var stale = Kinds.Keys.Where(k => !lowered.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "Kinds classifies node kind(s) the emitter no longer lowers as an expression — a "
            + "reason must not outlive the position it excuses: " + string.Join(", ", stale));
    }

    public static TheoryData<string> Cells()
    {
        var data = new TheoryData<string>();
        foreach (var name in Kinds.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Probe_MatchesItsExpectedClassification(string kind)
    {
        var cell = Kinds[kind];

        if (cell.Expected == "not-spellable")
        {
            var failure = Record.Exception(() => TrulicParser.Parse(cell.Probe));
            Assert.True(failure is ParseException,
                $"'{kind}' is classified not-spellable, but its probe parsed. If the grammar now "
                + "admits it in a typed position, the kind needs a real classification — a decline "
                + $"resting on inexpressibility is only as good as this assertion.\n{cell.Reason}");
            return;
        }

        var module = TrulicParser.Parse(cell.Probe);
        var match = Descend(module).OfType<MatchExpr>().FirstOrDefault();
        Assert.True(match is not null, $"'{kind}' probe contains no `match`.");

        // The probe must actually exercise the kind. Containment rather than
        // identity, because some kinds are load-bearing one hop up: a `with`
        // result is never itself Boolean, so its type decides a FIELD HOP off it.
        var inSubject = Descend(match!.Subject).Select(n => n.GetType().Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(inSubject.Contains(kind),
            $"'{kind}' probe's match subject contains no node of that kind — the cell would pass "
            + $"for a reason unrelated to its claim. Subject holds: {string.Join(", ", inSubject.OrderBy(n => n, StringComparer.Ordinal))}");

        var outcome = InvariantClassifier.ClassifySources([("App.trulic", cell.Probe)]);
        var parts = cell.Expected.Split(' ');
        Assert.True(outcome.Status == parts[0],
            $"'{kind}' is '{outcome.Render()}' but expected '{cell.Expected}'.\n{cell.Reason}\n{outcome.Detail}");
        Assert.Equal(
            parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToArray(),
            outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The SAFETY half of a decline, asserted rather than argued. An
    /// undetermined subject is only harmless when no pair of literal patterns
    /// can exhaust its emitted C# type — otherwise the emitter appends its
    /// <c>_ =&gt; throw</c> fallback to an already-closed switch and Roslyn
    /// refuses the program (CS8510), which is #602 itself. A declined kind whose
    /// probe DOES reach that must be named here against the issue tracking it,
    /// so an unsafe decline is loud instead of buried in a reason string.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> UnsafeDeclines =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ItExpr"] = "#651",
        };

    [Fact]
    public void DecliningIsSafe_ExceptWhereAnIssueSaysOtherwise()
    {
        var reached = Kinds
            .Where(k => k.Value.Classification == "declined"
                && k.Value.Expected.Contains("CS8510", StringComparison.Ordinal))
            .Select(k => k.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(UnsafeDeclines.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(), reached.ToArray());

        // Non-vacuity in the other direction: a declined kind listed as unsafe
        // whose probe stopped reaching CS8510 has been FIXED, and its entry must
        // be retired rather than left to excuse a kind that no longer needs it.
        foreach (var (kind, issue) in UnsafeDeclines)
        {
            Assert.True(Kinds[kind].Classification == "declined",
                $"'{kind}' is no longer declined; retire its {issue} entry.");
            Assert.True(Kinds[kind].Reason.Contains(issue.TrimStart('#'), StringComparison.Ordinal),
                $"'{kind}' is an UNSAFE decline but its reason does not name {issue}.");
        }
    }

    [Fact]
    public void EveryCell_CarriesAReasonAndAKnownClassification()
    {
        foreach (var (kind, cell) in Kinds)
        {
            Assert.True(cell.Classification is "typed" or "declined", $"'{kind}' has an unknown classification.");
            Assert.True(cell.Reason.Length >= 40,
                $"'{kind}' has no substantive reason. A one-word reason is an allow-list entry "
                + "wearing a justification, which is the thing this gate exists to prevent.");
            Assert.True(cell.BindingNote.Length >= 40,
                $"'{kind}' has no binding note. Whether a kind can establish a binding is a CLAIM, "
                + "and an unstated one is the allow-listing-by-omission this gate exists to prevent — "
                + "round 17's P1 lived in exactly the gap between 'typed' and 'typed in the right scope'.");
            Assert.True(cell.ClassifiedBy is "resolution" or "name",
                $"'{kind}' has an unknown classification basis.");
        }
    }

    // ---- the binding axis ----------------------------------------------------

    public static TheoryData<string> BindingCells()
    {
        var data = new TheoryData<string>();
        foreach (var (name, cell) in Kinds.OrderBy(k => k.Key, StringComparer.Ordinal))
            if (cell.Binding is not null)
                data.Add(name);
        return data;
    }

    /// <summary>
    /// The second axis (#602 review round 17). Round 16's gate proved a kind is
    /// TYPED; it could not see whether the kind is typed in the right SCOPE,
    /// because every fixture's branches were simple expressions. Both of round
    /// 17's P1s lived in that gap.
    /// <para>
    /// So every kind that has a binding-establishing form carries a probe in
    /// that form, and it must emit just as cleanly. A kind with no such form
    /// states why in its <c>BindingNote</c> — which
    /// <see cref="EveryCell_CarriesAReasonAndAKnownClassification"/> requires,
    /// so "this kind cannot bind" is written down rather than left to be assumed
    /// from an absent fixture.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(BindingCells))]
    public void BindingForm_TypesInItsOwnScope(string kind)
    {
        var cell = Kinds[kind];
        var module = TrulicParser.Parse(cell.Binding!);

        var match = Descend(module).OfType<MatchExpr>().FirstOrDefault();
        Assert.True(match is not null, $"'{kind}' binding probe contains no `match`.");

        // Non-vacuity: the probe must actually establish a binding inside the
        // subject, or it is the plain fixture wearing different text and would
        // pass without ever exercising scope. Judged STRUCTURALLY — a
        // destructuring arm/row pattern, or a lambda — rather than by asking the
        // binder, so this assertion cannot be satisfied by the same code it is
        // meant to be checking.
        static bool Destructures(AstNode pattern) => pattern is CallExpr or ConstructExpr;

        var establishes =
            Descend(match!.Subject).OfType<MatchArm>().Any(a => Destructures(a.Pattern))
            || Descend(match.Subject).OfType<TableRow>().Any(r => r.Patterns.Any(Destructures))
            || Descend(match.Subject).OfType<LambdaExpr>().Any();
        Assert.True(establishes,
            $"'{kind}' binding probe establishes no binding in the subject — it is the plain probe "
            + "with different text, and would pass without ever exercising scope.\n" + cell.BindingNote);

        var outcome = InvariantClassifier.ClassifySources([("App.trulic", cell.Binding!)]);
        Assert.True(outcome.Status == "clean",
            $"'{kind}' binding probe is '{outcome.Render()}' but must be clean: a branch is resolved "
            + "in the scope its OWN pattern establishes, not the enclosing one.\n"
            + cell.BindingNote + "\n" + outcome.Detail);
    }

    /// <summary>
    /// Kinds typed from a NAME or a segment shape rather than by resolving
    /// something. Called out explicitly because it is the classification most
    /// likely to be wrong and the one a passing fixture hides — a fixture whose
    /// name happens to be right proves nothing about a name that is not.
    /// </summary>
    [Fact]
    public void KindsClassifiedByName_AreExactlyTheOnesDeclared()
    {
        var byName = Kinds
            .Where(k => k.Value.ClassifiedBy == "name")
            .Select(k => k.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { "CallExpr" }, byName);
    }

    /// <summary>
    /// The premise the ONE name-based classification stands on, pinned rather
    /// than assumed: a Boolean-returning intrinsic is recognised by its member
    /// NAME, which is only safe because no user-declared name can collide with
    /// one. Every declared-name position in the grammar requires a
    /// <c>TypeIdentifier</c> — a capitalized name — and every intrinsic is
    /// lower-case, so <c>pure contains(…)</c> does not parse at all.
    /// <para>
    /// This is what a review round claimed was a live defect (an imported user
    /// function named <c>contains</c> classified Boolean from its last segment).
    /// It was measured instead: the program cannot be written. The premise is
    /// asserted here so that if the grammar ever admits a lower-case declared
    /// name, this fails before the classification silently becomes a guess.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("pure", "module App\n\npure {0}(n: Integer): Boolean\n{{\n  return true;\n}}\n")]
    [InlineData("extern", "module App\n\nextern {0}(n: Integer): Boolean\n")]
    [InlineData("field", "module App\n\nshape S {{\n  {0}: Boolean\n}}\n")]
    [InlineData("variant", "module App\n\nunion U {{\n  {0}\n  Other\n}}\n")]
    [InlineData("alias", "module App\n\ntype {0}: Boolean\n")]
    public void IntrinsicNamesCannotBeUserDeclared(string position, string template)
    {
        var names = Trulic.Compiler.Analysis.IntrinsicMemberCalls.BooleanResultNames;
        Assert.NotEmpty(names);

        foreach (var name in names)
        {
            var failure = Record.Exception(
                () => TrulicParser.Parse(string.Format(CultureInfo.InvariantCulture, template, name)));
            Assert.True(failure is ParseException,
                $"The grammar now admits `{name}` in {position} position. The Boolean-intrinsic "
                + "classification reads a member NAME and is only sound because no user-declared "
                + "name can collide with one — resolve the callee instead of trusting the name.");
        }
    }

    // ---- the index FILTER audit -----------------------------------------------

    /// <param name="Filter">The predicate the index applies when it is built.</param>
    /// <param name="Questions">Every question the index is read to answer.</param>
    /// <param name="FilterBelongsToAll">
    /// Whether that filter is part of ALL of those questions. <see langword="false"/>
    /// means one consumer's eligibility rule is being imposed on another
    /// consumer that does not share it — one index, two questions, different
    /// correct answers. That is the defect this PR was opened to fix.
    /// </param>
    private sealed record IndexFilter(
        string Filter, string Questions, bool FilterBelongsToAll, string Note);

    /// <summary>
    /// Round 10 produced the table of every index <c>RewriteModule</c> builds,
    /// with its SCOPE and the reason for it — and audited scope and nothing
    /// else. `functionsByName`'s own row said outright that it served two
    /// questions ("UFCS targets and return types"), and the audit still passed,
    /// because the column that would have failed did not exist (#602 review
    /// round 19).
    /// <para>
    /// So this is that column: the predicate each index applies, and which of
    /// its questions the predicate belongs to. Six earlier instances of "one
    /// index, two questions" in this PR were separated by SCOPE; the seventh was
    /// the first by KIND FILTER — <c>functionsByName</c> admitted only
    /// <c>FunctionKind.Pure</c>, which is exactly right for UFCS eligibility and
    /// simply irrelevant to what a call returns.
    /// </para>
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IndexFilter> IndexFilters =
        new Dictionary<string, IndexFilter>(StringComparer.Ordinal)
        {
            ["functionsByName"] = new(
                "none — every visible function, any kind",
                "UFCS eligibility; call return type",
                true,
                "ROUND 19 FIXED THIS. The filter was `Kind == Pure`, which belongs to eligibility "
                + "only; it now lives in TryRewriteUfcsCall, the consumer whose question it is. The "
                + "index is one derivation and the two questions read it differently."),
            ["typeFieldsByName"] = new(
                "shape / entity / trait declarations, visible to this module",
                "what fields does this type have",
                true,
                "the filter IS the question — a declaration kind with no fields cannot answer what fields a type has, so nothing is being excluded that a consumer wanted"),
            ["_aliasBaseByName"] = new(
                "aliases visible to this module, poisoned on conflict",
                "does this name denote an alias; what does it unfold to",
                true,
                "both questions are about a name the CONSUMER can spell, which is what visibility "
                + "means here; the unfolding half deliberately continues in the declaring module"),
            ["_aliasByTypeRef"] = new(
                "none — keyed by declared TypeRef occurrence",
                "what does this occurrence unfold to",
                true,
                "occurrence keying exists precisely so no visibility filter applies (round 13)"),
            ["_fieldsByTypeRef"] = new(
                "none — keyed by declared TypeRef occurrence",
                "what fields does this occurrence's type have",
                true,
                "as _aliasByTypeRef: occurrence keying is what lets a hidden aggregate be indexed safely, so no visibility filter applies (round 15)"),
            ["_exampleTypes"] = new(
                "aggregates carrying at least one example",
                "what type does Owner.Example denote",
                true,
                "the filter IS the question: an aggregate with no examples has no Owner.Example to name"),
            ["variantDomains"] = new(
                "domains visible to this module",
                "may a bare pattern name this variant; what is a payload's declared type",
                false,
                "NOT FIXED — #654. Visibility belongs to the first question (a name the consumer "
                + "can spell) and not to the second (a payload's type is internal to the domain "
                + "that declares it). Same shape as functionsByName, at the index whose widening "
                + "moves TRULIC2095 and needs its own measurement."),
            ["_visibleModuleQualifiers"] = new(
                "this module's name, its import paths and aliases",
                "may a pattern carry this qualifier",
                true,
                "the filter IS the question: the qualifiers a pattern may carry are exactly the module names and aliases this module can see"),
            ["_localFunctionNames"] = new(
                "this module's own functions, any kind",
                "which functions emit into MY class",
                true,
                "no kind filter, correctly: emission target does not depend on purity"),
            ["BuildModuleLookup"] = new(
                "none — the whole module set, first-wins",
                "which ModuleDecl does this name denote",
                true,
                "deliberately the universe rather than a visibility scope"),
        };

    /// <summary>
    /// The audit's result, asserted as an exact set so a newly-misfiltered index
    /// fails here and a fixed one must be retired rather than left excused.
    /// </summary>
    [Fact]
    public void EveryIndexFilter_BelongsToEveryQuestionItsIndexAnswers()
    {
        var misfiltered = IndexFilters
            .Where(e => !e.Value.FilterBelongsToAll)
            .Select(e => e.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { "variantDomains" }, misfiltered);

        foreach (var (index, entry) in IndexFilters)
        {
            Assert.True(entry.Questions.Length >= 10,
                $"'{index}' does not say what questions it answers — the column round 10's audit "
                + "was missing is exactly this one.");
            Assert.True(entry.Note.Length >= 40, $"'{index}' has no substantive note.");
            if (!entry.FilterBelongsToAll)
            {
                Assert.True(entry.Note.Contains('#', StringComparison.Ordinal),
                    $"'{index}' applies a filter only one of its questions needs and must name the "
                    + "issue tracking it.");
            }
        }
    }

    // ---- the declared-TypeRef position axis ----------------------------------

    /// <summary>
    /// Every AST position where a declared <c>TypeRef</c> literally occurs, and
    /// whether the provenance seeding in <c>UfcsRewriter.BuildVisibleAliasIndex</c>
    /// reaches it (#602 review round 18).
    /// <para>
    /// Round 13 replaced a node-shape discriminator with occurrence keying,
    /// which is why provenance survives <c>let</c>, calls and UFCS. But the
    /// SEEDING of those occurrences was enumerated by hand — fields, then
    /// return types, then type arguments, then examples — each added when a
    /// round needed it. Union and error variant PAYLOADS were never on the
    /// list, so a payload typed by a library-private alias had no owner entry
    /// and fell back to the consumer's visible names, where the name is absent
    /// by design (CS9135). That is the enumeration problem inside the mechanism
    /// built to solve the enumeration problem.
    /// </para>
    /// <para>
    /// So the positions are DERIVED from the AST — every property typed
    /// <c>TypeRef</c> or a collection of them — and each must be classified
    /// <c>seeded</c> or <c>declined</c> with a reason. A new declared-type
    /// position on any node fails here until someone says which it is.
    /// </para>
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> TypeRefPositions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // ---- seeded ------------------------------------------------------
            ["FieldDecl.Type"] = "seeded: the shape/entity/trait field walk, the transitive "
                + "aggregate-hop drain, AND — round 18 — every variant payload reached through "
                + "VariantDomains' EFFECTIVE variants",
            ["FunctionDecl.ReturnType"] = "seeded: a call result carries the callee's own return-type "
                + "occurrence, so it resolves where the callee was written (round 13)",
            ["TypeRef.TypeArgs"] = "seeded: a type argument is written in the same module as the type "
                + "carrying it, so an element read hands back an occurrence with provenance (round 16)",

            // ---- declined, each with the reason it is safe --------------------
            ["ConstructExpr.Type"] = "declined: the type is written by the CONSUMER, in the "
                + "expression itself, so it resolves in the consumer's own scope by construction — "
                + "there is no foreign module for provenance to come from",
            ["LetStatement.TypeAnnotation"] = "declined: written by the consumer, exactly as "
                + "ConstructExpr.Type — an annotation the author could not spell cannot be there",
            ["ParamDecl.Type"] = "declined: this pass rewrites only its OWN module's declarations, so "
                + "a parameter's type is always a name that module wrote; `ScopeFromParams` puts the "
                + "occurrence in scope and the consumer-visible alias map resolves it",
            ["ForallBinding.Type"] = "declined: a quantifier binding is written in the proof row that "
                + "quantifies it, so it is the consumer's own name — measured clean on a hidden-alias "
                + "fixture",
            ["TypeAliasDecl.BaseType"] = "declined: covered by a DIFFERENT mechanism — `ResolveChain` "
                + "walks an alias's chain in its declaring module's scope, which is what the "
                + "occurrence index exists to reproduce for types that have no chain of their own",
            ["TypeAliasDecl.RejectsType"] = "declined: an alias check's rejection type names an error "
                + "domain, never a value whose declared type a match subject could carry",
            ["FunctionDecl.Rejects"] = "declined: the rejection type is the E of Result<T, E>; a "
                + "subject typed by it reaches the variant-domain index, not the alias index",
            ["ProjectionDecl.Rejects"] = "declined: as FunctionDecl.Rejects — an error domain reached through the variant-domain index, never through the alias occurrence map",
            ["ProjectionDecl.EventUnion"] = "declined: the union NAME keys the variant-domain lookup, "
                + "and the payload field occurrences behind it are seeded through that owner — "
                + "measured clean on a handler whose payload is typed by a hidden alias",
            ["ShapeDecl.TraitImpls"] = "declined: names a trait CONTRACT this shape satisfies, not a "
                + "value's declared type; a field typed BY a trait arrives through FieldDecl.Type",
            ["EntityDecl.TraitImpls"] = "declined: as ShapeDecl.TraitImpls — a trait contract the entity satisfies, not the declared type of any value",
        };

    [Fact]
    public void EveryDeclaredTypeRefPosition_IsSeededOrDeclinedWithAReason()
    {
        var derived = typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && IsTypeRefEdge(p.PropertyType))
                .Select(p => $"{t.Name}.{p.Name}"))
            .ToHashSet(StringComparer.Ordinal);

        // Non-vacuity: the reflection must actually find the positions this
        // round was about, or the gate passes over an empty axis.
        Assert.Contains("FieldDecl.Type", derived);
        Assert.Contains("FunctionDecl.ReturnType", derived);
        Assert.Contains("TypeRef.TypeArgs", derived);

        var unclassified = derived.Where(p => !TypeRefPositions.ContainsKey(p))
            .OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.True(unclassified.Count == 0,
            "AST position(s) carry a declared TypeRef with no entry here. The provenance seeding must "
            + "either REACH them — so an occurrence resolves in the module that wrote it — or decline "
            + "with the reason that is safe. Seeding by hand-written switch is what left variant "
            + "payloads out for five rounds: " + string.Join(", ", unclassified));

        var stale = TypeRefPositions.Keys.Where(p => !derived.Contains(p))
            .OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "Position(s) classified here no longer carry a declared TypeRef — a reason must not "
            + "outlive the position it excuses: " + string.Join(", ", stale));

        foreach (var (position, reason) in TypeRefPositions)
        {
            Assert.True(reason.StartsWith("seeded", StringComparison.Ordinal)
                || reason.StartsWith("declined", StringComparison.Ordinal),
                $"'{position}' must be classified `seeded` or `declined`.");
            Assert.True(reason.Length >= 40, $"'{position}' has no substantive reason.");
        }
    }

    private static bool IsTypeRefEdge(Type type)
    {
        if (type == typeof(TypeRef)) return true;
        if (type == typeof(string)) return false;
        foreach (var i in new[] { type }.Concat(type.GetInterfaces()))
        {
            if (i.IsGenericType
                && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                && i.GetGenericArguments()[0] == typeof(TypeRef))
            {
                return true;
            }
        }
        return false;
    }

    // ---- deriving the axis from the emitter ---------------------------------

    private static IEnumerable<AstNode> Descend(AstNode node)
    {
        yield return node;
        foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0) continue;
            object? value;
            try { value = property.GetValue(node); }
            catch (TargetInvocationException) { continue; }
            if (value is AstNode child)
            {
                foreach (var d in Descend(child)) yield return d;
            }
            else if (value is System.Collections.IEnumerable sequence and not string)
            {
                foreach (var item in sequence)
                    if (item is AstNode element)
                        foreach (var d in Descend(element)) yield return d;
            }
        }
    }

    /// <summary>
    /// The <see cref="AstNode"/> kinds <c>ExpressionEmitter.Emit</c> type-tests,
    /// read from its IL so the axis tracks the actual switch rather than a
    /// hand-maintained mirror — the same technique the binder's convergence
    /// gates use.
    /// </summary>
    private static HashSet<string> EmitterExpressionKinds()
    {
        var emitter = typeof(Trulic.Compiler.CodeGen.ExpressionEmitter);
        var emit = emitter
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Single(m => m.Name == "Emit"
                && m.GetParameters().Length == 1
                && m.GetParameters()[0].ParameterType == typeof(AstNode));

        var il = emit.GetMethodBody()?.GetILAsByteArray() ?? [];
        var module = emit.Module;
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (op, token) in WalkIl(il))
        {
            if (op != OpCodes.Isinst && op != OpCodes.Castclass) continue;
            var type = module.ResolveType(token);
            if (typeof(AstNode).IsAssignableFrom(type)) kinds.Add(type.Name);
        }
        return kinds;
    }

    // Minimal but sound IL walk: each instruction's opcode plus, for
    // token-carrying instructions, its operand — skipping every operand by the
    // exact width the runtime's OpCode metadata reports, so a token byte is
    // never mistaken for an opcode.
    private static IEnumerable<(OpCode Op, int Token)> WalkIl(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            var first = il[pos++];
            var op = first == 0xFE ? TwoByteOps[il[pos++]] : OneByteOps[first];
            var token = 0;
            var size = OperandSize(op.OperandType, il, pos);
            if (size == 4 && Emits4ByteToken(op.OperandType))
                token = BitConverter.ToInt32(il, pos);
            pos += size;
            yield return (op, token);
        }
    }

    private static bool Emits4ByteToken(OperandType t) => t is
        OperandType.InlineType or OperandType.InlineField or OperandType.InlineMethod
        or OperandType.InlineTok or OperandType.InlineString or OperandType.InlineSig;

    private static int OperandSize(OperandType type, byte[] il, int pos) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI
            or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString
            or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, pos)),
        _ => throw new NotSupportedException($"Unhandled operand type {type}."),
    };

    private static readonly Dictionary<byte, OpCode> OneByteOps = BuildOpcodeMap(twoByte: false);
    private static readonly Dictionary<byte, OpCode> TwoByteOps = BuildOpcodeMap(twoByte: true);

    private static Dictionary<byte, OpCode> BuildOpcodeMap(bool twoByte)
    {
        var map = new Dictionary<byte, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            var value = (ushort)op.Value;
            if (((value & 0xFF00) == 0xFE00) != twoByte) continue;
            map[(byte)(value & 0xFF)] = op;
        }
        return map;
    }
}
