using System.Collections.Generic;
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
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "the fixture must analyse clean:\n" + string.Join("\n", errors));
        // The modules analysis hands on, as the build does: a decorating
        // block is the field machine it makes (#744, Q5).
        return ModuleVcGenerator.Run(analysis.Modules, ["test.trulic"]);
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

    /// <summary>
    /// A union input in a fallthrough witness shows what its case carries,
    /// as a forall counter-example does (#1241): the payload fields of an
    /// inline case, not the case alone.
    /// </summary>
    [Fact]
    public void AFallthroughWitness_ShowsWhatAUnionInputsCaseCarries()
    {
        var output = Run(Header + """
            union Delay {
              Never
              After(Seconds: Integer)
            }

            union Job {
              Candidate
              Failed
              Manual
              Done

              transitions {
                Wait(delay: Delay) {
                  Candidate => Manual when match delay {
                    Never => true
                    After(s) => s >= 3
                  }
                  Candidate => Failed when match delay {
                    Never => false
                    After(s) => s == 1
                  }
                  otherwise rejects JobError.GaveUp
                }

                verify "wait" {
                  Wait(Candidate, Delay.Never) == Manual
                  Wait(Candidate, Delay.After(1)) == Failed
                  Wait(Candidate, Delay.After(0)) rejects JobError.GaveUp
                }
              }
            }
            """);

        var fallthrough = output.Results.Single(r => r.Claim == ModuleVcClaim.TransitionFallthrough);
        Assert.True(fallthrough.State == VerificationState.Verified, $"{fallthrough.State}: {fallthrough.Message}");
        Assert.Matches(@"e\.g\. delay = After \{ Seconds: -?[0-9]+ \}$", fallthrough.Message);
        var delay = Assert.IsType<WitnessModel>(fallthrough.Witness).Fields!["delay"];
        Assert.Equal(WitnessKind.Variant, delay.Kind);
        Assert.Equal("After", delay.VariantName);
        var seconds = long.Parse(delay.Fields!["Seconds"].PrimitiveValue!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(seconds is < 3 and not 1, $"Seconds = {seconds} does not fall through");
    }

    /// <summary>
    /// A guard reads a union input's held value as a match arm does, so the
    /// value ranges over what its type admits (#1241): over
    /// <c>union Only(Positive)</c>, guards that take every positive value
    /// leave the <c>otherwise</c> no input reaches, rather than one a
    /// non-positive value no run has would reach.
    /// </summary>
    [Fact]
    public void AGuardOverAHeldRefinedValue_SeesOnlyTheValuesItsTypeAdmits()
    {
        var output = Run(Header + """
            type Positive: Integer
              check value > 0 rejects "not positive"

            union Only(Positive)

            union Job {
              Candidate
              Failed
              Manual
              Done

              transitions {
                Wait(o: Only) {
                  Candidate => Manual when match o {
                    Positive n => n >= 5
                  }
                  Candidate => Failed when match o {
                    Positive n => n >= 1
                  }
                  otherwise rejects JobError.GaveUp
                }

                verify "wait" {
                  Wait(Candidate, 5) == Manual
                  Wait(Candidate, 1) == Failed
                  Wait(Candidate, 2) rejects JobError.GaveUp
                }
              }
            }
            """);

        var fallthrough = output.Results.Single(r => r.Claim == ModuleVcClaim.TransitionFallthrough);
        Assert.True(fallthrough.State == VerificationState.Failed, $"{fallthrough.State}: {fallthrough.Message}");
        Assert.Equal(VerificationFailureReason.TransitionArrowUnreachable, fallthrough.Reason);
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
              Count: Rational

              example Low {
                Status: Phase.Open
                Count: 1
              }

              transitions on Status {
                Bump(n: Rational) {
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

    /// <summary>
    /// A guard that matches a field read through <c>self</c> over both
    /// <c>Boolean</c> values closes its subject, so the chain is proved, not
    /// refused as a match whose arms leave a value unmatched.
    /// </summary>
    [Fact]
    public void AGuardMatchingASelfField_OverBothBooleans_IsProved()
    {
        var output = Run(Header + """
            union Phase {
              Open
              Escalated
            }

            shape Ticket {
              Status: Phase
              Urgent: Boolean

              example Calm {
                Status: Phase.Open
                Urgent: false
              }

              transitions on Status {
                Bump(n: Integer) {
                  Open => Escalated when match self.Urgent {
                    true => n > 1
                    false => n > 3
                  }
                  otherwise rejects JobError.GaveUp
                }

                verify "bump" {
                  Bump(Ticket.Calm, 5) is { Status: Phase.Escalated }
                  Bump(Ticket.Calm, 0) rejects JobError.GaveUp
                }
              }
            }
            """);

        var bump = output.Results.Where(r => r.TargetFunction == "Test.Chains.Ticket.Bump").ToList();
        Assert.Equal(2, bump.Count);
        Assert.Single(bump, r => r.Claim == ModuleVcClaim.TransitionArrowReachability);
        Assert.Single(bump, r => r.Claim == ModuleVcClaim.TransitionFallthrough);
        Assert.All(bump, r => Assert.True(r.State == VerificationState.Verified, $"{r.EntryName}: {r.State}: {r.Message}"));
        Assert.Empty(output.Diagnostics);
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

    private static string Door(string checks, string arrows, string rows) => Header + $$"""
        union Phase {
          Open
          Shut
          Locked
        }

        error DoorError {
          Negative
        }

        shape Door {
          Status: Phase
          Count: Integer
        {{checks}}

          example Open1 {
            Status: Phase.Open
            Count: 1
          }

          transitions on Status {
            Bump(n: Integer) {
        {{arrows}}
            }

            verify "bump" {
        {{rows}}
            }
          }
        }
        """;

    [Fact]
    public void AGuardThatReadsTheGovernedField_SeesTheChainsSourceState()
    {
        // From `Shut` the first guard always holds, so the second arrow is
        // dead there; from `Open` it is taken when `n <= 3`.
        var output = Run(Door(
            "",
            """
                  [Open, Shut] => Locked when Status == Phase.Shut || n > 3
                  [Open, Shut] => Shut
            """,
            """
                  Bump(Door.Open1, 5) is { Status: Phase.Locked }
                  Bump(Door.Open1, 1) is { Status: Phase.Shut }
            """));

        var states = output.Results
            .Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability)
            .ToDictionary(r => r.EntryName, r => r.State);
        Assert.Equal(
            new Dictionary<string, VerificationState>
            {
                ["vc.arrow.Door.Bump.Open.0"] = VerificationState.Verified,
                ["vc.arrow.Door.Bump.Open.1"] = VerificationState.Verified,
                ["vc.arrow.Door.Bump.Shut.0"] = VerificationState.Verified,
                ["vc.arrow.Door.Bump.Shut.1"] = VerificationState.Failed,
            },
            states);
    }

    [Fact]
    public void AGuardTheHostsChecksRuleOut_IsAnArrowNoInputTakes()
    {
        // `check Count >= 0` holds for every `Door`, so `Count < 0` is never true.
        var output = Run(Door(
            "  check Count >= 0 rejects DoorError.Negative",
            """
                  Open => Locked when Count < 0
                  Open => Shut when n > 3
                  otherwise rejects JobError.GaveUp
            """,
            """
                  Bump(Door.Open1, 1) is { Status: Phase.Locked }
                  Bump(Door.Open1, 5) is { Status: Phase.Shut }
                  Bump(Door.Open1, 0) rejects JobError.GaveUp
            """));

        var arrows = output.Results.Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability).ToList();
        Assert.Equal(VerificationState.Failed, arrows.Single(r => r.EntryName == "vc.arrow.Door.Bump.Open.0").State);
        Assert.Equal(VerificationState.Verified, arrows.Single(r => r.EntryName == "vc.arrow.Door.Bump.Open.1").State);
        // The fallthrough witness is a `Door` the checks admit.
        var fallthrough = output.Results.Single(r => r.Claim == ModuleVcClaim.TransitionFallthrough);
        Assert.Equal(VerificationState.Verified, fallthrough.State);
    }

    [Fact]
    public void AHostCheckTheEncoderCannotState_RefusesReachabilityEvidence()
    {
        // A complete reachability witness must satisfy every host invariant.
        var output = Run(Header + """
            union Phase {
              Open
              Shut
              Locked
            }

            error DoorError {
              Unnamed
            }

            shape Door {
              Status: Phase
              Label: String
              check Label > "a" rejects DoorError.Unnamed

              example Open1 {
                Status: Phase.Open
                Label: "front"
              }

              transitions on Status {
                Bump(n: Integer) {
                  Open => Locked when n > 3
                  Open => Shut
                }

                verify "bump" {
                  Bump(Door.Open1, 5) is { Status: Phase.Locked }
                  Bump(Door.Open1, 1) is { Status: Phase.Shut }
                }
              }
            }
            """);

        Assert.Equal(
            [VerificationState.Refused, VerificationState.Refused],
            output.Results.Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability).Select(r => r.State));
        Assert.Equal(1, output.Diagnostics.Count(d => d.Code == DiagnosticCodes.ProofRefusedNonExactOperation));
    }
    [Fact]
    public void AnInheritedChain_IsTheUnionsClaim_NotTheDecoratingShapes()
    {
        // #744 Q5: a shape's `transitions on Field` block over a union that
        // declares its graph takes the union's chain; the chain's arrows are
        // claimed once, on the union.
        var source = Machine("""
                Fail(reason: FailureReason, attempts: Integer) {
                  Candidate => Manual when reason == Permanent || attempts >= 3
                  otherwise rejects JobError.GaveUp
                }

                verify "fail" {
                  Fail(Candidate, FailureReason.Permanent, 1) == Manual
                  Fail(Candidate, FailureReason.Transient, 1) rejects JobError.GaveUp
                }
            """) + """

            shape Ticket {
              State: Job
              Notes: Integer

              transitions on State {
                Fail
                  with { Notes: Notes + 1 }

                verify "fail" {
                  Fail(Ticket { State: Job.Candidate, Notes: 0 }, FailureReason.Permanent, 1) is { State: Job.Manual, Notes: 1 }
                }
              }
            }
            """;
        var output = Run(source);

        var arrows = output.Results.Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability).ToList();
        Assert.Equal(["vc.arrow.Job.Fail.Candidate.0"], arrows.Select(r => r.EntryName));
        Assert.Equal(
            ["vc.fallthrough.Job.Fail.Candidate"],
            output.Results.Where(r => r.Claim == ModuleVcClaim.TransitionFallthrough).Select(r => r.EntryName));
    }

    /// <summary>Two overloads of one name each have a guarded chain from the
    /// same source. Their arrow and fallthrough claims carry the overload's
    /// place in the block, as its hidden claim function does, so neither
    /// result is stored over the other's (#744).</summary>
    [Fact]
    public void GuardedOverloads_HaveDistinctEntryAndTargetNames()
    {
        var output = Run(Header + """
            union Light {
              Off
              On
              Dim

              transitions {
                Go(x: Integer) {
                  Off => On when x > 0
                  otherwise rejects JobError.GaveUp
                }
                Go(x: Integer, y: Integer) {
                  Off => Dim when x > y
                  otherwise rejects JobError.GaveUp
                }

                verify "go" {
                  Go(Off, 1) == On
                  Go(Off, 0) rejects JobError.GaveUp
                  Go(Off, 2, 1) == Dim
                  Go(Off, 1, 2) rejects JobError.GaveUp
                }
              }
            }
            """);

        var chains = output.Results
            .Where(r => r.Claim is ModuleVcClaim.TransitionArrowReachability or ModuleVcClaim.TransitionFallthrough)
            .Select(r => (r.EntryName, r.TargetFunction))
            .OrderBy(r => r.EntryName, System.StringComparer.Ordinal)
            .ToList();
        Assert.Equal(
            [
                ("vc.arrow.Light.Go_0.Off.0", "Test.Chains.Light.Go_0"),
                ("vc.arrow.Light.Go_1.Off.0", "Test.Chains.Light.Go_1"),
                ("vc.fallthrough.Light.Go_0.Off", "Test.Chains.Light.Go_0"),
                ("vc.fallthrough.Light.Go_1.Off", "Test.Chains.Light.Go_1"),
            ],
            chains);
    }

    /// <summary>
    /// A whole record's guarded command (#744) has one chain, from `_`, and
    /// its arrows' reachability is read there as any chain's (pinned by the
    /// Codex round 3 class audit: the chain reads TransitionChains, which
    /// keys a `_` arrow by `_`, not by the graph's sources). The last arrow
    /// here is never taken: the guards above it cover every number.
    /// </summary>
    [Fact]
    public void AWholeRecordsGuardedCommand_HasItsChainFromTheRecordsOneState()
    {
        var output = Run("""
            module Test.Chains

            shape Profile {
              Level: Integer

              transitions {
                init { Level: 0 }
                Set(n: Integer) {
                  _ => with { Level: n } when n > 0
                  _ => with { Level: 0 } when n <= 0
                  _ => unchanged
                }

                verify "set" {
                  Set(Profile { Level: 1 }, 2) is { Level: 2 }
                  Set(Profile { Level: 1 }, 0) is { Level: 0 }
                  Set(Profile { Level: 1 }, 3) is { Level: 3 }
                }
              }
            }
            """);

        var arrows = output.Results
            .Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability)
            .OrderBy(r => r.EntryName, StringComparer.Ordinal)
            .Select(r => (r.EntryName, r.State))
            .ToList();
        Assert.Equal(
            [
                ("vc.arrow.Profile.Set._.0", VerificationState.Verified),
                ("vc.arrow.Profile.Set._.1", VerificationState.Verified),
                ("vc.arrow.Profile.Set._.2", VerificationState.Failed),
            ],
            arrows);
    }

    private static List<(string EntryName, VerificationState State)> Arrows(ModuleVcGenerator.Output output) =>
        output.Results
            .Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability)
            .OrderBy(r => r.EntryName, StringComparer.Ordinal)
            .Select(r => (r.EntryName, r.State))
            .ToList();

    /// <summary>
    /// A fact's guarded chain (#744) gets the proof a command's does: each
    /// arrow is taken for some input the arrows above it, across every
    /// member that names the variant, do not take. Here the second arrow's
    /// guard implies the first's, so it is never taken, and the block
    /// compiled clean without saying so. A chain with no guard has no VC.
    /// </summary>
    [Fact]
    public void AFactsShadowedGuardedArrow_IsAFailedReachabilityClaim()
    {
        var output = Run("""
            module Test.FactChains

            union Ev {
              Reading(N: Integer)
            }

            union Lamp {
              Off
              On

              transitions {
                init Off
                Ev {
                  Reading evt {
                    Off => On when evt.N > 10
                    Off => On when evt.N > 20
                    _ => unchanged
                  }
                }

                verify "readings" {
                  [Ev.Reading(11)] == On
                  [Ev.Reading(5)] == Off
                }
              }
            }
            """);

        Assert.Equal(
            [
                ("vc.arrow.Lamp.Ev.Reading.Off.0", VerificationState.Verified),
                ("vc.arrow.Lamp.Ev.Reading.Off.1", VerificationState.Failed),
                ("vc.arrow.Lamp.Ev.Reading.Off.2", VerificationState.Verified),
            ],
            Arrows(output));
        var shadowed = Assert.Single(output.Results, r => r.EntryName == "vc.arrow.Lamp.Ev.Reading.Off.1");
        Assert.Equal("Test.FactChains.Lamp.Ev.Reading", shadowed.TargetFunction);
        Assert.Equal(16, shadowed.Line);
        Assert.Equal(
            "an arrow of fact 'Reading' of `Ev` in union 'Lamp' is never taken from 'Off': " +
                "the earlier arrows' guards already hold for every input its guard admits",
            shadowed.Message);
    }

    /// <summary>On a field machine a fact's chain assumes what a command's
    /// does: the governed field holds the chain's state, and the host's
    /// checks hold. A guard that contradicts either is never taken.</summary>
    [Fact]
    public void AFieldMachinesFactChain_AssumesTheGovernedStateAndTheChecks()
    {
        var output = Run("""
            module Test.FactChains

            error MeterError {
              Negative
            }

            union Ev {
              Reading(N: Integer)
            }

            union Mode {
              Idle
              Busy
            }

            shape Meter {
              State: Mode
              Limit: Integer

              transitions on State {
                init { State: Idle, Limit: 5 }
                Ev {
                  Reading evt {
                    Idle => Busy when State == Mode.Busy
                    Idle => Busy when Limit < 0
                    Idle => Busy when evt.N > Limit
                    _ => unchanged
                  }
                }

                verify "readings" {
                  [Ev.Reading(9)] is { State: Busy }
                  [Ev.Reading(1)] is { State: Idle }
                }
              }

              check Limit >= 0 rejects MeterError.Negative
            }
            """);

        Assert.Equal(
            [
                ("vc.arrow.Meter.Ev.Reading.Idle.0", VerificationState.Failed),
                ("vc.arrow.Meter.Ev.Reading.Idle.1", VerificationState.Failed),
                ("vc.arrow.Meter.Ev.Reading.Idle.2", VerificationState.Verified),
                ("vc.arrow.Meter.Ev.Reading.Idle.3", VerificationState.Verified),
            ],
            Arrows(output));
    }

    /// <summary>A whole record's fact chain runs from `_`, its one state.</summary>
    [Fact]
    public void AWholeRecordsFactChain_IsReadFromTheRecordsOneState()
    {
        var output = Run("""
            module Test.FactChains

            union Ev {
              Reading(N: Integer)
            }

            shape Tally {
              Count: Integer

              transitions {
                init { Count: 0 }
                Ev {
                  Reading evt {
                    _ => with { Count: 1 } when evt.N > 0
                    _ => with { Count: 2 } when evt.N > 5
                    _ => unchanged
                  }
                }

                verify "readings" {
                  [Ev.Reading(1)] is { Count: 1 }
                  [Ev.Reading(0)] is { Count: 0 }
                }
              }
            }
            """);

        Assert.Equal(
            [
                ("vc.arrow.Tally.Ev.Reading._.0", VerificationState.Verified),
                ("vc.arrow.Tally.Ev.Reading._.1", VerificationState.Failed),
                ("vc.arrow.Tally.Ev.Reading._.2", VerificationState.Verified),
            ],
            Arrows(output));
    }

    /// <summary>A fact guard the encoder cannot state is uncertified, as a
    /// command's is: its rows are Refused, with one TRULIC3006 warning at
    /// the fact.</summary>
    [Fact]
    public void AFactsRefusedGuardDomain_IsUncertified_WithOneWarningOnTheFact()
    {
        var output = Run("""
            module Test.FactChains

            union Ev {
              Tagged(Label: String)
            }

            union Lamp {
              Off
              On

              transitions {
                init Off
                Ev {
                  Tagged evt {
                    Off => On when evt.Label < "m"
                    _ => unchanged
                  }
                }

                verify "tags" {
                  [Ev.Tagged("a")] == On
                }
              }
            }
            """);

        var rows = Arrows(output);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(VerificationState.Refused, r.State));
        var warning = Assert.Single(output.Diagnostics, d => d.Code == DiagnosticCodes.ProofRefusedNonExactOperation);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.StartsWith(
            "The guards of fact 'Tagged' of `Ev` in union 'Lamp' are uncertified: the solver refuses them (",
            warning.Message);
        Assert.Equal(14, warning.Location.Line);
    }

    /// <summary>
    /// A union's type cases are states of its block (#744 with #1241, D8),
    /// so a fact's guarded chain from one is proven as an inline state's is
    /// (Codex 4396674800 on 5d25a5ed): the chain enumerated the union's
    /// inline cases only, so a block over <c>union Lamp(Card)</c> had no
    /// claim from <c>Card</c>, not even for its shadowed arrow.
    /// </summary>
    [Fact]
    public void AFactsChainFromATypeCaseState_IsProven()
    {
        var output = Run("""
            module Test.FactChains

            shape Card {
              Number: Integer
            }

            union Ev {
              Reading(N: Integer)
            }

            union Lamp(Card) {
              Off
              On

              transitions {
                init Off
                Park(c: Card): Off => c
                Ev {
                  Reading evt {
                    Card => On when evt.N > 10
                    Card => On when evt.N > 20
                    _ => unchanged
                  }
                }

                verify "readings" {
                  [Ev.Reading(11)] from Card { Number: 1 } == On
                  [Ev.Reading(5)] from Card { Number: 1 } == Card { Number: 1 }
                }
              }
            }
            """);

        Assert.Equal(
            [
                ("vc.arrow.Lamp.Ev.Reading.Card.0", VerificationState.Verified),
                ("vc.arrow.Lamp.Ev.Reading.Card.1", VerificationState.Failed),
                ("vc.arrow.Lamp.Ev.Reading.Card.2", VerificationState.Verified),
            ],
            Arrows(output));
    }

    /// <summary>
    /// Every binding of one fact names the one value the fact is (Codex
    /// 4396674802 on 5d25a5ed): two members of <c>Captured</c> that bind it
    /// as <c>a</c> and as <c>b</c>, whole, by position or by field, read the
    /// same amount, so the second arrow, whose guard is the first's, is
    /// never taken. Each binding was its own solver input, which satisfied
    /// <c>a.Amount &lt;= 0 &amp;&amp; b.Amount &gt; 0</c> and reported it
    /// taken.
    /// </summary>
    [Theory]
    [InlineData("Captured a", "a.Amount > 0", "Captured b", "b.Amount > 0")]
    [InlineData("Captured a", "a.Amount > 0", "Captured(x)", "x > 0")]
    [InlineData("Captured a", "a.Amount > 0", "Captured { Amount: y }", "y > 0")]
    [InlineData("Captured(x)", "x > 0", "Captured b", "b.Amount > 0")]
    public void TwoBindingsOfOneFact_ReadTheOneValue(string first, string firstGuard, string second, string secondGuard)
    {
        var output = Run($$"""
            module Test.FactChains

            union Ev {
              Captured(Amount: Integer)
            }

            union Pay {
              Open
              Paid

              transitions {
                init Open
                Ev {
                  {{first}}: Open => Paid when {{firstGuard}}
                  {{second}}: Open => Paid when {{secondGuard}}
                  Captured: _ => unchanged
                }

                verify "payments" {
                  [Ev.Captured(1)] == Paid
                  [Ev.Captured(0)] == Open
                }
              }
            }
            """);

        Assert.Equal(
            [
                ("vc.arrow.Pay.Ev.Captured.Open.0", VerificationState.Verified),
                ("vc.arrow.Pay.Ev.Captured.Open.1", VerificationState.Failed),
                ("vc.arrow.Pay.Ev.Captured.Open.2", VerificationState.Verified),
            ],
            Arrows(output));
    }

    /// <summary>
    /// A fact's payload is one accessor however it is read (#744; Codex
    /// 4421475692): a nested <c>match</c> over the whole binding read it
    /// through the case's payload accessor, while a head that binds by
    /// position or by field, and a whole binding's <c>.Amount</c>, read it
    /// through a field projection, and nothing equated the two. So a second
    /// arrow whose guard is the first's was reported taken where it never is.
    /// </summary>
    [Theory]
    [InlineData("Captured c", "match c { Captured(x) => x > 0 }", "Captured(n)", "n > 0")]
    [InlineData("Captured(n)", "n > 0", "Captured c", "match c { Captured(x) => x > 0 }")]
    [InlineData("Captured c", "match c { Captured { Amount: x } => x > 0 }", "Captured { Amount: y }", "y > 0")]
    [InlineData("Captured c", "match c { Captured(x) => x > 0 }", "Captured d", "d.Amount > 0")]
    [InlineData("Captured d", "d.Amount > 0", "Captured c", "match c { Captured(x) => x > 0 }")]
    public void AFactsPayloadReadThroughAMatch_IsTheOnePayload(string first, string firstGuard, string second, string secondGuard)
    {
        var output = Run($$"""
            module Test.FactChains

            union Ev {
              Captured(Amount: Integer)
            }

            union Pay {
              Open
              Paid

              transitions {
                init Open
                Ev {
                  {{first}}: Open => Paid when {{firstGuard}}
                  {{second}}: Open => Paid when {{secondGuard}}
                  Captured: _ => unchanged
                }

                verify "payments" {
                  [Ev.Captured(1)] == Paid
                  [Ev.Captured(0)] == Open
                }
              }
            }
            """);

        Assert.Equal(
            [
                ("vc.arrow.Pay.Ev.Captured.Open.0", VerificationState.Verified),
                ("vc.arrow.Pay.Ev.Captured.Open.1", VerificationState.Failed),
                ("vc.arrow.Pay.Ev.Captured.Open.2", VerificationState.Verified),
            ],
            Arrows(output));
    }

    /// <summary>
    /// A source pattern's binders over a state with a payload read the one
    /// accessor a <c>match</c> over the governed field reads (#744; Codex
    /// 4421475692 sweep): on a field machine, an arrow whose guard matches
    /// <c>Spot</c> for the payload an earlier arrow's source bound, by
    /// position, by field or whole through <c>.Until</c>, is never taken, in
    /// either order. The source read a field projection and the match the
    /// case's accessor, so the later arrow was reported taken. (In a union's
    /// own block a <c>match</c> in a guard is refused by the chain encoder,
    /// so the two never meet there.)
    /// </summary>
    [Theory]
    [InlineData("Parked(u)", "u > 3", "Parked", MatchSpot)]
    [InlineData("Parked { Until: w }", "w > 3", "Parked", MatchSpot)]
    [InlineData("Parked p", "p.Until > 3", "Parked", MatchSpot)]
    [InlineData("Parked", MatchSpot, "Parked(u)", "u > 3")]
    [InlineData("Parked", MatchSpot, "Parked p", "p.Until > 3")]
    public void AStatesPayloadBoundBySourceAndMatchedOverTheField_IsTheOnePayload(
        string first, string firstGuard, string second, string secondGuard)
    {
        var output = Run($$"""
            module Test.FieldChains

            union Lot {
              Empty
              Parked(Until: Integer)
              Done
            }

            shape Car {
              Spot: Lot

              transitions on Spot {
                init { Spot: Lot.Empty }
                Park(n: Integer): Empty => Parked(n)
                Leave {
                  {{first}} => Done when {{firstGuard}}
                  {{second}} => Done when {{secondGuard}}
                  Parked => Empty
                }

                verify "leaving" {
                  Park({ Spot: Lot.Empty }, 4) is { Spot: Lot.Parked(4) }
                  Leave({ Spot: Lot.Parked(4) }) is { Spot: Lot.Done }
                  Leave({ Spot: Lot.Parked(1) }) is { Spot: Lot.Empty }
                }
              }
            }
            """);

        Assert.Equal(
            [
                ("vc.arrow.Car.Leave.Parked.0", VerificationState.Verified),
                ("vc.arrow.Car.Leave.Parked.1", VerificationState.Failed),
                ("vc.arrow.Car.Leave.Parked.2", VerificationState.Verified),
            ],
            Arrows(output));
    }

    /// <summary>
    /// A <c>match</c> over a source's whole binding in a union's own block
    /// encodes as any other match (#744; Codex 4421475692 follow-up): its
    /// arms were left bare, because the rewrite did not resolve the union a
    /// case binder names a case of, and the chain encoder refused every arrow
    /// of the transition (TRULIC3006, "match arm pattern `CallExpr` is not
    /// encoded"). Its payload is the one the source's other readings read, so
    /// a second arrow whose guard repeats the first is never taken.
    /// </summary>
    [Theory]
    [InlineData("Parked p", MatchP, "Parked(u)", "u > 3")]
    [InlineData("Parked(u)", "u > 3", "Parked p", MatchP)]
    [InlineData("Parked p", MatchP, "Parked q", "q.Until > 3")]
    [InlineData("Parked { Until: w }", "w > 3", "Parked p", MatchPByField)]
    public void AMatchOverASourcesWholeBinding_InAUnionsOwnBlock_IsEncoded(
        string first, string firstGuard, string second, string secondGuard)
    {
        var output = Run($$"""
            module Test.SourceChains

            union Lot {
              Empty
              Parked(Until: Integer)
              Done

              transitions {
                init Empty
                Park(n: Integer): Empty => Parked(n)
                Leave {
                  {{first}} => Done when {{firstGuard}}
                  {{second}} => Done when {{secondGuard}}
                  Parked => Empty
                }

                verify "leaving" {
                  Park(Empty, 4) == Lot.Parked(4)
                  Leave(Lot.Parked(4)) == Done
                  Leave(Lot.Parked(1)) == Empty
                }
              }
            }
            """);

        Assert.Equal(
            [
                ("vc.arrow.Lot.Leave.Parked.0", VerificationState.Verified),
                ("vc.arrow.Lot.Leave.Parked.1", VerificationState.Failed),
                ("vc.arrow.Lot.Leave.Parked.2", VerificationState.Verified),
            ],
            Arrows(output));
    }

    private const string MatchP = "match p {\n  Parked(v) => v > 3\n  _ => false\n}";
    private const string MatchPByField = "match p {\n  Parked { Until: v } => v > 3\n  _ => false\n}";

    /// <summary>
    /// A field machine's source binding and a fact's whole binding over a
    /// union of two cases read the same way under a <c>match</c> that names
    /// the binding's case and closes with <c>_</c> (#744; Codex 4421475692
    /// follow-up sweep): the repeated guard's arrow is never taken.
    /// </summary>
    [Theory]
    [InlineData("field", "Parked p", MatchP, "Parked(u)", "u > 3")]
    [InlineData("field", "Parked(u)", "u > 3", "Parked p", MatchP)]
    [InlineData("fact", "Captured c", MatchC, "Captured(n)", "n > 3")]
    [InlineData("fact", "Captured(n)", "n > 3", "Captured c", MatchC)]
    public void AMatchOverAWholeBinding_OnAFieldMachineOrAFact_IsEncoded(
        string machine, string first, string firstGuard, string second, string secondGuard)
    {
        var source = machine == "field"
            ? $$"""
                module Test.Sweep

                union Lot {
                  Empty
                  Parked(Until: Integer)
                  Done
                }

                shape Car {
                  Spot: Lot

                  transitions on Spot {
                    init { Spot: Lot.Empty }
                    Park(n: Integer): Empty => Parked(n)
                    Leave {
                      {{first}} => Done when {{firstGuard}}
                      {{second}} => Done when {{secondGuard}}
                      Parked => Empty
                    }

                    verify "leaving" {
                      Park({ Spot: Lot.Empty }, 4) is { Spot: Lot.Parked(4) }
                      Leave({ Spot: Lot.Parked(4) }) is { Spot: Lot.Done }
                      Leave({ Spot: Lot.Parked(1) }) is { Spot: Lot.Empty }
                    }
                  }
                }
                """
            : $$"""
                module Test.Sweep

                union Ev {
                  Captured(Amount: Integer)
                  Refunded(Amount: Integer)
                }

                union Pay {
                  Open
                  Paid

                  transitions {
                    init Open
                    Ev {
                      {{first}}: Open => Paid when {{firstGuard}}
                      {{second}}: Open => Paid when {{secondGuard}}
                      Captured: _ => unchanged
                      Refunded: _ => unchanged
                    }

                    verify "payments" {
                      [Ev.Captured(4)] == Paid
                      [Ev.Captured(0)] == Open
                    }
                  }
                }
                """;

        var arrows = Arrows(Run(source));

        var prefix = machine == "field" ? "vc.arrow.Car.Leave.Parked." : "vc.arrow.Pay.Ev.Captured.Open.";
        Assert.Equal(
            [
                (prefix + "0", VerificationState.Verified),
                (prefix + "1", VerificationState.Failed),
                (prefix + "2", VerificationState.Verified),
            ],
            arrows.Where(a => a.EntryName.StartsWith(prefix, StringComparison.Ordinal)).ToList());
    }

    private const string MatchC = "match c {\n  Captured(x) => x > 3\n  _ => false\n}";

    private const string MatchSpot = "match Spot {\n  Parked(v) => v > 3\n  _ => false\n}";

    /// <summary>
    /// A name each arrow binds is that arrow's (#744; Codex 4397022536,
    /// recheck R4 of 7b3bf025, repros a2 and a2e): two members of one fact
    /// that bind <c>c</c> whole and by position read the fact and its
    /// amount, each in its own guard, so the positional arrow whose guard is
    /// the whole one's is still never taken. A sibling's source binding
    /// <c>c</c> reads the state's payload in its own guard, beside a whole
    /// binding <c>c</c> of the fact in the arrow before it, and a third
    /// arrow whose guard the second's covers is never taken. The chain merged
    /// the names by name and dropped one bound at two paths, so a guard
    /// that read it was refused.
    /// </summary>
    [Fact]
    public void ANameSiblingArrowsBindInDifferentShapes_IsEachArrowsOwn()
    {
        var pay = Run("""
            module Test.FactChains

            union Ev {
              Captured(Amount: Integer)
            }

            union Pay {
              Open
              Paid

              transitions {
                init Open
                Ev {
                  Captured c: Open => Paid when c.Amount > 0
                  Captured(c): Open => Paid when c > 0
                  Captured: _ => unchanged
                }

                verify "payments" {
                  [Ev.Captured(1)] == Paid
                  [Ev.Captured(0)] == Open
                }
              }
            }
            """);
        Assert.Equal(
            [
                ("vc.arrow.Pay.Ev.Captured.Open.0", VerificationState.Verified),
                ("vc.arrow.Pay.Ev.Captured.Open.1", VerificationState.Failed),
                ("vc.arrow.Pay.Ev.Captured.Open.2", VerificationState.Verified),
            ],
            Arrows(pay));

        var lot = Run("""
            module Test.FactChains

            union Ev {
              Captured(Amount: Integer)
            }

            union Lot {
              Empty
              Parked(Until: Integer)
              Done

              transitions {
                init Empty
                Ev {
                  Captured c: _ => Done when c.Amount > 5
                  Captured(x): Parked(c) => Done when x > c
                  Captured(x): Parked(c) => Done when x > c && x > 0
                  Captured: _ => unchanged
                }

                verify "lot" {
                  [Ev.Captured(9)] == Done
                  [Ev.Captured(0)] == Empty
                  [Ev.Captured(4)] from Parked(3) == Done
                }
              }
            }
            """);
        Assert.Equal(
            [
                ("vc.arrow.Lot.Ev.Captured.Done.0", VerificationState.Verified),
                ("vc.arrow.Lot.Ev.Captured.Done.1", VerificationState.Verified),
                ("vc.arrow.Lot.Ev.Captured.Empty.0", VerificationState.Verified),
                ("vc.arrow.Lot.Ev.Captured.Empty.1", VerificationState.Verified),
                ("vc.arrow.Lot.Ev.Captured.Parked.0", VerificationState.Verified),
                ("vc.arrow.Lot.Ev.Captured.Parked.1", VerificationState.Verified),
                ("vc.arrow.Lot.Ev.Captured.Parked.2", VerificationState.Failed),
                ("vc.arrow.Lot.Ev.Captured.Parked.3", VerificationState.Verified),
            ],
            Arrows(lot));
    }

    /// <summary>
    /// A type case binds the value it holds, not the union (#744 with #1241
    /// D8; Codex 4398829154 on 3c07532b), as a <c>match</c> arm binds it:
    /// a fact member <c>Integer n</c> of <c>union Ev(Integer)</c> and a
    /// source <c>Integer v</c> of <c>union Lamp(Integer)</c> read the
    /// integer, so <c>n &gt; 0</c> is answered. The chain aliased each to the
    /// union value, and the guard was refused. Every binding still reads the
    /// one <c>__fact</c> input (afbd0382): a shape case bound whole in one
    /// member and by field in another reads one card, so the second arrow,
    /// whose guard is the first's, is never taken.
    /// </summary>
    [Fact]
    public void ATypeCasesBinding_ReadsTheValueItHolds()
    {
        var pay = Run("""
            module Test.FactChains

            union Ev(Integer)

            union Pay {
              Open
              Paid

              transitions {
                init Open
                Ev {
                  Integer n: Open => Paid when n > 0
                  Integer m: Open => Paid when m > 0
                  Integer: _ => unchanged
                }

                verify "payments" {
                  [1] == Paid
                  [0] == Open
                }
              }
            }
            """);
        Assert.Equal(
            [
                ("vc.arrow.Pay.Ev.Integer.Open.0", VerificationState.Verified),
                ("vc.arrow.Pay.Ev.Integer.Open.1", VerificationState.Failed),
                ("vc.arrow.Pay.Ev.Integer.Open.2", VerificationState.Verified),
            ],
            Arrows(pay));

        var lamp = Run("""
            module Test.FactChains

            union Ev {
              Reading(N: Integer)
            }

            union Lamp(Integer) {
              Off
              On

              transitions {
                init Off
                Park(level: Integer): Off => level
                Ev {
                  Reading evt {
                    Integer v => On when v > 10
                    Integer w => On when w > 10
                    _ => unchanged
                  }
                }

                verify "readings" {
                  [Ev.Reading(1)] from 11 == On
                  [Ev.Reading(1)] from 1 == 1
                }
              }
            }
            """);
        Assert.Equal(
            [
                ("vc.arrow.Lamp.Ev.Reading.Integer.0", VerificationState.Verified),
                ("vc.arrow.Lamp.Ev.Reading.Integer.1", VerificationState.Failed),
                ("vc.arrow.Lamp.Ev.Reading.Integer.2", VerificationState.Verified),
            ],
            Arrows(lamp));

        var cards = Run("""
            module Test.FactChains

            shape Card {
              Number: Integer
            }

            union Ev(Card)

            union Pay {
              Open
              Paid

              transitions {
                init Open
                Ev {
                  Card c: Open => Paid when c.Number > 0
                  Card { Number: n }: Open => Paid when n > 0
                  Card: _ => unchanged
                }

                verify "payments" {
                  [Card { Number: 1 }] == Paid
                  [Card { Number: 0 }] == Open
                }
              }
            }
            """);
        Assert.Equal(
            [
                ("vc.arrow.Pay.Ev.Card.Open.0", VerificationState.Verified),
                ("vc.arrow.Pay.Ev.Card.Open.1", VerificationState.Failed),
                ("vc.arrow.Pay.Ev.Card.Open.2", VerificationState.Verified),
            ],
            Arrows(cards));
    }

    /// <summary>
    /// A source that destructures a type case by its record's field (#744
    /// with #1241, D8 and D16): the solver binds the field through the case
    /// (SmtExprEncoder.BindCase), so a chain whose second guard repeats the
    /// first is shadowed (Failed) and the catch-all is reached.
    /// </summary>
    [Fact]
    public void ATypeCasesRecordPattern_InASource_ReadsTheFieldItBinds()
    {
        var lamp = Run("""
            module Test.FactChains

            shape Card {
              Number: Integer
            }

            union Ev {
              Reading(N: Integer)
            }

            union Lamp(Card) {
              Off
              On

              transitions {
                init Off
                Park(c: Card): Off => c
                Ev {
                  Reading evt {
                    Card { Number: v } => On when v > 10
                    Card { Number: w } => On when w > 10
                    _ => unchanged
                  }
                }

                verify "readings" {
                  Park(Off, Card { Number: 11 }) == Card { Number: 11 }
                  [Ev.Reading(1)] from Card { Number: 11 } == On
                  [Ev.Reading(1)] from Card { Number: 1 } == Card { Number: 1 }
                }
              }
            }
            """);
        Assert.Equal(
            [
                ("vc.arrow.Lamp.Ev.Reading.Card.0", VerificationState.Verified),
                ("vc.arrow.Lamp.Ev.Reading.Card.1", VerificationState.Failed),
                ("vc.arrow.Lamp.Ev.Reading.Card.2", VerificationState.Verified),
            ],
            Arrows(lamp));
    }
}
