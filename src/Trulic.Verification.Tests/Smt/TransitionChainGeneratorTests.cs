using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The guarded-chain claim families (#744): each arrow of a transition's
/// <c>when</c> chain is taken for some input (a fully shadowed arrow is a
/// defect), a chain closed by <c>otherwise rejects</c> reports the inputs that
/// fall through with a witness, and a chain the encoder refuses is uncertified
/// (TRULIC3006).
/// </summary>
public class TransitionChainGeneratorTests
{
    /// <summary>Generate the module VCs of a fixture analysis admits: the
    /// claims are read on programs production would compile, rows included,
    /// since a guarded transition owes a row per target.</summary>
    private static ModuleVcGenerator.Output Run(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "the fixture must analyse clean:\n" + string.Join("\n", errors));
        return ModuleVcGenerator.Run([module], ["test.trulic"]);
    }

    private const string Header = """
        module Test.Chains

        union FailureReason {
          Transient
          Permanent
        }

        error JobError {
          GaveUp
        }

        """;

    private static string Machine(string entries) => Header + $$"""
        union Job {
          Candidate
          Failed
          Manual
          Done

          transitions {
        {{entries}}
          }
        }
        """;

    [Fact]
    public void AClosedChainsFallthrough_IsReportedWithAWitness()
    {
        var output = Run(Machine("""
                Fail(reason: FailureReason, attempts: Integer) {
                  Candidate => Manual when reason == Permanent || attempts >= 3
                  Candidate => Failed when attempts == 1
                  otherwise rejects JobError.GaveUp
                }

                verify "fail" {
                  Fail(Candidate, FailureReason.Permanent, 1) == Manual
                  Fail(Candidate, FailureReason.Transient, 1) == Failed
                  Fail(Candidate, FailureReason.Transient, 0) rejects JobError.GaveUp
                }
            """));

        var fallthrough = output.Results.Single(r => r.Claim == ModuleVcClaim.TransitionFallthrough);
        Assert.Equal(VerificationState.Verified, fallthrough.State);
        Assert.Equal("vc.fallthrough.Job.Fail.Candidate", fallthrough.EntryName);
        Assert.Matches(
            "^transition 'Fail' in union 'Job' falls through to `otherwise rejects JobError.GaveUp` from "
            + "'Candidate', e\\.g\\. reason = Transient, attempts = -?[0-9]+$",
            fallthrough.Message);
        var witness = Assert.IsType<WitnessModel>(fallthrough.Witness);
        Assert.Equal("Transient", witness.Fields!["reason"].VariantName);
        var attempts = long.Parse(witness.Fields!["attempts"].PrimitiveValue!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(attempts is < 3 and not 1, $"attempts = {attempts} does not fall through");

        Assert.All(
            output.Results.Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability),
            r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void AnArrowTheEarlierGuardsCover_IsAVerifiedDefect()
    {
        var output = Run(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  Candidate => Done when attempts >= 5
                  Candidate => Failed
                }

                verify "fail" {
                  Fail(Candidate, 3) == Manual
                  Fail(Candidate, 5) == Done
                  Fail(Candidate, 1) == Failed
                }
            """));

        var arrows = output.Results.Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability).ToList();
        Assert.Equal(3, arrows.Count);
        var shadowed = Assert.Single(arrows, r => r.State == VerificationState.Failed);
        Assert.Equal("vc.arrow.Job.Fail.Candidate.1", shadowed.EntryName);
        Assert.Equal(VerificationFailureReason.TransitionArrowUnreachable, shadowed.Reason);
        Assert.Equal(
            "an arrow of transition 'Fail' in union 'Job' is never taken from 'Candidate': the earlier "
            + "arrows' guards already hold for every input its guard admits",
            shadowed.Message);
        Assert.DoesNotContain(output.Results, r => r.Claim == ModuleVcClaim.TransitionFallthrough);
    }

    [Fact]
    public void AnOtherwiseNoInputReaches_IsAVerifiedDefect()
    {
        var output = Run(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  Candidate => Failed when attempts < 3
                  otherwise rejects JobError.GaveUp
                }

                verify "fail" {
                  Fail(Candidate, 3) == Manual
                  Fail(Candidate, 1) == Failed
                  Fail(Candidate, 0) rejects JobError.GaveUp
                }
            """));

        var fallthrough = output.Results.Single(r => r.Claim == ModuleVcClaim.TransitionFallthrough);
        Assert.Equal(VerificationState.Failed, fallthrough.State);
        Assert.Equal(VerificationFailureReason.TransitionArrowUnreachable, fallthrough.Reason);
        Assert.Contains("is never reached from 'Candidate'", fallthrough.Message);
    }

    [Fact]
    public void ARefusedGuardDomain_IsUncertified_WithOneWarningOnTheTransition()
    {
        var output = Run(Machine("""
                Tag(label: String) {
                  Candidate => Done when label < "m"
                  otherwise rejects JobError.GaveUp
                }

                verify "tag" {
                  Tag(Candidate, "a") == Done
                  Tag(Candidate, "z") rejects JobError.GaveUp
                }
            """));

        var rows = output.Results.Where(r => r.Claim is ModuleVcClaim.TransitionArrowReachability
            or ModuleVcClaim.TransitionFallthrough).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(VerificationState.Refused, r.State));
        var warning = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofRefusedNonExactOperation);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.StartsWith(
            "The guards of transition 'Tag' in union 'Job' are uncertified: the solver refuses them (",
            warning.Message);
    }

    [Fact]
    public void AGuardedCreationChain_AndAFieldMachinesGuard_AreProved()
    {
        var output = Run(Header + """
            union Phase {
              Open
              Escalated
            }

            shape Ticket {
              Status: Phase
              Count: Integer

              example Low {
                Status: Phase.Open
                Count: 1
              }

              transitions on Status {
                Bump(n: Integer) {
                  Open => Escalated when Count + n > 3
                  Open => Open when Count + n > 10
                  otherwise rejects JobError.GaveUp
                }

                verify "bump" {
                  Bump(Ticket.Low, 3) is { Status: Phase.Escalated }
                  Bump(Ticket.Low, 20) is { Status: Phase.Open }
                  Bump(Ticket.Low, 0) rejects JobError.GaveUp
                }
              }
            }

            union Job {
              Low
              High

              transitions {
                Submit(priority: Integer) {
                  init => High when priority > 5
                  init => Low
                }

                verify "submit" {
                  Submit(9) == High
                  Submit(1) == Low
                }
              }
            }
            """);

        // `Count + n > 10` implies `Count + n > 3`: the second arrow is shadowed.
        var bump = output.Results.Where(r => r.TargetFunction == "Test.Chains.Ticket.Bump").ToList();
        Assert.Equal(VerificationState.Failed,
            bump.Single(r => r.EntryName == "vc.arrow.Ticket.Bump.Open.1").State);
        Assert.Equal(VerificationState.Verified,
            bump.Single(r => r.Claim == ModuleVcClaim.TransitionFallthrough).State);

        var submit = output.Results.Where(r => r.TargetFunction == "Test.Chains.Job.Submit").ToList();
        Assert.Equal(["vc.arrow.Job.Submit.init.0", "vc.arrow.Job.Submit.init.1"], submit.Select(r => r.EntryName));
        Assert.All(submit, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void AnUnguardedTransition_HasNoChainClaim()
    {
        var output = Run(Machine("""
                Fail: Candidate => Failed
            """));
        Assert.DoesNotContain(output.Results, r => r.Claim is ModuleVcClaim.TransitionArrowReachability
            or ModuleVcClaim.TransitionFallthrough);
    }
}
