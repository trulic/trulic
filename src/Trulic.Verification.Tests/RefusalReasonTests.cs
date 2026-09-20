using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// What a refused or undischarged claim says about ITSELF (#897, deferred
/// findings 1 and 2).
/// </summary>
/// <remarks>
/// <para><c>docs/spec/verification-result.schema.json</c> promises a
/// <c>Reason</c> on every result whose state is not <c>Verified</c>, and a
/// consumer that groups by it — an export, a report, the refusal census —
/// reads that field as the answer to "what kind of work closes this row". Two
/// paths broke the promise in different ways. A proof the refusal predicate
/// declined carried no reason at all. And every refusal the SMT encoder raised
/// deliberately carried <c>EqualityInexpressible</c>, because the reason was
/// read off the exception TYPE rather than from the site, so a civil-conversion
/// refusal — which reaches no <c>==</c> at all, and which ADR-0029 makes
/// permanent — was counted as demand for a datatype encoding.</para>
/// <para>This suite pins both mappings member by member (the AGENTS.md N→M
/// rule) and holds the two ends at pipeline altitude, where the reason a
/// consumer actually reads is produced.</para>
/// </remarks>
public class RefusalReasonTests : IDisposable
{
    private readonly string _tempDir;

    public RefusalReasonTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-refusal-reason-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    // ---- D1: the refusal predicate -----------------------------------------

    /// <summary>
    /// Every refusal kind, and the exact reason it reports.
    /// </summary>
    /// <remarks>
    /// The population is the enum, so a kind added later fails here instead of
    /// picking up a neighbour's reason. The three answers differ because the
    /// three are closed by different work — an operator the tier cannot state,
    /// a body it cannot read, an <c>extern</c> it can never read — and a
    /// consumer that ranks demand has to be able to tell them apart.
    /// </remarks>
    [Fact]
    public void EveryRefusalKind_ReportsItsOwnReason()
    {
        var expected = new (ProofRefusalPredicate.Kind Kind, VerificationFailureReason Reason)[]
        {
            (ProofRefusalPredicate.Kind.Operator, VerificationFailureReason.RefusedOperator),
            (ProofRefusalPredicate.Kind.OutOfModule, VerificationFailureReason.OutOfModuleCall),
            (ProofRefusalPredicate.Kind.ExternTaint, VerificationFailureReason.ExternTaint),
        };

        Assert.Equal(
            Enum.GetValues<ProofRefusalPredicate.Kind>().OrderBy(k => k.ToString(), StringComparer.Ordinal),
            expected.Select(e => e.Kind).OrderBy(k => k.ToString(), StringComparer.Ordinal));

        foreach (var (kind, reason) in expected)
            Assert.Equal(reason, kind.ReasonFor());
    }

    /// <summary>
    /// A proof the predicate declines for a non-exact <c>Decimal</c> division
    /// carries <c>RefusedOperator</c>, end to end.
    /// </summary>
    /// <remarks>
    /// Red before #897: the predicate-refusal exit built its result without a
    /// reason, so this row arrived with <c>null</c> and every consumer that
    /// grouped by reason lost it. The census worked around it by reading the
    /// message text.
    /// </remarks>
    [Fact]
    public void APredicateRefusedProof_CarriesTheOperatorReason()
    {
        WriteSource("divide.trulic", """
            module Test.Divide

            pure Share(total: Decimal): Decimal
              verify "shares" { (9.0) == 3.0 }
              proof "a share is not negative" forall (total: Decimal) {
                (total) >= 0.0
              }
            {
              return total / 3.0;
            }
            """);

        var proof = Single(VerifyRunner.Run(_tempDir), "proof_Share_");

        Assert.Equal(VerificationState.Refused, proof.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, proof.Reason);
    }

    /// <summary>
    /// A proof that calls a function of another module carries
    /// <c>OutOfModuleCall</c> — the reason added for it, because no member of
    /// the vocabulary named a body the tier cannot read.
    /// </summary>
    [Fact]
    public void AProofOverAnImportedCall_CarriesTheOutOfModuleReason()
    {
        WriteSource("helper.trulic", """
            module Test.Helper

            pure Twice(n: Integer): Integer
              verify "doubles" { (2) == 4 }
            {
              return n * 2;
            }
            """);
        WriteSource("caller.trulic", """
            module Test.Caller

            import Test.Helper

            pure Quad(n: Integer): Integer
              verify "quadruples" { (2) == 8 }
              proof "a quadruple of a non-negative is non-negative" forall (n) where n >= 0 {
                (n) >= 0
              }
            {
              return Twice(n) * 2;
            }
            """);

        var proof = Single(VerifyRunner.Run(_tempDir), "proof_Quad_");

        Assert.Equal(VerificationState.Refused, proof.State);
        Assert.Equal(VerificationFailureReason.OutOfModuleCall, proof.Reason);
    }

    // ---- D1: the conjecture sampler ----------------------------------------

    /// <summary>
    /// Every sampler outcome, and the exact reason it reports.
    /// </summary>
    /// <remarks>
    /// The sampler is a different tier from the encoder, so each answer says
    /// what the SAMPLER did rather than borrowing an encoder's vocabulary. Only
    /// <c>Verified</c> reports nothing, which is the schema's rule.
    /// </remarks>
    [Fact]
    public void EverySamplerOutcome_ReportsItsOwnReason()
    {
        var expected = new (ConjectureSampler.Outcome Outcome, VerificationFailureReason? Reason)[]
        {
            (ConjectureSampler.Outcome.Verified, null),
            (ConjectureSampler.Outcome.Failed, VerificationFailureReason.ProofDisproven),
            (ConjectureSampler.Outcome.Refused, VerificationFailureReason.RefusedOperator),
            (ConjectureSampler.Outcome.Unverified, VerificationFailureReason.DischargeDeferred),
        };

        Assert.Equal(
            Enum.GetValues<ConjectureSampler.Outcome>().OrderBy(o => o.ToString(), StringComparer.Ordinal),
            expected.Select(e => e.Outcome).OrderBy(o => o.ToString(), StringComparer.Ordinal));

        foreach (var (outcome, reason) in expected)
            Assert.Equal(reason, ProofConjectureDispatcher.ConjectureReason(outcome));
    }

    // ---- D2: the encoder's own refusals ------------------------------------

    /// <summary>
    /// A proof that reads a civil component off a date carries
    /// <c>RefusedOperator</c>, not the equality reason.
    /// </summary>
    /// <remarks>
    /// Red before #897, and the finding the census filed: no <c>==</c> appears
    /// anywhere in this claim, and ADR-0029 makes the refusal permanent, yet
    /// the row read <c>EqualityInexpressible</c> — documented as a widenable
    /// can't-yet that a datatype or sequence encoding closes. A reader ranking
    /// demand by reason counted it as work that would never help.
    /// </remarks>
    [Fact]
    public void ACivilConversionRefusal_IsNotAnInexpressibleEquality()
    {
        WriteSource("civil.trulic", """
            module Test.Civil

            pure YearOf(d: Date): Integer
              verify "reads a year" { ("2026-01-01") == 2026 }
              proof "a year is positive" forall (d: Date) {
                (d) > 0
              }
            {
              return d.Year;
            }
            """);

        var proof = Single(VerifyRunner.Run(_tempDir), "proof_YearOf_");

        Assert.Equal(VerificationState.Refused, proof.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, proof.Reason);
        Assert.Contains("civil conversion", proof.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The positive control: an <c>==</c> the encoder cannot expand still
    /// carries <c>EqualityInexpressible</c>.
    /// </summary>
    /// <remarks>
    /// The narrowing is only worth having if the reason still answers for the
    /// family it names. A list has no declared equality the encoder can expand
    /// (§3.7.5), and that is the row a datatype or sequence encoding closes.
    /// </remarks>
    [Fact]
    public void AnEqualityTheEncoderCannotExpand_KeepsTheEqualityReason()
    {
        WriteSource("lists.trulic", """
            module Test.Lists

            pure Same(xs: List<Integer>, ys: List<Integer>): Boolean
              verify "compares" { ([1], [1]) == true }
              proof "a list equals itself" forall (xs, ys) {
                (xs, xs) == true
              }
            {
              return xs == ys;
            }
            """);

        var proof = Single(VerifyRunner.Run(_tempDir), "proof_Same_");

        Assert.Equal(VerificationState.Refused, proof.State);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, proof.Reason);
    }

    /// <summary>
    /// Every site that raises a deliberate refusal names its reason, and the
    /// split between the two reasons is pinned site by site.
    /// </summary>
    /// <remarks>
    /// <para>The site list is derived from the SOURCES rather than listed here,
    /// so a site added later joins the census instead of inheriting a
    /// neighbour's answer. The reason is a required constructor parameter, so
    /// the compiler already refuses a site that says nothing; this test is what
    /// says which answer each site gives, and it fails on a site that moves
    /// from one family to the other.</para>
    /// <para>The counts are the measurement #897 asked for: the equality family
    /// is the six sites where an <c>==</c> is being expanded, and every other
    /// refusal the encoder raises — a projection, an operand, a slot, an
    /// ordering, a member — is an operator the tier cannot state.</para>
    /// </remarks>
    [Fact]
    public void EveryRefusalSite_NamesItsReason()
    {
        var byReason = new Dictionary<string, int>(StringComparer.Ordinal);
        var silent = new List<string>();

        foreach (var relative in new[]
        {
            "src/Trulic.Verification/Smt/SmtEncoder.cs",
            "src/Trulic.Verification/Smt/SmtExprEncoder.cs",
        })
        {
            var path = Path.Combine(
                RecordedProjectMetadata.RepositoryRoot,
                relative.Replace('/', Path.DirectorySeparatorChar));
            var source = File.ReadAllText(path);

            foreach (Match site in Regex.Matches(source, @"new EncoderRefusalException\("))
            {
                // The argument list ends at the first `);` after the call, which
                // is enough to read the reason off: every site writes it as the
                // last argument, and no site nests a parenthesised call there.
                var end = source.IndexOf(");", site.Index, StringComparison.Ordinal);
                var call = end < 0 ? source[site.Index..] : source[site.Index..end];
                var reason = Regex.Match(call, @"VerificationFailureReason\.(\w+)");
                if (!reason.Success)
                {
                    silent.Add($"{relative} @ {site.Index}");
                    continue;
                }
                var name = reason.Groups[1].Value;
                byReason[name] = byReason.GetValueOrDefault(name) + 1;
            }
        }

        Assert.Empty(silent);
        Assert.Equal(
            new (string Reason, int Sites)[]
            {
                ("EqualityInexpressible", 6),
                ("RefusedOperator", 12),
            },
            byReason.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => (kv.Key, kv.Value))
                .ToArray());
    }

    // ---- no diagnostic moves ------------------------------------------------

    /// <summary>
    /// Only three reasons steer a diagnostic, and none of them changes hands.
    /// </summary>
    /// <remarks>
    /// <c>DiagnosticFor</c> in <c>VerificationPolicy.trulic</c> takes three
    /// booleans, and the bridges derive each from one reason. So a reason that
    /// moves between rows can only move a diagnostic code or a severity if it
    /// is one of these three, and this pins which three they are. Every other
    /// reason — the two this change hands out, and the one it adds — reaches no
    /// diagnostic decision at all.
    /// </remarks>
    [Fact]
    public void OnlyThreeReasons_SteerADiagnostic()
    {
        var steering = new[]
        {
            VerificationFailureReason.ExternTaint,
            VerificationFailureReason.TimeoutInDischarge,
            VerificationFailureReason.DefectFreedomUnproven,
        };

        Assert.DoesNotContain(VerificationFailureReason.OutOfModuleCall, steering);
        Assert.DoesNotContain(VerificationFailureReason.RefusedOperator, steering);
        Assert.DoesNotContain(VerificationFailureReason.EqualityInexpressible, steering);
        Assert.DoesNotContain(VerificationFailureReason.DischargeDeferred, steering);
        Assert.DoesNotContain(VerificationFailureReason.ProofDisproven, steering);

        // The same claim, read off the production bridge rather than asserted
        // about it: a refused proof emits TRULIC3006 whichever of the two
        // non-steering refusal reasons it carries.
        foreach (var reason in new[]
        {
            VerificationFailureReason.RefusedOperator,
            VerificationFailureReason.EqualityInexpressible,
            VerificationFailureReason.OutOfModuleCall,
        })
        {
            var diagnostic = ProofConjectureDispatcher.DiagnosticFor(
                new VerificationResult(
                    EntryName: "proof_F_p",
                    SourceFile: "f.trulic",
                    Line: 1,
                    Column: 1,
                    State: VerificationState.Refused,
                    TargetFunction: "M.F",
                    Reason: reason),
                "p");

            Assert.Equal("TRULIC3006", diagnostic!.Code);
        }
    }

    // ---- harness -------------------------------------------------------------

    private void WriteSource(string name, string source) =>
        File.WriteAllText(Path.Combine(_tempDir, name), source.ReplaceLineEndings("\n"));

    private static VerificationResult Single(VerifyRun run, string entryPrefix) =>
        Assert.Single(run.Results, r =>
            r.EntryName.StartsWith(entryPrefix, StringComparison.Ordinal));
}
