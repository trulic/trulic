using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Turnstile pins for verdicts the 2026-09 audit (#979) measured as wrong.
/// The probe corpus classifies a program against "check passes, emit
/// compiles" and cannot express a verdict, so these pins live at the tier
/// where the verdict is produced: parse → analyze → emit → Roslyn → execute
/// → discharge, from source on disk.
///
/// <para>Each test asserts the CURRENT answer, in both directions, exactly
/// as <c>probes/README.md</c> prescribes for a probe. A fix flips the pin
/// red; retiring it means asserting the corrected verdict and citing the
/// issue that fixed it. Deleting a pin to silence it is the failure mode the
/// probe corpus exists to prevent.</para>
/// </summary>
public class AuditVerdictPinTests : IDisposable
{
    private readonly string _tempDir;

    public AuditVerdictPinTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-audit-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The run's errors are exactly the untaken outcomes listed (TRULIC3005,
    /// #302): the fixture leaves them untaken on purpose.
    /// </summary>
    private static void AssertErrorsAreTheUntakenOutcomes(VerifyRun run, params string[] untaken) =>
        Assert.Equal(
            untaken,
            run.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}"));

    /// <summary>
    /// RETIRED, and kept as the fixed claim. <c>Inc(0)</c> is 1 and the row
    /// states 42, so the claim is false for every non-positive input. The
    /// encoder decided whether to assume callee checks from the ENCLOSING
    /// function's body alone, so <c>Guarded</c>'s <c>x &gt; 0</c> became the
    /// whole row's antecedent and the proof answered <c>Verified</c> while its
    /// conjecture twin answered <c>Failed</c> — the disagreement this pin was
    /// filed to record (#979).
    ///
    /// <para>The tier now assumes a callee's <c>check</c> under the condition
    /// that reaches the call, so the guard here is <c>n &gt; 0</c> and the
    /// assumed fact is the tautology <c>n &gt; 0 ⇒ x &gt; 0</c>, which excludes
    /// nothing; the else branch calls nobody and the claim is false there. Both
    /// tiers now report <c>Failed</c>, which is what this asserts. Reference
    /// §6.9.2 states the rule and
    /// <c>ProofRowCalleeCheckPipelineTests</c> measures it across the guard
    /// table.</para>
    /// </summary>
    [Fact]
    public void ProofRow_AssumesTheCalleeCheckUnderItsGuard_AndAgreesWithItsConjectureTwin()
    {
        WriteSource("antecedent.trulic", """
            module Audit.Antecedent

            error RangeError {
              TooSmall
            }

            pure Guarded(x: Integer): Integer
              rejects RangeError
              check x > 0 rejects RangeError.TooSmall
              verify "v" { (1) == 2 }
              verify "r" { (0) rejects RangeError.TooSmall }
            {
              return x + 1;
            }

            pure Inc(n: Integer): Integer
              verify "v" { (1) == 2 }
              verify "false for every n <= 0" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) } else { 42 }
              }
              verify "false for every n <= 0 sampled" forall (n) where n > -1000 && n < 1000 {
                (n) == if (n > 0) { Guarded(n) } else { 42 }
              }
            {
              return n + 1;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = Assert.Single(run.Results, r => r.EntryName == "forall_Inc_false_for_every_n____0");
        var conjecture = SamplerTier.Answer(run, "forall_Inc_false_for_every_n____0_sampled");

        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, proof.Reason);
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, conjecture.Reason);
    }

    /// <summary>
    /// <c>F(1)</c> produces <c>NotFound</c>; the row names <c>Forbidden</c>, so
    /// the row Fails and names both members. The row that states the member the
    /// call does produce stays Verified. That differential is the property: a
    /// rejects row runs a MEMBER check, not a rejection check (#967, #979).
    /// </summary>
    [Fact]
    public void RejectsRow_NamingABareVariant_FailsOnADifferentRejection()
    {
        WriteSource("bare.trulic", """
            module Audit.BareVariant

            error E {
              NotFound
              Forbidden
            }

            pure F(n: Integer): Integer
              rejects E
              verify "r" {
                (0) rejects NotFound
                (1) rejects Forbidden
              }
              verify "ok" { (2) == 2 }
            {
              if (n == 0) { reject E.NotFound; }
              if (n == 1) { reject E.NotFound; }
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertErrorsAreTheUntakenOutcomes(
            run,
            "TRULIC3005 (17,15): F: then branch of `if (n == 1)` (line 17) is reached by no verify row. The inputs (n = 1) reach it: `trulic compile fix` adds the row `(1) == ___`, and the expected value is yours to state");
        var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(3, rows.Count);

        var wrongMember = Assert.Single(rows, r => r.EntryName == "F_r_Case2");
        Assert.Equal(VerificationState.Failed, wrongMember.State);
        Assert.Equal("Forbidden", wrongMember.Expected);
        Assert.Equal("NotFound", wrongMember.Actual);

        Assert.All(
            rows.Where(r => r.EntryName != "F_r_Case2"),
            r => Assert.Equal(VerificationState.Verified, r.State));
    }

    /// <summary>
    /// A literal-payload arm covers one <c>Rect</c>, not every one, and no
    /// sibling arm closes the field, so TRULIC2077 names <c>Rect</c> at check
    /// time (#979). The code is a WARNING, so the run proceeds and the "big
    /// rect" row still reports <c>Unverified</c> carrying the host's message.
    /// <para><see cref="NonExhaustiveVariantMatch_IsRaised_WhenAVariantIsTrulyUncovered"/>
    /// is the positive control. Reference §4.7.6 states the rule; no command
    /// prints the <c>help:</c> line today, and
    /// <c>MessageSnapshotTests</c> renders it.</para>
    /// </summary>
    [Fact]
    public void PartialDestructuringPattern_DrawsTheVariantDiagnostic_AndTheRowStaysUnverified()
    {
        WriteSource("partial.trulic", """
            module Audit.PartialPattern

            union Shape {
              Rect(Width: Integer, Height: Integer)
              Circle(R: Integer)
            }

            pure Area(s: Shape): Integer
              verify "unit" { (Shape.Rect { Width: 1, Height: 1 }) == 1 }
              verify "circle" { (Shape.Circle(2)) == 12 }
              verify "big rect" { (Shape.Rect { Width: 2, Height: 2 }) == 4 }
            {
              return match s {
                Rect { Width: 1, Height: 1 } => 1
                Circle(r) => r * r * 3
              };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var diagnostic = Assert.Single(
            run.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal("Match on 'Shape' does not cover variant 'Rect'", diagnostic.Message);
        Assert.Equal(
            "Arm 1 matches only some 'Rect' values because it constrains a field. "
            + "Add an unguarded wildcard (_) arm.",
            diagnostic.Help);

        // A warning does not stop the run, so the row the author has not fixed
        // yet still reaches the fallback and reports the host's message.
        var bigRect = Assert.Single(run.Results, r => r.EntryName == "Area_big_rect");
        Assert.Equal(VerificationState.Unverified, bigRect.State);
        Assert.Contains("Non-exhaustive match", bigRect.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The positive control for the pin above: the same observable, reached
    /// through the same runner, on a match that omits a variant outright.
    /// Without it, a green pin could mean the rule stopped running rather
    /// than that it still credits a partial pattern.
    /// </summary>
    [Fact]
    public void NonExhaustiveVariantMatch_IsRaised_WhenAVariantIsTrulyUncovered()
    {
        WriteSource("uncovered.trulic", """
            module Audit.UncoveredVariant

            union Shape {
              Rect(Width: Integer, Height: Integer)
              Circle(R: Integer)
            }

            pure Area(s: Shape): Integer
              verify "unit" { (Shape.Rect { Width: 1, Height: 1 }) == 1 }
            {
              return match s {
                Rect(w, h) => w * h
              };
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Contains(
            run.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    /// <summary>The body both Decimal tiers answer for. Scaling a sampled
    /// magnitude of one or more by 10³⁶ leaves the <c>Decimal</c> range, so the
    /// runtime throws on it. The factors are whole numbers, so the product adds
    /// no decimal places and the proof answers for the range alone (an
    /// eleventh power of <c>a</c> was the fixture once; it is now refused for
    /// the places it can need).</summary>
    private const string DecimalOverflowBody =
        "  return a * 1000000000000 * 1000000000000 * 1000000000000;";

    /// <summary>
    /// RETIRED, and kept as the fixed claim. The scaled value leaves the
    /// <c>Decimal</c> range and the host throws; the sampler's exception list
    /// did not hold that type, so the claim had no row at all (#979).
    ///
    /// <para>The seam classifies every exception a sample raises: a defect
    /// (ADR-0009's closed set) is a counter-example, so this reports
    /// <c>Failed</c> with the defect named. <c>ConjectureSamplerTotalityTests</c>
    /// measures the seam over the whole defect set plus a foreign exception;
    /// this pin measures the same fixture through the runner. The seed is the
    /// claim key, which carries the Logic Hash, so Phase 7.6 of
    /// <c>audit-2026-09-remediation-plan.md</c> reshuffles the sample stream
    /// under this pin without touching the sampler — the assertion therefore
    /// names the defect rather than a case index or a witness value.</para>
    ///
    /// <para>This is one half of the tier agreement #910 asks for. The Z3
    /// twin below states the other half, over the same body.</para>
    /// </summary>
    [Fact]
    public void ConjectureOverDecimal_ThatOverflows_ReportsFailed_WithTheDefectNamed()
    {
        WriteSource("overflow.trulic", $$"""
            module Audit.DecimalOverflow

            pure Pow(a: Decimal): Decimal
              verify "v" { (1.0) == 1.0 }
              verify "nonneg" forall (a) where a >= 0.0 {
                (a) >= 0.0
              }
            {
            {{DecimalOverflowBody}}
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var conjecture = SamplerTier.Answer(run, "forall_Pow_nonneg");
        Assert.Equal(VerificationState.Failed, conjecture.State);
        Assert.Contains("arithmetic overflow", conjecture.Message, StringComparison.Ordinal);
        Assert.Contains("Decimal range", conjecture.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// RETIRED, and kept as the fixed claim. The same body, discharged by the
    /// proof tier, reported <c>Verified</c> while the runtime threw on it:
    /// <c>TrackArithmetic</c> recorded an overflow obligation for integer
    /// arithmetic only, so the <c>Real</c> product carried no bound at all
    /// (#979).
    ///
    /// <para>The encoder states the <c>Decimal</c> value bound for a
    /// <c>Real</c> <c>+</c>, <c>-</c> and <c>*</c> (#910), and the bound is not
    /// provable here — <c>a</c> ranges over the whole type — so Z3 refuses with
    /// the bound-the-input hint ADR-0009 prescribes. Z3 reports what it cannot
    /// establish, and the SAT model behind that is a witness for the DEFECT,
    /// never for the claim. The refusal hands the claim to the sampler (#922),
    /// which reaches the overflow itself, so the row is <c>Failed</c> with the
    /// defect named and Z3's refusal is read off Z3 directly.</para>
    ///
    /// <para>The Z3 twin holds its OWN module rather than a second block
    /// beside the sampler's, so each verdict is read on its own row.</para>
    ///
    /// <para>The retirement is a VERDICT, so the verdict is what is asserted
    /// exactly. Phases 2 and 3 add diagnostics to fixtures shaped like this
    /// one, and none of them is this pin's answer, so the diagnostic set is
    /// asserted no wider than the refusal code this change raises.</para>
    /// </summary>
    [Fact]
    public void Z3OverDecimal_ThatOverflowsAtRunTime_RefusesForTheUnprovenDecimalBound_AndTheSamplerFails()
    {
        WriteSource("overflow-proof.trulic", $$"""
            module Audit.DecimalOverflowProof

            pure Pow(a: Decimal): Decimal
              verify "v" { (1.0) == 1.0 }
              verify "nonneg" forall (a) where a >= 0.0 {
                (a) >= 0.0
              }
            {
            {{DecimalOverflowBody}}
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Pow_nonneg");
        Assert.Equal(VerificationState.Failed, claim.State);
        Assert.NotNull(claim.SampledCases);
        Assert.Contains("arithmetic overflow", claim.Message, StringComparison.Ordinal);

        // Z3's own half: it refuses, naming the unproven bound and the remedy.
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(
            File.ReadAllText(Path.Combine(_tempDir, "overflow-proof.trulic")));
        var fn = module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single();
        var z3 = Trulic.Verification.Smt.ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
        Assert.Equal(Trulic.Verification.Smt.ProofDischargeEngine.Outcome.Refused, z3.Outcome);
        Assert.Contains("Decimal range", z3.Detail, StringComparison.Ordinal);
        Assert.Contains("where", z3.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// Entity <c>==</c> compares identity, which ADR-0021 settles for the
    /// language. In a verify row it means an author who wrote the fields out
    /// is told the row holds when only the identity matched: the two sides
    /// differ in <c>Total</c> and the row reports Verified.
    ///
    /// <para>The retirement is a DIAGNOSTIC and the verdict stays Verified —
    /// ADR-0021 settles the comparison — so the silence is the half that has
    /// to be pinned, and it cannot be pinned by naming a code. TRULIC2079 is
    /// Error-severity and forbids its comparison outright; an entity <c>==</c>
    /// that is legal by design cannot be answered by a forbid rule, so the fix
    /// is an advisory under a code that does not exist yet, and a pin naming
    /// TRULIC2079 would stay green through it.</para>
    ///
    /// <para>The observable is therefore the SITE, not a code: no diagnostic of
    /// any code or severity is located on the verify row. That is the narrowest
    /// thing that still reddens for a code nobody has written. It is wider than
    /// the sibling <see cref="ReduceOverAnEmptyList_ReachesRunTime_OutsideTheClosedDefectSet"/>
    /// allows itself, and the asymmetry is intended: that pin's retirement is a
    /// message, so it can afford to ignore diagnostics below Error, while this
    /// one has nothing but the site to watch. The cost is named rather than
    /// hidden — any future rule that reports AT this row, on any code, is a
    /// false red here, and a rule that reports elsewhere in the module is not.
    /// The row's line is derived from the fixture rather than counted by
    /// hand.</para>
    ///
    /// <para><see cref="TraitOperandEquality_IsRaised_OnAVerifyRow"/> is the
    /// positive control, and it reaches the same site: a trait-returning
    /// function's <c>== value</c> row is the one shape that lands TRULIC2079 on
    /// a row rather than in a body walk.</para>
    /// </summary>
    [Fact]
    public void EntityEqualityInAVerifyRow_ComparesIdentityOnly_AndReportsVerified()
    {
        WriteSource("entity-equality.trulic", EntityEqualityRow);

        var run = VerifyRunner.Run(_tempDir);

        var rowLine = LineOf(EntityEqualityRow, RowMarker);
        Assert.DoesNotContain(run.Diagnostics, d => d.Location.Line == rowLine);
        var row = Assert.Single(run.Results, r => r.EntryName == "Same_differs_in_Total");
        Assert.Equal(VerificationState.Verified, row.State);
    }

    /// <summary>
    /// The positive control for the pin above, and it controls the SITE rather
    /// than the code: a trait-returning function with a <c>== value</c> row
    /// puts TRULIC2079 on the verify row itself. So a diagnostic can reach that
    /// site through this runner, and the pin's silence is the entity rule's
    /// silence rather than a site nothing ever lands on.
    ///
    /// <para>The operand shape matters. A <c>Boolean</c>-returning function
    /// with <c>a == b</c> in its BODY also raises TRULIC2079, but from the
    /// expression walk — the row check returns at its success-type guard — so
    /// it would control a different owner than the pin measures.</para>
    /// </summary>
    [Fact]
    public void TraitOperandEquality_IsRaised_OnAVerifyRow()
    {
        WriteSource("trait-equality.trulic", TraitEqualityRow);

        var run = VerifyRunner.Run(_tempDir);

        var diagnostic = Assert.Single(
            run.Diagnostics, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(LineOf(TraitEqualityRow, RowMarker), diagnostic.Location.Line);
    }

    /// <summary>
    /// The two fixtures above, held as text so the pin and its control can
    /// DERIVE the verify row's line rather than carry a hand-counted one that
    /// a later edit to the fixture would silently move.
    /// </summary>
    private const string RowMarker = "==";

    private const string EntityEqualityRow = """
        module Audit.EntityEquality

        entity Order(Id) {
          Id: String
          Total: Integer
        }

        pure Same(o: Order): Order
          verify "differs in Total" {
            (Order { Id: "X", Total: 1 }) == Order { Id: "X", Total: 999 }
          }
        {
          return o;
        }
        """;

    private const string TraitEqualityRow = """
        module Audit.TraitEquality

        trait Auditable {
          Recorded: Integer
        }

        shape Log : Auditable {
          Recorded: Integer
        }

        pure MakeAudit(n: Integer): Auditable
          verify "eq" {
            (5) == Log { Recorded: 5 }
          }
        {
          return Log { Recorded: n };
        }
        """;

    /// <summary>
    /// The 1-based line carrying <paramref name="marker"/>, which must occur on
    /// exactly one line. Taking the FIRST match would let a later edit — a
    /// <c>check</c> clause, a guard, a second row — move the derived line off
    /// the verify row and leave the pin passing against the wrong one, which is
    /// the silence the derivation exists to prevent.
    /// </summary>
    private static int LineOf(string source, string marker)
    {
        var lines = source.Split('\n');
        var carrying = lines
            .Select((text, index) => (Text: text, Line: index + 1))
            .Where(candidate => candidate.Text.Contains(marker, StringComparison.Ordinal))
            .ToList();

        var only = Assert.Single(carrying);
        return only.Line;
    }

    /// <summary>
    /// The reference §3.11 says the defect category is closed: arithmetic
    /// overflow, division by zero, out-of-bounds indexing. <c>.reduce</c>
    /// over an empty list is none of the three and reaches run time, where
    /// the host answers with the same exception type the language uses for an
    /// absent option and a non-exhaustive match — so the row's message names
    /// no defect a rule author could act on.
    ///
    /// <para>The message is the observable, asserted WHOLE, so naming the
    /// defect reddens this pin even if the host detail is kept alongside it.
    /// The other retirement path — a diagnostic on the unguarded receiver —
    /// has no code to name today, so it cannot be asserted the way the
    /// entity-equality pin asserts TRULIC2079; when that code is declared,
    /// this pin gains its absence. The diagnostic set is left at "no error"
    /// rather than empty: this fixture is exactly the shape Phase 2 adds an
    /// intrinsic-receiver rule to, and that rule is not this pin's
    /// answer.</para>
    ///
    /// <para>The asserted text is the host's, not Trulic's: it is the BCL's
    /// message for an empty aggregate, so a runtime bump or a non-invariant
    /// culture reddens this pin without the emitter or the defect set having
    /// moved. The culture half is closed — the assertion runs with both
    /// cultures fixed to invariant, so a contributor's locale cannot answer
    /// for the pin — and the runtime half is not, so a red here is checked
    /// against the runtime version before it is read as the fix.</para>
    /// </summary>
    [Fact]
    public void ReduceOverAnEmptyList_ReachesRunTime_OutsideTheClosedDefectSet()
    {
        WriteSource("empty-reduce.trulic", """
            module Audit.EmptyReduce

            pure SumOf(xs: List<Integer>): Integer
              verify "empty" { ([]) == 0 }
            {
              return xs.reduce(a => b => a + b);
            }
            """);

        WithInvariantMessages(() =>
        {
            var run = VerifyRunner.Run(_tempDir);

            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            var row = Assert.Single(run.Results, r => r.EntryName == "SumOf_empty");
            Assert.Equal(VerificationState.Unverified, row.State);
            Assert.Equal("Sequence contains no elements", row.Message);
        });
    }

    /// <summary>
    /// <c>.Length</c> is an <c>Integer</c>, and it lowers to the C# type of
    /// <c>Integer</c> (#1083, #973). So a product the language types as 64-bit
    /// stays 64-bit with five elements, and the row verifies. This pin was an
    /// <c>Unverified</c> overflow at 32 bits while <c>.Length</c> lowered to
    /// an <c>int</c>.
    /// </summary>
    [Fact]
    public void LengthArithmetic_Is64Bit_AndVerifies()
    {
        WriteSource("length-overflow.trulic", """
            module Audit.LengthOverflow

            pure Scaled(xs: List<Integer>): Integer
              verify "five" { ([1, 2, 3, 4, 5]) == 5000000000000 }
            {
              return xs.Length * 1000000 * 1000000;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var row = Assert.Single(run.Results, r => r.EntryName == "Scaled_five");
        Assert.Equal(VerificationState.Verified, row.State);
    }

    private void WriteSource(string name, string source) =>
        File.WriteAllText(Path.Combine(_tempDir, name), source);

    /// <summary>
    /// Runs <paramref name="pin"/> with both cultures fixed to invariant.
    /// The two pins that assert a host exception's text read a resource the
    /// BCL localizes, so without this a contributor's locale reddens them
    /// while the runtime and the defect are both unchanged. BOTH are set:
    /// <c>CurrentUICulture</c> selects the resource, and
    /// <c>CurrentCulture</c> reaches the formatting a message can interpolate
    /// — the same pair <c>RuntimeCultureFormattingTests</c> fixes, for the
    /// same reason. What is left sensitive is a RUNTIME message change, which
    /// is the coupling each docstring names.
    /// </summary>
    private static void WithInvariantMessages(Action pin)
    {
        var previousUi = CultureInfo.CurrentUICulture;
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try { pin(); }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previous;
        }
    }
}
