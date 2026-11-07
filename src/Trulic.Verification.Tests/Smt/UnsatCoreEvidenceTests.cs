using System.Linq;
using System.IO;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Microsoft.Z3;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class UnsatCoreEvidenceTests
{
    private const string ContradictorySource = """
        module T

        pure Identity(n: Integer): Integer
          verify "identity" {
            (1) == 1
          }
          verify "contradictory domain" forall (n) where n > 0 && n < 0 {
            (n) == n
          }
        {
          return n;
        }
        """;

    [Fact]
    public void ContradictoryWhereClause_KeepsVacuousEvidence_AndReportsTrulic3025()
    {
        var module = TrulicParser.Parse(ContradictorySource);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var output = ProofConjectureDispatcher.Run(
            [module], ["t.trulic"], collectProofEvidence: true);
        var result = Assert.Single(output.Results, r =>
            r.EntryName.StartsWith("forall_", System.StringComparison.Ordinal));

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(ProofEvidenceAvailability.Available, result.ProofEvidence!.Availability);
        var evidence = Assert.Single(result.ProofEvidence.Obligations);
        Assert.True(evidence.IsVacuous);
        Assert.Equal(8, evidence.Line);
        Assert.Equal(["where clause"], evidence.CoreAssumptions.Select(a => a.Name));
        Assert.Empty(evidence.UnusedAssumptions);
        // The evidence stays on the result. The diagnostic is the run's
        // check of the proof (#1049): no input reaches the claim's domain,
        // so it is the error TRULIC3025, in place of the TRULIC3018 note.
        Assert.Equal(
            "Proof 'contradictory domain' on `T.Identity` is vacuously verified: "
                + "obligation at line 8 has contradictory assumptions (where clause at line 7)",
            result.Message);
        Assert.Equal(CrossCheckKind.EmptyDomain, result.CrossCheck?.Kind);
        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal("TRULIC3025", diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void DefaultDischarge_DoesNotCollectEvidence()
    {
        var module = TrulicParser.Parse(ContradictorySource);

        var output = ProofConjectureDispatcher.Run([module], ["t.trulic"]);
        var result = Assert.Single(output.Results, r =>
            r.EntryName.StartsWith("forall_", System.StringComparison.Ordinal));

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Null(result.ProofEvidence);
        Assert.DoesNotContain(output.Diagnostics, d => d.Code == "TRULIC3018");
    }

    [Fact]
    public void Evidence_IsScopedToEachObligationAndNamesOnlyEncodedAssumptions()
    {
        using var context = new Context();
        var n = context.MkIntConst("n");
        var neededExpression = context.MkGt(n, context.MkInt(0));
        var unusedExpression = context.MkLt(n, context.MkInt(10));
        var needed = new UnsatCoreAssumption(
            neededExpression, new ProofAssumption("positive input", 4, 7));
        var unused = new UnsatCoreAssumption(
            unusedExpression, new ProofAssumption("bounded input", 5, 7));

        var obligations = UnsatCoreAnalyzer.Analyze(
            context,
            [neededExpression, unusedExpression],
            [needed, unused],
            [new UnsatCoreObligation(
                context.MkGe(n, context.MkInt(0)),
                [],
                [],
                8,
                5),
             new UnsatCoreObligation(
                context.MkLt(n, context.MkInt(10)),
                [],
                [],
                9,
                5)]);
        Assert.Equal(2, obligations!.Count);
        var first = obligations[0];
        var second = obligations[1];

        Assert.False(first.IsVacuous);
        Assert.Single(first.CoreAssumptions);
        Assert.Equal([needed.Source], first.CoreAssumptions);
        Assert.Single(first.UnusedAssumptions);
        Assert.Equal([unused.Source], first.UnusedAssumptions);
        Assert.False(second.IsVacuous);
        Assert.Single(second.CoreAssumptions);
        Assert.Equal([unused.Source], second.CoreAssumptions);
        Assert.Single(second.UnusedAssumptions);
        Assert.Equal([needed.Source], second.UnusedAssumptions);
        Assert.Equal(
            "Proof 'p' on `T.F` has assumptions absent from an obligation's unsat core: "
                + "obligation at line 8: bounded input at line 5; "
                + "obligation at line 9: positive input at line 4",
            ProofEvidenceFormatter.Format(
                "p", "T.F",
                new ProofEvidenceReport(ProofEvidenceAvailability.Available, obligations)));
    }

    [Fact]
    public void EvidenceStates_DistinguishUnrequestedFromUnavailable()
    {
        var unrequested = new VerificationResult(
            "forall_F", "t.trulic", 1, 1, VerificationState.Verified);
        var unavailable = new ProofEvidenceReport(
            ProofEvidenceAvailability.Unavailable, []);
        Assert.Null(unrequested.ProofEvidence);
        Assert.Empty(unavailable.Obligations);
        Assert.True(ProofEvidenceFormatter.HasReportableEvidence(unavailable));
        Assert.Equal(
            "Proof 'p' on `T.F` has no assumption evidence because the evidence solve returned unknown.",
            ProofEvidenceFormatter.Format("p", "T.F", unavailable));
    }

    [Fact]
    public void NonVacuousObligationWithNoUnusedAssumptions_IsSilent()
    {
        var clean = new ProofEvidenceReport(
            ProofEvidenceAvailability.Available,
            [new ProofObligationEvidence(3, 5, false, [], [])]);

        Assert.Single(clean.Obligations);
        Assert.False(ProofEvidenceFormatter.HasReportableEvidence(clean));
    }

    [Fact]
    public void RefusedUnencodedAssumption_CannotProduceEvidenceDiagnostic()
    {
        var module = TrulicParser.Parse("""
            module T

            pure Half(n: Decimal): Decimal
              verify "case" { (2.0) == 1.00 }
              verify "unencoded" forall (n) where n / 2.0 > 0.0 {
                (n) == n
              }
            {
              return n / 2.0 rounded HalfUp to 2;
            }
            """);
        var output = ProofConjectureDispatcher.Run(
            [module], ["t.trulic"], collectProofEvidence: true);
        var proof = Assert.Single(output.Results, r =>
            r.EntryName.StartsWith("forall_", System.StringComparison.Ordinal));

        // Z3 refuses the unencoded `where`, so the sampler answers (#922) and
        // finds the rounding. No Z3 verdict, so no evidence either way.
        Assert.Equal(VerificationState.Failed, proof.State);
        Assert.NotNull(proof.SampledCases);
        Assert.Null(proof.ProofEvidence);
        Assert.DoesNotContain(output.Diagnostics, d => d.Code == "TRULIC3018");
    }

    [Fact]
    public void TrackedAssertions_AreConfinedToThePostVerdictEvidenceAnalyzer()
    {
        var verificationRoot = Path.Combine(
            RecordedProjectMetadata.RepositoryRoot, "src", "Trulic.Verification");
        var owners = Directory.GetFiles(verificationRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains("AssertAndTrack", System.StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path)!)
            .ToArray();

        Assert.Equal(["SmtWorkerProtocol.cs"], owners);

        var trackingCallers = Directory.GetFiles(verificationRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains("solver.Track(", System.StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path)!)
            .ToArray();
        Assert.Equal(["UnsatCoreAnalyzer.cs"], trackingCallers);

        var encoder = File.ReadAllText(Path.Combine(verificationRoot, "Smt", "SmtEncoder.cs"));
        var defectCheck = encoder.IndexOf("DischargeDefectFreedom(assumptions", System.StringComparison.Ordinal);
        var evidenceCheck = encoder.IndexOf("UnsatCoreAnalyzer.Analyze(", System.StringComparison.Ordinal);
        Assert.True(defectCheck >= 0 && evidenceCheck > defectCheck,
            "proof evidence must run only after the primary UNSAT and defect-freedom verdict checks");
    }
}
