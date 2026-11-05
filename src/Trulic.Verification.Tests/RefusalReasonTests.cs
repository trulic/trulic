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
/// paths broke the promise in different ways. A claim the refusal predicate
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
    /// A claim the predicate declines for a non-exact <c>Decimal</c> division
    /// carries <c>RefusedOperator</c>, end to end, and keeps it once sampled.
    /// </summary>
    /// <remarks>
    /// Red before #897: the predicate-refusal exit built its result without a
    /// reason, so this row arrived with <c>null</c> and every consumer that
    /// grouped by reason lost it. The census worked around it by reading the
    /// message text.
    /// </remarks>
    [Fact]
    public void APredicateRefusedClaim_CarriesTheOperatorReason()
    {
        WriteSource("divide.trulic", """
            module Test.Divide

            pure Share(total: Decimal): Decimal
              verify "shares" { (9.0) == 3.0 }
              verify "a share is not negative" forall (total: Decimal) where total >= 0.0 {
                (total) >= 0.0
              }
            {
              return total / 3.0;
            }
            """);

        var claim = Single(VerifyRunner.Run(_tempDir), "forall_Share_");

        // Z3 refuses the non-exact division and the sampler then holds the
        // claim (#922). The sampled row keeps Z3's reason, so a consumer that
        // groups by reason still sees why the claim is not proven.
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.NotNull(claim.SampledCases);
        Assert.Equal(VerificationFailureReason.RefusedOperator, claim.Reason);
    }

    /// <summary>
    /// A claim that calls a function of another module carries
    /// <c>OutOfModuleCall</c> — the reason added for it, because no member of
    /// the vocabulary named a body the tier cannot read.
    /// </summary>
    [Fact]
    public void AClaimOverAnImportedCall_CarriesTheOutOfModuleReason()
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
              verify "a quadruple of a non-negative is non-negative" forall (n) where n >= 0 {
                (n) >= 0
              }
            {
              return Twice(n) * 2;
            }
            """);

        var proof = Single(VerifyRunner.Run(_tempDir), "forall_Quad_");

        Assert.Equal(VerificationState.Refused, proof.State);
        Assert.Equal(VerificationFailureReason.OutOfModuleCall, proof.Reason);
    }

    // ---- D1: the sampler ---------------------------------------------------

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
            (ConjectureSampler.Outcome.Unverified, VerificationFailureReason.DischargeDeferred),
        };

        Assert.Equal(
            Enum.GetValues<ConjectureSampler.Outcome>()
                .Where(o => o != ConjectureSampler.Outcome.Refused)
                .OrderBy(o => o.ToString(), StringComparer.Ordinal),
            expected.Select(e => e.Outcome).OrderBy(o => o.ToString(), StringComparer.Ordinal));

        foreach (var (outcome, reason) in expected)
            Assert.Equal(reason, ProofConjectureDispatcher.ConjectureReason(outcome, declined: null));
    }

    /// <summary>
    /// Every decline a refused sampling can be, and the exact reason it
    /// reports.
    /// </summary>
    /// <remarks>
    /// <para>One outcome, four declines, and they are not one family. An
    /// <c>extern</c> target is the boundary Z3 reports as extern taint,
    /// and a body-less target is a body the tier cannot read — the two
    /// distinctions this change exists to draw. Giving all four
    /// <c>RefusedOperator</c> told a reader that a missing generator and a
    /// vacuous <c>where</c> were demand for a wider expression encoder, which
    /// is the harm the equality reason was doing.</para>
    /// <para>The population is the enum, so a decline added later fails here
    /// rather than picking up a neighbour's reason, and a refusal that names no
    /// decline throws rather than defaulting into one bucket.</para>
    /// </remarks>
    [Fact]
    public void EverySamplerDecline_ReportsItsOwnReason()
    {
        var expected = new (ConjectureSampler.Decline Decline, VerificationFailureReason Reason)[]
        {
            (ConjectureSampler.Decline.ExternTarget, VerificationFailureReason.ExternTaint),
            (ConjectureSampler.Decline.BodylessTarget, VerificationFailureReason.OutOfModuleCall),
            (ConjectureSampler.Decline.BindingDomain, VerificationFailureReason.DischargeDeferred),
            (ConjectureSampler.Decline.NoSampleReached, VerificationFailureReason.DischargeDeferred),
        };

        Assert.Equal(
            Enum.GetValues<ConjectureSampler.Decline>().OrderBy(d => d.ToString(), StringComparer.Ordinal),
            expected.Select(e => e.Decline).OrderBy(d => d.ToString(), StringComparer.Ordinal));

        foreach (var (decline, reason) in expected)
        {
            Assert.Equal(
                reason,
                ProofConjectureDispatcher.ConjectureReason(ConjectureSampler.Outcome.Refused, decline));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ProofConjectureDispatcher.ConjectureReason(ConjectureSampler.Outcome.Refused, declined: null));
    }

    /// <summary>
    /// The sampler's answer to a binding it cannot draw is a deferred
    /// discharge, from a real run — not an operator the tier could not state.
    /// </summary>
    /// <remarks>
    /// Red before the repair batch, where it read <c>RefusedOperator</c>. A raw
    /// <c>String</c> is not in the day-one generator set (#279); nothing about
    /// this claim is an operator, and the work that closes it is a generator.
    /// This is the corpus-reachable one of the four declines, so it is the one
    /// held at pipeline altitude; the other three are pinned on the mapping and
    /// at each site.
    /// </remarks>
    [Fact]
    public void AClaimTheSamplerCannotDraw_IsNotAnOperatorRefusal()
    {
        WriteSource("draw.trulic", """
            module Test.Draw

            pure Echo(s: String): String
              verify "echoes" { ("a") == "a" }
              verify "an echo is its input" forall (s: String) {
                (s) == s
              }
            {
              return s;
            }
            """);

        // Z3 proves `s == s`, so the pipeline never samples this claim. The
        // sampler's own answer is the one this pins.
        var sampled = SamplerTier.Answer(VerifyRunner.Run(_tempDir), "forall_Echo_an_echo_is_its_input");

        Assert.Equal(VerificationState.Refused, sampled.State);
        Assert.Equal(VerificationFailureReason.DischargeDeferred, sampled.Reason);
    }

    /// <summary>
    /// Every site the sampler declines from names WHICH decline it is.
    /// </summary>
    /// <remarks>
    /// The same shape as the encoder's site census, and for the same reason: a
    /// site that named no decline would throw at the mapping, so the compiler
    /// does not catch it and a corpus that never reaches that site would not
    /// either. The site list is derived from the source, so a decline added
    /// later joins the count rather than escaping it.
    /// </remarks>
    [Fact]
    public void EverySamplerDeclineSite_NamesItsDecline()
    {
        var path = Path.Combine(
            RecordedProjectMetadata.RepositoryRoot,
            Path.Combine("src", "Trulic.Verification", "Smt", "ConjectureSampler.cs"));
        var source = File.ReadAllText(path);

        var silent = new List<int>();
        var sites = 0;
        foreach (Match site in Regex.Matches(source, @"new Result\(Outcome\.Refused,"))
        {
            sites++;
            var end = source.IndexOf(");", site.Index, StringComparison.Ordinal);
            var call = end < 0 ? source[site.Index..] : source[site.Index..end];
            if (!call.Contains("Decline.", StringComparison.Ordinal)) silent.Add(site.Index);
        }

        // Six: the record binding a field with no generator refuses (#751)
        // joins the five.
        Assert.Equal(6, sites);
        Assert.Empty(silent);
    }

    // ---- D2: the encoder's own refusals ------------------------------------

    /// <summary>
    /// A claim that reads a civil component off a date carries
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
              verify "a year is positive" forall (d: Date) {
                (d) > 0
              }
            {
              return d.Year;
            }
            """);

        var proof = Single(VerifyRunner.Run(_tempDir), "forall_YearOf_");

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
              verify "a list equals itself" forall (xs, ys) {
                (xs, xs) == true
              }
            {
              return xs == ys;
            }
            """);

        var proof = Single(VerifyRunner.Run(_tempDir), "forall_Same_");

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
    /// is the seven sites where an <c>==</c> is being expanded (the seventh is
    /// the budget of a payload-free union's variant equality, #744), and every other
    /// refusal the encoder raises — a projection, an operand, a slot, an
    /// ordering, a member — is an operator the tier cannot state.</para>
    /// </remarks>
    [Fact]
    public void EveryRefusalSite_NamesItsReason()
    {
        var byReason = new Dictionary<string, int>(StringComparer.Ordinal);
        var silent = new List<string>();

        // The FILES are derived too (review N1). A site added in a third file
        // would carry a reason — the constructor requires one — but would not
        // join this census, so the sweep is the whole project rather than the
        // two files that happen to raise the exception today.
        var project = Path.Combine(
            RecordedProjectMetadata.RepositoryRoot,
            Path.Combine("src", "Trulic.Verification"));
        var sources = Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

        // Anti-vacuity: the axis is the project, so a sweep that found no file
        // would pass while asserting nothing.
        Assert.True(sources.Count > 20, $"only {sources.Count} source file(s) swept");

        foreach (var path in sources)
        {
            var source = File.ReadAllText(path);
            var relative = Path.GetRelativePath(RecordedProjectMetadata.RepositoryRoot, path);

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
                // 9 -> 10: a payload field whose type does not resolve, in a
                // union's equality (#744).
                ("EqualityInexpressible", 10),
                // 12 -> 13: an assumed inexact Decimal product (#910); 13 -> 15:
                // a payload case's field with no sort, or a value of another
                // sort (#744); 15 -> 17: a record literal that does not name
                // each field once, or a field with no sort (#744); 17 -> 18: a
                // built case's or record's field value of a form this tier does
                // not encode (#744, recheck R5); 18 -> 19: a capability-bearing
                // row is refused before any supplied input disappears (#748).
                ("RefusedOperator", 19),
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
        // Every reason, through the production bridge, in both states a
        // diagnostic-bearing claim can reach. A reason STEERS when the code or
        // the severity it produces differs from what a reason-less row of the
        // same state produces. The set is derived, so a bridge that starts
        // reading a fourth reason reddens this rather than passing (review N2).
        static string Rendered(VerificationFailureReason? reason, VerificationState state)
        {
            var diagnostic = ProofConjectureDispatcher.DiagnosticFor(
                new VerificationResult(
                    EntryName: "forall_F_p",
                    SourceFile: "f.trulic",
                    Line: 1,
                    Column: 1,
                    State: state,
                    TargetFunction: "M.F",
                    Reason: reason),
                "p");
            return diagnostic is null ? "(none)" : $"{diagnostic.Code}/{diagnostic.Severity}";
        }

        var states = new[] { VerificationState.Refused, VerificationState.Unverified };
        var steering = Enum.GetValues<VerificationFailureReason>()
            .Where(reason => states.Any(state => Rendered(reason, state) != Rendered(null, state)))
            .OrderBy(reason => reason.ToString(), StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                VerificationFailureReason.DefectFreedomUnproven,
                VerificationFailureReason.ExternTaint,
                VerificationFailureReason.TimeoutInDischarge,
            },
            steering);

        // Named as well as counted: a refused claim emits TRULIC3006 whichever
        // of the reasons this change hands out it carries.
        foreach (var reason in new[]
        {
            VerificationFailureReason.RefusedOperator,
            VerificationFailureReason.EqualityInexpressible,
            VerificationFailureReason.OutOfModuleCall,
            VerificationFailureReason.DischargeDeferred,
        })
        {
            Assert.Equal("TRULIC3006/Warning", Rendered(reason, VerificationState.Refused));
        }
    }

    // ---- harness -------------------------------------------------------------

    private void WriteSource(string name, string source) =>
        File.WriteAllText(Path.Combine(_tempDir, name), source.ReplaceLineEndings("\n"));

    private static VerificationResult Single(VerifyRun run, string entryPrefix) =>
        Assert.Single(run.Results, r =>
            r.EntryName.StartsWith(entryPrefix, StringComparison.Ordinal));
}
