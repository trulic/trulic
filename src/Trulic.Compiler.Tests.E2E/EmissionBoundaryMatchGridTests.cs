using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence corpus of #600, as a grid: every per-match rule, in every
/// position an emitter lowers a <c>match</c> through.
/// <para>
/// A rule that exists to replace a host-compiler error or a run-time throw has
/// the EMISSION boundary as its scope, so the same <c>match</c> must report the
/// same rule in a function body, in a <c>verify</c> row of any owner, and in an
/// <c>example</c> value. Before #600 the rules reported in a function body and
/// nowhere else, because the walk read the VC roots; the count of cells that
/// flipped is this suite's own measurement rather than a number stated here.
/// </para>
/// <para>
/// The grid crosses two axes rather than listing cells, and BOTH are closed
/// against the root owner: <see cref="TheRootConstructors_AreEachCrossedOrLogged"/>
/// bounds the position set by the methods that construct a root, and
/// <see cref="TheVerifyRowSurfaces_AreTheDeclarationKindsTheOwnerCarries"/>
/// bounds the verify-row surfaces by the declaration kinds the specification
/// owner dispatches. A new rule, or a new method the owner constructs a root in, therefore
/// fails a gate here instead of arriving uncrossed.
/// </para>
/// </summary>
public class EmissionBoundaryMatchGridTests
{
    /// <summary>
    /// Axis 1 — the per-match rules. The membership is checked against the rule
    /// layer's own IL by
    /// <see cref="TheRuleAxis_IsEveryCodeThePerMatchRuleLayerReports"/>; the
    /// value here is the fixture vocabulary, which no owner can supply.
    /// </summary>
    /// <remarks>
    /// #600's thread tabulates five rules. The DERIVED axis names seven: the
    /// duplicate variant arm (TRULIC2086) and the colliding literal arms
    /// (TRULIC2087) sit in the same per-match layer, refuse the same emitted
    /// <c>switch</c>, and were blind in the same positions. Deriving the axis
    /// rather than copying the table is what found them.
    /// </remarks>
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.TransitionAnalyzer.CheckMatch",
        nameof(TheRuleAxis_IsEveryCodeThePerMatchRuleLayerReports))]
    public enum MatchRule
    {
        /// <summary>TRULIC2049 — an arm a wildcard above it already answered.</summary>
        DeadArm,
        /// <summary>TRULIC2077 — a union variant no arm covers.</summary>
        UncoveredVariant,
        /// <summary>TRULIC2086 — two arms name one variant.</summary>
        RedundantVariantArm,
        /// <summary>TRULIC2087 — two arms carry one literal.</summary>
        CollidingLiteralArms,
        /// <summary>TRULIC2097 — a guarded arm cannot close the match.</summary>
        GuardedArmCannotClose,
        /// <summary>TRULIC2101 — an arm literal of the wrong type.</summary>
        IllTypedLiteral,
        /// <summary>TRULIC2102 — nothing closes the match.</summary>
        NothingCloses,
    }

    /// <summary>
    /// Axis 2 — where an emitter lowers a <c>match</c> through
    /// <c>ExpressionEmitter</c>. A function body is the executable root
    /// <c>CodeRootEnumerator</c> already answered for, and it is this grid's
    /// REFERENCE position. The other four are the positions #600 adds: a
    /// <c>verify</c> row on each of its three owners (<c>ManifestEmitter</c>)
    /// and an <c>example</c> value
    /// (<c>ShapeEmitter</c>/<c>EntityEmitter</c>).
    /// <para>
    /// A shape and an entity reach a verify row through a transitions block, so
    /// they are ONE position here and two declaration kinds there — the same
    /// folding <c>VerifyPredicateEmitGridTests.VerifyContext</c> makes, and the
    /// reason <see cref="VerifyRowSurfaceOfDeclarationKind"/> exists.
    /// </para>
    /// </summary>
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator",
        nameof(TheRootConstructors_AreEachCrossedOrLogged))]
    public enum LoweredPosition
    {
        FunctionBody,
        FunctionVerifyRow,
        AliasVerifyRow,
        TransitionVerifyRow,
        FactRowVerifyRow,
        ExampleValue,
    }

    /// <summary>The code each rule reports. Asserted against the function-body
    /// measurement in every cell, so a rule that stops reporting — or reports a
    /// different code — fails rather than silently agreeing with itself.</summary>
    private static string CodeOf(MatchRule rule) => rule switch
    {
        MatchRule.DeadArm => DiagnosticCodes.UnreachableMatchArm,
        MatchRule.UncoveredVariant => DiagnosticCodes.NonExhaustiveVariantMatch,
        MatchRule.RedundantVariantArm => DiagnosticCodes.RedundantVariantMatchArm,
        MatchRule.CollidingLiteralArms => DiagnosticCodes.LiteralPatternHostCollision,
        MatchRule.GuardedArmCannotClose => DiagnosticCodes.GuardedArmCannotCloseMatch,
        MatchRule.IllTypedLiteral => DiagnosticCodes.LiteralPatternTypeMismatch,
        MatchRule.NothingCloses => DiagnosticCodes.NonExhaustiveValueMatch,
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    /// <summary>The one <c>match</c> each rule refuses. Every snippet is closed
    /// over nothing and answers with an <c>Integer</c>, so the identical text
    /// goes in all five positions — an <c>example</c> value is evaluated in a
    /// static initializer with nothing in scope, which is the narrowest of
    /// them.</summary>
    private static string MatchOf(MatchRule rule) => rule switch
    {
        MatchRule.DeadArm => """
            match 1 {
                  _ => 1
                  2 => 2
                }
            """,
        MatchRule.UncoveredVariant => """
            match Light.Green {
                  Light.Green => 1
                }
            """,
        MatchRule.RedundantVariantArm => """
            match Light.Green {
                  Light.Green => 1
                  Light.Green => 2
                  Light.Red => 3
                }
            """,
        MatchRule.CollidingLiteralArms => """
            match 1.0 {
                  1.0 => 1
                  1.00 => 2
                  _ => 0
                }
            """,
        MatchRule.GuardedArmCannotClose => """
            match false {
                  true => 1
                  _ when false => 0
                }
            """,
        MatchRule.IllTypedLiteral => """
            match 1 {
                  true => 1
                  _ => 0
                }
            """,
        MatchRule.NothingCloses => """
            match 1 {
                  1 => 1
                  2 => 2
                }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    /// <summary>The same match as the body of a lambda, in an expression that
    /// still answers with an <c>Integer</c>.</summary>
    private static string InALambdaBody(string match) =>
        $"[1].fold(0, acc => z => {match})";

    private static string Render(MatchRule rule, LoweredPosition position, bool inLambdaBody = false)
    {
        var match = inLambdaBody ? InALambdaBody(MatchOf(rule)) : MatchOf(rule);
        var body = position switch
        {
            LoweredPosition.FunctionBody => $$"""
                /// Answers with a number.
                pure Pick(n: Integer): Integer
                {
                  return {{match}};
                }
                """,
            LoweredPosition.FunctionVerifyRow => $$"""
                /// Answers with a number.
                pure Pick(n: Integer): Integer
                  verify "the row carries the match" {
                    (0) == {{match}}
                  }
                {
                  return 1;
                }
                """,
            LoweredPosition.AliasVerifyRow => $$"""
                /// A checked number.
                type Picked: Integer
                  verify "the row carries the match" {
                    (0) == {{match}}
                  }
                """,
            LoweredPosition.TransitionVerifyRow => $$"""
                /// The state of a job.
                union St {
                  Draft
                  Done
                }

                /// A job with a state and a number.
                shape Job {
                  Status: St
                  N: Integer

                  example Fresh {
                    Status: St.Draft
                    N: 0
                  }

                  transitions on Status {
                    Finish {
                      Draft => Done
                        with { N: 1 }
                    }

                    Restart {
                      Done => Draft
                    }

                    verify "the row carries the match" {
                      Finish(Job.Fresh) is { N: {{match}} }
                    }
                  }
                }
                """,
            // A row of facts (#744), re-expressed from a projection verify
            // row (D5).
            LoweredPosition.FactRowVerifyRow => $$"""
                /// An event.
                union Ev {
                  Tick
                }

                /// A tick counter.
                shape Counter {
                  Count: Integer

                  transitions {
                    init { Count: 0 }

                    Ev {
                      Tick: _ => with { Count: Count + 1 }
                    }

                    verify "the row carries the match" {
                      [Ev.Tick] is { Count: {{match}} }
                    }
                  }
                }
                """,
            LoweredPosition.ExampleValue => $$"""
                /// A holder of a number.
                shape Holder {
                  Size: Integer

                  example Ex {
                    Size: {{match}}
                  }
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };

        return $$"""
            module Grid.{{rule}}{{position}}{{(inLambdaBody ? "Lambda" : "")}}

            /// A traffic signal.
            union Light {
              Red
              Green
            }

            {{body}}
            """;
    }

    public static TheoryData<MatchRule, LoweredPosition> Cells()
    {
        var data = new TheoryData<MatchRule, LoweredPosition>();
        foreach (var rule in Enum.GetValues<MatchRule>())
            foreach (var position in Enum.GetValues<LoweredPosition>())
                data.Add(rule, position);
        return data;
    }

    /// <summary>
    /// Each cell reports its rule, and reports nothing else from the rule axis.
    /// The expected value is MEASURED in the function-body position and compared
    /// with the cell's, so only one side of the comparison is written down.
    /// </summary>
    /// <remarks>
    /// Each entry carries the diagnostic COUNT, not only the code. A root the
    /// enumeration visits twice would otherwise be invisible here: the cell's
    /// module writes the match once, so anything above one report is a
    /// double-visit rather than a second defect.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryRule_ReportsInEveryLoweredPosition(MatchRule rule, LoweredPosition position)
    {
        var reference = RuleCodesOf(Render(rule, LoweredPosition.FunctionBody));

        Assert.Equal([CodeOf(rule) + " x1"], reference);
        Assert.Equal(reference, RuleCodesOf(Render(rule, position)));
    }

    /// <summary>
    /// The lambda dimension crossed with both axes above: every rule judges a
    /// match in a lambda body as it judges the function-body reference (#610).
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryRule_ReportsInALambdaBody(MatchRule rule, LoweredPosition position)
    {
        var reference = RuleCodesOf(Render(rule, LoweredPosition.FunctionBody));
        Assert.Equal([CodeOf(rule) + " x1"], reference);

        Assert.Equal(reference, RuleCodesOf(Render(rule, position, inLambdaBody: true)));
    }

    /// <summary>
    /// The one code of the rule layer the grid does not cross reports in a
    /// lambda body too: the comparison catch-all advisory.
    /// </summary>
    [Fact]
    public void TheComparisonCatchAllAdvisory_ReportsInALambdaBody()
    {
        const string match = """
            match 1 {
                  > 0 => 1
                  < 0 => 0
                }
            """;
        static int Advisories(string expression) => SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Grid.Advisory

            /// Answers with a number.
            pure Pick(n: Integer): Integer
            {
              return {{expression}};
            }
            """)]).Diagnostics.Count(d => d.Code == DiagnosticCodes.NonExhaustiveMatch);

        Assert.Equal(1, Advisories(match));
        Assert.Equal(1, Advisories(InALambdaBody(match)));
    }

    private static IReadOnlyList<string> RuleCodesOf(string source)
    {
        var module = TrulicParser.Parse(source);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.All(diagnostics.Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch),
            d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        var axis = Enum.GetValues<MatchRule>().Select(CodeOf).ToHashSet(StringComparer.Ordinal);
        return [.. diagnostics
            .Select(d => d.Code)
            .Where(axis.Contains)
            .GroupBy(code => code, StringComparer.Ordinal)
            .Select(group => $"{group.Key} x{group.Count()}")
            .OrderBy(entry => entry, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Codes the per-match rule layer reports that the grid does not cross, each
    /// with the reason. A new rule lands here or on the axis; it cannot land
    /// nowhere.
    /// </summary>
    private static readonly Dictionary<string, string> RuleLayerCodesNotCrossed =
        new(StringComparer.Ordinal)
        {
            [DiagnosticCodes.NonExhaustiveMatch] =
                "the comparison-pattern catch-all advisory (#289) is a warning about an OPEN "
                + "domain, not about text the emitter drops or mistypes",
            [DiagnosticCodes.ForeignUnionVariantPattern] =
                "the handling form's refusal of a bare name that a visible union declares is an "
                + "error, so no refused program reaches the emitter; "
                + "GuardedArmExhaustivenessTests.RejectingCallee_ASuccessVariantWrittenBare_IsRefused "
                + "and RejectingCallHandlingFormE2ETests (variant-of-an-unrelated-union) pin it",
            [DiagnosticCodes.UnknownVariantPattern] =
                "the handling form's refusal of a binding the arm never reads is an error, so no "
                + "refused program reaches the emitter; RejectingCallHandlingFormE2ETests "
                + "(misspelled-kind-*) pins it in every host",
        };

    /// <summary>
    /// The rule axis is every diagnostic code the per-match rule layer names.
    /// The population is read out of the IL of
    /// <c>TransitionAnalyzer.CheckMatch</c> and the <c>Check…</c> methods it
    /// reaches on the same analyzer — a bounded set the grid does not choose —
    /// so an eighth rule fails this test until it is crossed or recorded in
    /// <see cref="RuleLayerCodesNotCrossed"/>.
    /// </summary>
    [Fact]
    public void TheRuleAxis_IsEveryCodeThePerMatchRuleLayerReports()
    {
        var analyzer = typeof(TransitionAnalyzer);
        var entry = analyzer.GetMethod(
            "CheckMatch", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                "TransitionAnalyzer.CheckMatch not found — the derived axis has no subject.");

        // The per-match rule layer: the dispatcher, every `Check…` method it
        // reaches on the analyzer, and the `Report…` methods those delegate the
        // message to — a rule shared with another construct keeps its
        // classification in a `Check` and its wording in a `Report` (#678).
        // Reading the edges out of the IL means a rule added later joins the
        // population without an edit here.
        var layer = new List<MethodBase>();
        var seen = new HashSet<MethodBase> { entry };
        var pending = new Queue<MethodBase>();
        pending.Enqueue(entry);
        while (pending.Count > 0)
        {
            var method = pending.Dequeue();
            layer.Add(method);
            foreach (var callee in IlProbe.Callees(method))
            {
                if (callee.DeclaringType != analyzer
                    || !(callee.Name.StartsWith("Check", StringComparison.Ordinal)
                         || callee.Name.StartsWith("Report", StringComparison.Ordinal))
                    || !seen.Add(callee))
                {
                    continue;
                }
                pending.Enqueue(callee);
            }
        }

        var reported = layer
            .SelectMany(IlProbe.LoadedStrings)
            .Where(s => s.StartsWith("TRULIC", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        // Non-vacuity: if the IL read stops finding codes, fail loudly rather
        // than certify an axis derived from nothing.
        Assert.Contains(DiagnosticCodes.GuardedArmCannotCloseMatch, reported);

        var axis = Enum.GetValues<MatchRule>().Select(CodeOf).ToHashSet(StringComparer.Ordinal);

        var uncrossed = reported
            .Where(code => !axis.Contains(code) && !RuleLayerCodesNotCrossed.ContainsKey(code))
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();
        Assert.True(uncrossed.Count == 0,
            "The per-match rule layer reports code(s) this grid neither crosses nor records: "
            + string.Join(", ", uncrossed)
            + ". Add a MatchRule for each, or an entry to RuleLayerCodesNotCrossed with the reason.");

        var stale = axis
            .Where(code => !reported.Contains(code))
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();
        Assert.True(stale.Count == 0,
            "This grid crosses code(s) the per-match rule layer no longer reports: "
            + string.Join(", ", stale));
    }

    /// <summary>
    /// Which position each root-constructing method of the owner produces. The
    /// keys are read back out of the owner's IL by
    /// <see cref="TheRootConstructors_AreEachCrossedOrLogged"/>, so a method
    /// renamed or removed fails there rather than reading as coverage.
    /// </summary>
    private static readonly Dictionary<string, LoweredPosition[]> PositionsOfRootConstructor =
        new(StringComparer.Ordinal)
        {
            // The executable roots, delegated to CodeRootEnumerator. A function
            // body is the one this grid crosses: it is the REFERENCE position,
            // and #587 already crossed the other executable roots against these
            // same rules.
            ["Roots"] = [LoweredPosition.FunctionBody],
            ["AssertionRoots"] =
            [
                LoweredPosition.FunctionVerifyRow,
                LoweredPosition.AliasVerifyRow,
                LoweredPosition.TransitionVerifyRow,
                LoweredPosition.FactRowVerifyRow,
            ],
            ["ExampleRoots"] = [LoweredPosition.ExampleValue],
        };

    /// <summary>
    /// Root-constructing methods of the owner this grid does NOT cross, each
    /// with the reason. AGENTS.md § Testing guidelines: name the covered
    /// sub-cube and log the omitted cells beside the axis.
    /// </summary>
    private static readonly Dictionary<string, string> RootConstructorsNotCrossed =
        new(StringComparer.Ordinal)
        {
            ["TagRoots"] =
                "a @Tag(...) ARGUMENT lowers into a C# attribute argument, which must be a "
                + "constant, so no legal program puts a match there; the "
                + "`is ... tagged [@Tag(...)]` expectation is withheld from EmittedRoots "
                + "altogether, and probes/600-non-total-match-in-a-tag-expectation records "
                + "that decline",
            ["QuantifiedRoots"] =
                "a proof or conjecture row is not in EmittedRoots at all: the SMT encoder and "
                + "the sampler discharge it, so no host diagnostic exists for these rules to "
                + "replace",
            ["ClaimRootsOf"] =
                "a transitions block's claim (#744) is not in EmittedRoots either: its `where` "
                + "and rows reach only the SMT encoder and the sampler, through a function the "
                + "proof tier builds and never emits, so no host diagnostic exists for these "
                + "rules to replace",
        };

    /// <summary>
    /// The position axis is bounded by the OWNER's code, not by a fixture: every
    /// method of <see cref="ExpressionRootEnumerator"/> that constructs an
    /// <see cref="ExpressionRoot"/> is crossed by this grid or logged as an
    /// omission with its reason.
    /// </summary>
    /// <remarks>
    /// A fixture-counted axis fails only when the owner STOPS enumerating a
    /// position — it can never fail when the owner GAINS one, because the
    /// fixture puts no <c>match</c> in a position nobody knew about. Reading the
    /// construction sites instead makes a new position a new method (or a new
    /// call into one), which lands here.
    /// </remarks>
    [Fact]
    public void TheRootConstructors_AreEachCrossedOrLogged()
    {
        var constructors = RootConstructingMethods();

        // Non-vacuity: if the IL read stops finding the construction sites, fail
        // loudly rather than certify an axis derived from nothing.
        Assert.Contains("AssertionRoots", constructors);
        Assert.Contains("ExampleRoots", constructors);

        var unaccounted = constructors
            .Where(name => !PositionsOfRootConstructor.ContainsKey(name)
                && !RootConstructorsNotCrossed.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        Assert.True(unaccounted.Count == 0,
            "The root owner constructs an ExpressionRoot in method(s) this grid neither crosses "
            + "nor logs: " + string.Join(", ", unaccounted)
            + ". Add a LoweredPosition and its cells, or an entry to RootConstructorsNotCrossed "
            + "with the reason the position carries no legal program.");

        var stale = PositionsOfRootConstructor.Keys.Concat(RootConstructorsNotCrossed.Keys)
            .Where(name => !constructors.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        Assert.True(stale.Count == 0,
            "This grid names root-constructing method(s) the owner no longer has: "
            + string.Join(", ", stale));

        Assert.Equal(
            Enum.GetValues<LoweredPosition>().Order().ToList(),
            PositionsOfRootConstructor.Values.SelectMany(positions => positions)
                .Distinct().Order().ToList());
    }

    /// <summary>Every method of the root owner whose IL constructs an
    /// <see cref="ExpressionRoot"/>, by the name a reader sees. An iterator's
    /// body lives in a compiler-generated <c>MoveNext</c>, so the nested type's
    /// name supplies the method's.</summary>
    private static HashSet<string> RootConstructingMethods()
    {
        var owner = typeof(ExpressionRootEnumerator);
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var method in owner.GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
            | BindingFlags.DeclaredOnly))
        {
            if (ConstructsRoot(method))
                names.Add(method.Name);
        }

        foreach (var nested in owner.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            var move = nested.GetMethod(
                "MoveNext", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (move is null || !ConstructsRoot(move))
                continue;
            var close = nested.Name.IndexOf('>', StringComparison.Ordinal);
            if (nested.Name.StartsWith('<') && close > 1)
                names.Add(nested.Name[1..close]);
        }

        return names;
    }

    private static bool ConstructsRoot(MethodBase method) =>
        IlProbe.Callees(method).Any(
            callee => callee is ConstructorInfo && callee.DeclaringType == typeof(ExpressionRoot));

    /// <summary>
    /// Which verify-row position each declaration kind carrying a specification
    /// block writes its rows in. The seam between the compiler's vocabulary and
    /// this grid's, crossed in both directions by
    /// <see cref="TheVerifyRowSurfaces_AreTheDeclarationKindsTheOwnerCarries"/>.
    /// </summary>
    private static readonly Dictionary<string, LoweredPosition> VerifyRowSurfaceOfDeclarationKind =
        new(StringComparer.Ordinal)
        {
            ["FunctionDecl"] = LoweredPosition.FunctionVerifyRow,
            ["TypeAliasDecl"] = LoweredPosition.AliasVerifyRow,
            ["ShapeDecl"] = LoweredPosition.TransitionVerifyRow,
            ["EntityDecl"] = LoweredPosition.TransitionVerifyRow,
            // A union's own transitions block (#744) lowers its rows through the
            // same transition row emitter. Its expectation is a bare state, which
            // holds no number for the match to compute, so the shape host carries
            // the cell.
            ["UnionDecl"] = LoweredPosition.TransitionVerifyRow,
        };

    /// <summary>
    /// Row forms a declaration kind above writes beside its own. A shape's,
    /// an entity's or a union's block also takes a row of facts (#744), a
    /// sequence its `Replay` folds, lowered by its own row emitter; it was a
    /// projection's row before the projection was retired (D5).
    /// </summary>
    private static readonly LoweredPosition[] SecondRowForms = [LoweredPosition.FactRowVerifyRow];

    /// <summary>
    /// `AssertionRoots` produces one position per declaration kind that carries
    /// a specification block, so the three verify-row positions are crossed
    /// against the kinds <c>ExpressionRootEnumerator.SpecificationRoots</c>
    /// dispatches, read out of its IL. A new specification-block owner fails
    /// here until it has a position.
    /// </summary>
    [Fact]
    public void TheVerifyRowSurfaces_AreTheDeclarationKindsTheOwnerCarries()
    {
        var dispatched = IlProbe
            .DispatchedAstTypes(
                IlProbe.IteratorMoveNext(typeof(ExpressionRootEnumerator), "SpecificationRoots"))
            .Select(type => type.Name)
            .Where(name => name.EndsWith("Decl", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(dispatched);

        var unmapped = dispatched
            .Where(name => !VerifyRowSurfaceOfDeclarationKind.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        Assert.True(unmapped.Count == 0,
            "The specification owner carries a block for declaration kind(s) this grid does not "
            + "cross: " + string.Join(", ", unmapped)
            + ". Add the kind, and a LoweredPosition for it if its rows are written differently.");

        var stale = VerifyRowSurfaceOfDeclarationKind.Keys
            .Where(name => !dispatched.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        Assert.True(stale.Count == 0,
            "This grid maps declaration kind(s) the specification owner no longer carries a "
            + "block for: " + string.Join(", ", stale));

        Assert.Equal(
            PositionsOfRootConstructor["AssertionRoots"].Order().ToList(),
            VerifyRowSurfaceOfDeclarationKind.Values.Concat(SecondRowForms).Distinct().Order().ToList());
    }
}
