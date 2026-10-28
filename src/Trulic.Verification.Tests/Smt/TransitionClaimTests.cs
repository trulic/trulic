using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A <c>transitions</c> block's <c>verify … forall</c> claim (#744, R2.6) is
/// discharged like a function's: through a hidden function that does what the
/// transition does. The claim reports under its host, by its own name, and
/// the hidden function's name reaches no result. A union machine and a field
/// machine are both covered; a transition the tier cannot build is refused
/// with the reason, never proven.
/// </summary>
public class TransitionClaimTests
{
    private static ProofConjectureDispatcher.Output Run(string source)
    {
        var module = SourceModule(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "the fixture must analyse clean:\n" + string.Join("\n", errors));
        return ProofConjectureDispatcher.Run([module], ["test.trulic"]);
    }

    private static Trulic.Compiler.Ast.ModuleDecl SourceModule(string source) => TrulicParser.Parse(source);

    private static VerificationResult Claim(ProofConjectureDispatcher.Output output, string entry) =>
        Assert.Single(output.Results, r => r.EntryName == entry);

    private const string UnionMachine = """
        module Test.Claims

        error JobError {
          GaveUp
        }

        union Job {
          Candidate
          Failed
          Done

          transitions {
            Fail(attempts: Integer) {
              Candidate => Failed when attempts >= 3
                check attempts < 10 rejects JobError.GaveUp
              Candidate => Candidate
            }
            Finish: Candidate => Done

            verify "f" {
              Fail(Candidate, 3) == Failed
              Fail(Candidate, 0) == Candidate
              Fail(Candidate, 10) rejects JobError.GaveUp
              Fail(Done, 1) rejects NotAllowed
              Finish(Candidate) == Done
            }
            verify "three attempts fail a candidate" forall (state, attempts) where attempts >= 3 {
              Fail(state, attempts) == Failed
            }
            verify "fail keeps a candidate below three" forall (state: Job, attempts: Integer) where attempts < 3 {
              Fail(state, attempts) == Candidate
            }
            verify "fail never fails" forall (state, attempts) {
              Fail(state, attempts) == Candidate
            }
          }
        }
        """;

    [Fact]
    public void AUnionMachinesClaims_AreProvenOrFailed_UnderTheHost()
    {
        var output = Run(UnionMachine);

        var three = Claim(output, "forall_Job_three_attempts_fail_a_candidate");
        Assert.Equal(VerificationState.Verified, three.State);
        Assert.Equal("Test.Claims.Job", three.TargetFunction);
        Assert.Equal(
            VerificationState.Verified,
            Claim(output, "forall_Job_fail_keeps_a_candidate_below_three").State);

        // The claim assumes the transition succeeds: the source is a
        // `Candidate` and the check holds, so the witness is a candidate the
        // first arrow takes, written as its variant.
        var never = Claim(output, "forall_Job_fail_never_fails");
        Assert.Equal(VerificationState.Failed, never.State);
        Assert.Contains("state = Candidate", never.Message, StringComparison.Ordinal);
        Assert.Matches(@"attempts = [3-9]\b", never.Message);
    }

    [Fact]
    public void TheHiddenFunction_ReachesNoResultAndNoDiagnostic()
    {
        var output = Run(UnionMachine);

        Assert.All(output.Results, r =>
        {
            Assert.DoesNotContain("__transition", r.EntryName, StringComparison.Ordinal);
            Assert.DoesNotContain("__transition", r.TargetFunction, StringComparison.Ordinal);
            Assert.DoesNotContain("__transition", r.Message ?? "", StringComparison.Ordinal);
        });
        Assert.All(output.Diagnostics, d =>
            Assert.DoesNotContain("__transition", d.Message, StringComparison.Ordinal));
    }

    private const string FieldMachine = """
        module Test.Claims

        error OrderError {
          Short
        }

        union OrderStatus {
          Draft
          Paid
          Shipped
        }

        shape Order {
          Status: OrderStatus
          Total: Integer
          PaidAmount: Integer

          transitions on Status {
            Pay(amount: Integer) {
              Draft => Paid when amount >= Total
                with { PaidAmount: amount }
              otherwise rejects OrderError.Short
            }
            Ship: Paid => Shipped

            verify "pay" {
              Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 5) is { Status: OrderStatus.Paid, PaidAmount: 5 }
              Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 4) rejects OrderError.Short
              Pay(Order { Status: OrderStatus.Paid, Total: 5, PaidAmount: 5 }, 4) rejects NotAllowed
              Ship(Order { Status: OrderStatus.Paid, Total: 5, PaidAmount: 5 }) is { Status: OrderStatus.Shipped }
            }
            verify "a paid order covers its total" forall (state, amount) {
              Pay(state, amount) is { Status: Paid, PaidAmount: amount }
            }
            verify "pay keeps the total" forall (state, amount) {
              Pay(state, amount) is { Total: state.Total }
            }
            verify "shipping keeps the payment" forall (state) {
              Ship(state) == state with { Status: OrderStatus.Shipped }
            }
            verify "pay records the total" forall (state, amount) {
              Pay(state, amount) is { PaidAmount: state.Total }
            }
          }
        }
        """;

    [Fact]
    public void AFieldMachinesClaims_ReadTheGovernedFieldAndTheUpdates()
    {
        var output = Run(FieldMachine);

        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Order_a_paid_order_covers_its_total").State);
        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Order_pay_keeps_the_total").State);
        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Order_shipping_keeps_the_payment").State);

        // `amount >= Total` lets an order be overpaid, so the recorded payment
        // is not always the total.
        var records = Claim(output, "forall_Order_pay_records_the_total");
        Assert.Equal(VerificationState.Failed, records.State);
        Assert.Equal("Test.Claims.Order", records.TargetFunction);
    }

    [Fact]
    public void ClaimsOnTwoOverloadsOfAName_AreEachAboutTheirOwn()
    {
        // `Go(x)` comes before `Go(x, y)`. Each claim is proven against the
        // overload its rows call, and a false claim on the second fails.
        var output = Run("""
            module Test.Claims

            union Light {
              Off
              On
              Dim

              transitions {
                Go(x: Integer): Off => On
                Go(x: Integer, y: Integer): Off => Dim

                verify "go" {
                  Go(Off, 1) is On
                  Go(Off, 1, 2) is Dim
                }
                verify "one argument turns on" forall (state, x) {
                  Go(state, x) == On
                }
                verify "two arguments dim" forall (state, x, y) {
                  Go(state, x, y) == Dim
                }
                verify "two arguments turn on" forall (state, x, y) {
                  Go(state, x, y) == On
                }
              }
            }
            """);

        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Light_one_argument_turns_on").State);
        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Light_two_arguments_dim").State);
        Assert.Equal(VerificationState.Failed, Claim(output, "forall_Light_two_arguments_turn_on").State);
    }

    /// <summary>
    /// An arrow into a state with a payload is built, and Z3 reads the case
    /// it enters (#744): a claim over a `String` input is proven. A `String`
    /// literal is a value this tier cannot state (ADR-0028), so a claim that
    /// writes one is refused with that reason, never proven.
    /// </summary>
    [Fact]
    public void AnArrowIntoAPayloadState_IsProven_AndAStringLiteralIsRefusedWithItsReason()
    {
        var output = Run("""
            module Test.Claims

            union Job {
              Candidate
              Failed(Reason: String)

              transitions {
                Fail(reason: String) {
                  Candidate => Failed(reason)
                }

                verify "f" {
                  Fail(Candidate, "x") == Failed("x")
                }
                verify "fail records the reason" forall (state, reason) {
                  Fail(state, reason) == Failed(reason)
                }
                verify "fail records a fixed reason" forall (state) {
                  Fail(state, "x") == Failed("x")
                }
              }
            }
            """);

        var proven = Claim(output, "forall_Job_fail_records_the_reason");
        Assert.True(proven.State == VerificationState.Verified && proven.SampledCases is null or 0,
            $"{proven.State}: {proven.Message}");
        var refused = Claim(output, "forall_Job_fail_records_a_fixed_reason");
        Assert.Equal(VerificationState.Refused, refused.State);
        Assert.Contains("the literal `\"x\"` is refused", refused.Message, StringComparison.Ordinal);
        Assert.Contains("the sampler did not answer either", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A claim through an arrow into a payload state (#744; local recheck R3
    /// of 5d25a5ed, repros e18e and e18f): Z3 builds the case the arrow
    /// enters, as its constructor over the field values, and compares two
    /// cases field by field. A false claim is Failed with the counterexample
    /// and a true one is proven, whether the target is written as a call or
    /// as a record literal. The claim used to be refused before either tier
    /// ran, so a false one reported only "sampled, not proven".
    /// </summary>
    [Fact]
    public void AClaimThroughAnArrowIntoAPayloadState_IsAnsweredByZ3()
    {
        var output = Run("""
            module Test.Claims

            union Room {
              Free
              Hold(Until: Integer)
              Checking(Rid: Integer, Nights: Integer)

              transitions {
                init Free
                Park(n: Integer) {
                  Free => Hold(n) when n > 0
                  Free => Hold(1)
                }
                Check(n: Integer) {
                  Free => Checking { Rid: 1, Nights: n } when n > 0
                  Free => Checking { Rid: 1, Nights: 1 }
                }
                Leave: [Hold, Checking] => Free

                verify "v" {
                  Park(Free, 2) == Hold(2)
                  Park(Free, 0) == Hold(1)
                  Check(Free, 2) == Checking { Rid: 1, Nights: 2 }
                  Check(Free, 0) == Checking { Rid: 1, Nights: 1 }
                  Leave(Hold(2)) == Free
                }
                verify "parks" forall (n: Integer) where n > 0 {
                  Park(Free, n) == Hold(n)
                }
                verify "parks one late" forall (n: Integer) where n > 0 {
                  Park(Free, n) == Hold(n + 1)
                }
                verify "checks in" forall (n: Integer) where n > 0 {
                  Check(Free, n) == Checking { Rid: 1, Nights: n }
                }
                verify "checks in as another" forall (n: Integer) where n > 0 {
                  Check(Free, n) == Checking { Rid: 2, Nights: n }
                }
              }
            }
            """);

        foreach (var held in new[] { "forall_Room_parks", "forall_Room_checks_in" })
        {
            var claim = Claim(output, held);
            Assert.True(claim.State == VerificationState.Verified && claim.SampledCases is null or 0, $"{held}: {claim.State}: {claim.Message}");
        }
        foreach (var wrong in new[] { "forall_Room_parks_one_late", "forall_Room_checks_in_as_another" })
        {
            var claim = Claim(output, wrong);
            Assert.True(claim.State == VerificationState.Failed && claim.SampledCases is null or 0, $"{wrong}: {claim.State}: {claim.Message}");
            Assert.Contains("n = ", claim.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A claim whose row starts from a case with a payload (`Leave(Hold(n))`,
    /// #744; recheck P1 of 7b3bf025, repros b1b, b3, b10b): the arrow's source
    /// is a case test on the state, not an equality with a value, so Z3
    /// answers it. It was refused with the interpreter's words.
    /// </summary>
    [Fact]
    public void AClaimStartingFromAPayloadState_TestsTheStatesCase()
    {
        var output = Run("""
            module Test.Claims

            union Room {
              Free
              Busy
              Hold(Until: Integer)

              transitions {
                init Free
                Leave {
                  Hold => Free
                  Free => Busy
                }
                Park(n: Integer): Free => Hold(n)

                verify "v" {
                  Leave(Hold(3)) == Free
                  Leave(Free) == Busy
                }
                verify "true claim" forall (n: Integer) {
                  Leave(Hold(n)) == Free
                }
                verify "false claim" forall (n: Integer) {
                  Leave(Hold(n)) == Busy
                }
              }
            }
            """);

        var proven = Claim(output, "forall_Room_true_claim");
        Assert.True(proven.State == VerificationState.Verified && proven.SampledCases is null or 0, $"{proven.State}: {proven.Message}");
        var failed = Claim(output, "forall_Room_false_claim");
        Assert.True(failed.State == VerificationState.Failed && failed.SampledCases is null or 0, $"{failed.State}: {failed.Message}");
        Assert.Contains("n = ", failed.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A field machine's claim whose rows build the record (`Room { Count: 0,
    /// State: Free }`) and compare it whole or by `is { … }` (#744; recheck
    /// P2 of 7b3bf025, repros b6, b6b, b6c): Z3 builds the record as a value
    /// whose fields are the literal's, so a true claim is proven and a false
    /// one fails. The record literal was "ConstructExpr is not encoded".
    /// </summary>
    [Theory]
    [InlineData("Free => Busy", "with { Count: Count + n }", "is { Count: n }", "is { Count: n + 1 }")]
    [InlineData("Free => Checking { Nights: n, Rid: 1 }", "with { Count: Count + 1 }",
        "== Room { Count: 1, State: Checking { Rid: 1, Nights: n } }",
        "== Room { Count: 1, State: Checking { Rid: 2, Nights: n } }")]
    [InlineData("Free => Checking { Nights: n, Rid: 1 }", "with { Count: Count + 1 }",
        "is { Count: 1 }", "is { State: Checking { Rid: 2, Nights: n } }")]
    public void AFieldMachinesClaimOverARecordLiteral_IsAnsweredByZ3(
        string arrow, string update, string holds, string fails)
    {
        var output = Run($$"""
            module Test.Claims

            union S {
              Free
              Busy
              Checking(Rid: Integer, Nights: Integer)
            }

            shape Room {
              Count: Integer
              State: S

              transitions on State {
                init { Count: 0, State: Free }
                Check(n: Integer): {{arrow}}
                  {{update}}

                verify "v" {
                  Check(Room { Count: 0, State: Free }, 2) is { Count: 2 }
                }
                verify "holds" forall (n: Integer) where n < 1000 && n > 0 {
                  Check(Room { Count: 0, State: Free }, n) {{holds}}
                }
                verify "fails" forall (n: Integer) where n < 1000 && n > 0 {
                  Check(Room { Count: 0, State: Free }, n) {{fails}}
                }
              }
            }
            """);

        var proven = Claim(output, "forall_Room_holds");
        Assert.True(proven.State == VerificationState.Verified && proven.SampledCases is null or 0, $"{proven.State}: {proven.Message}");
        var failed = Claim(output, "forall_Room_fails");
        Assert.True(failed.State == VerificationState.Failed && failed.SampledCases is null or 0, $"{failed.State}: {failed.Message}");
        Assert.Contains("n = ", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AGuardedArrowsUpdateThatCanOverflow_IsRefused_NotProven()
    {
        // The transition's function is a conditional over its arrows; the
        // claim reads the count off it, and the update can overflow.
        var output = Run("""
            module Test.Claims

            union Phase {
              Open
            }

            shape Counter {
              Phase: Phase
              Count: Integer

              transitions on Phase {
                Bump(go: Boolean) {
                  Open => Open when go
                    with { Count: Count + 1 }
                  Open => Open
                }

                verify "bump" {
                  Bump(Counter { Phase: Phase.Open, Count: 1 }, true) is { Phase: Phase.Open, Count: 2 }
                  Bump(Counter { Phase: Phase.Open, Count: 1 }, false) is { Phase: Phase.Open, Count: 1 }
                }
                verify "a taken bump adds one" forall (state, go) where go {
                  Bump(state, go) == state with { Count: state.Count + 1 }
                }
              }
            }
            """);

        Assert.Equal(VerificationState.Refused, Claim(output, "forall_Counter_a_taken_bump_adds_one").State);
    }

    /// <summary>
    /// A whole record's command (#744) starts from <c>_</c> and updates the
    /// record: its claims are built as a field machine's are, with no union
    /// to read (Codex round 3 class audit). They were refused as if the
    /// record's state were a union this tier did not know.
    /// </summary>
    [Fact]
    public void AWholeRecordsClaims_ReadTheRecordAndItsUpdates()
    {
        var output = Run("""
            module Test.Claims

            shape Counter {
              Count: Integer
              Step: Integer

              transitions {
                init { Count: 0, Step: 1 }
                Set(n: Integer) {
                  _ => with { Count: n } when n > 0
                  _ => unchanged
                }

                verify "set" {
                  Set(Counter { Count: 0, Step: 1 }, 2) is { Count: 2 }
                  Set(Counter { Count: 3, Step: 1 }, 0) is { Count: 3 }
                }
                verify "set keeps the step" forall (state, n) {
                  Set(state, n) is { Step: state.Step }
                }
                verify "set always sets" forall (state, n) {
                  Set(state, n) is { Count: n }
                }
              }
            }
            """);

        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Counter_set_keeps_the_step").State);
        // `_ => unchanged` keeps the count when n is not positive.
        var sets = Claim(output, "forall_Counter_set_always_sets");
        Assert.Equal(VerificationState.Failed, sets.State);
        Assert.Equal("Test.Claims.Counter", sets.TargetFunction);
    }

    /// <summary>
    /// A union whose states include one with a payload (#744, showcase):
    /// a claim compares the transition's result with a payload-free state,
    /// <c>== Paid</c> or <c>is Paid</c>. That comparison is the state's
    /// recogniser, since every value of a payload-free variant is that value
    /// (§3.7.5), so it is proven. It was refused: equality at the union was
    /// expanded only when no variant carried a payload.
    /// </summary>
    private const string PayloadUnion = """
        module Test.Claims

        error OrderError {
          WrongAmount
        }

        union OrderStatus {
          Draft
          Submitted
          Paid
          Cancelled(Reason: String)

          transitions {
            init Draft
            Submit: Draft => Submitted
            Pay(amount: Integer) {
              Submitted => Paid when amount > 0
              otherwise rejects OrderError.WrongAmount
            }
            Cancel(reason: String): [Draft, Submitted] => Cancelled(reason)

            verify "paying" {
              Pay(Submitted, 25) == Paid
              Pay(Submitted, 0) rejects OrderError.WrongAmount
              Cancel(Draft, "x") == Cancelled("x")
            }
            verify "any positive amount pays" forall (amount) where amount > 0 {
              Pay(Submitted, amount) == Paid
            }
            verify "any positive amount is paid" forall (amount) where amount > 0 {
              Pay(Submitted, amount) is Paid
            }
            verify "paying from any state pays" forall (state, amount) {
              Pay(state, amount) == Paid
            }
            verify "paying submits" forall (amount) {
              Pay(Submitted, amount) == Submitted
            }
          }
        }
        """;

    [Fact]
    public void AClaimOverAUnionWithAPayloadState_ComparesThePayloadFreeStateByItsRecogniser()
    {
        var output = Run(PayloadUnion);

        var pays = Claim(output, "forall_OrderStatus_any_positive_amount_pays");
        Assert.True(pays.State == VerificationState.Verified, pays.Message);
        Assert.Null(pays.Reason);
        var paid = Claim(output, "forall_OrderStatus_any_positive_amount_is_paid");
        Assert.True(paid.State == VerificationState.Verified, paid.Message);
        Assert.Equal(VerificationState.Verified, Claim(output, "forall_OrderStatus_paying_from_any_state_pays").State);

        var submits = Claim(output, "forall_OrderStatus_paying_submits");
        Assert.Equal(VerificationState.Failed, submits.State);
        Assert.Matches(@"amount = [1-9]", submits.Message);
    }

    /// <summary>
    /// The sampler answers a transition's claim when Z3 does not (#744). Its
    /// rows pass the state first, which the typing pass binds as the
    /// receiver, while the hidden function takes it as a parameter, so the
    /// row was read as one input short and the sampler threw.
    /// </summary>
    [Fact]
    public void TheSampler_AnswersATransitionsClaim_ReadingTheStateAsTheFirstParameter()
    {
        var parsed = SourceModule(PayloadUnion);
        var modules = new[] { parsed };
        var module = ProofClaimKeys.Normalize(modules, 0, UfcsRewriter.BuildCalleeEmits(modules));
        var analysis = ModuleAnalysis.Build(module, modules);
        var claims = TransitionClaimFunctions.Build(module, analysis);

        var pays = claims.Single(c => c.Source.Name == "any positive amount pays");
        var held = ConjectureSampler.Sample(pays.Block!, pays.Function!, module, analysis, 0xC0FFEE, caseCount: 50);
        Assert.True(held.Outcome == ConjectureSampler.Outcome.Verified, held.Detail);

        var submits = claims.Single(c => c.Source.Name == "paying submits");
        var failed = ConjectureSampler.Sample(submits.Block!, submits.Function!, module, analysis, 0xC0FFEE, caseCount: 50);
        Assert.True(failed.Outcome == ConjectureSampler.Outcome.Failed, failed.Detail);
    }

    /// <summary>
    /// A union whose states include a type case (#744 with #1241, D8): the
    /// type case is a state holding a value of its type. A claim whose
    /// transitions stay among the payload-free states is proven as over any
    /// other union with a payload state; a claim that enters the type case,
    /// or starts from a value of it, is refused with the reason. It was
    /// left Unverified with an encoder error, which fails the build.
    /// </summary>
    [Fact]
    public void AClaimOverAUnionWithATypeCaseState_IsProvenAmongTheOtherStates_AndRefusedThroughTheTypeCase()
    {
        var output = Run("""
            module Test.Claims

            shape Card {
              Number: Integer
            }

            union St(Card) {
              Idle
              Running

              transitions {
                init Idle
                Start: Idle => Running
                Park(c: Card): Running => c
                Resume: Card => Idle

                verify "moves" {
                  Start(Idle) == Running
                  Park(Running, Card { Number: 1 }) == Card { Number: 1 }
                  Resume(Card { Number: 1 }) == Idle
                }
                verify "starting runs" forall (state) {
                  Start(state) == Running
                }
                verify "a parked card resumes" forall (n: Integer) {
                  Resume(Card { Number: n }) == Idle
                }
                verify "parking holds the card" forall (n: Integer) {
                  Park(Running, Card { Number: n }) == Card { Number: n }
                }
              }
            }
            """);

        var starts = Claim(output, "forall_St_starting_runs");
        Assert.True(starts.State == VerificationState.Verified, starts.Message);

        var resumes = Claim(output, "forall_St_a_parked_card_resumes");
        Assert.True(resumes.State == VerificationState.Refused, $"{resumes.State}: {resumes.Message}");
        Assert.Contains("the type case `Card`", resumes.Message, StringComparison.Ordinal);

        var parks = Claim(output, "forall_St_parking_holds_the_card");
        Assert.True(parks.State == VerificationState.Refused, $"{parks.State}: {parks.Message}");
    }

    /// <summary>
    /// An arrow whose source is a pattern that binds (#744 with #1241, D16)
    /// reads the state's payload by the names it binds. The hidden function
    /// compares the state with a case and binds no payload, so a claim about
    /// such a transition is refused with the reason, not read as one whose
    /// guard names nothing.
    /// </summary>
    [Fact]
    public void AClaimOverATransitionWhoseSourceBinds_IsRefusedWithTheReason()
    {
        var output = Run("""
            module Test.Claims

            error StError {
              Blank
            }

            union St {
              Idle
              Closed(Reason: String)

              transitions {
                init Idle
                Close(why: String): Idle => Closed(why)
                Reopen {
                  Closed(reason) => Idle when reason != ""
                  otherwise rejects StError.Blank
                }
                Start: Idle => unchanged

                verify "moves" {
                  Close(Idle, "x") == Closed("x")
                  Reopen(Closed("x")) == Idle
                  Reopen(Closed("")) rejects StError.Blank
                  Start(Idle) == Idle
                }
                verify "a stated reason reopens" forall (r: String) where r != "" {
                  Reopen(Closed(r)) == Idle
                }
                verify "starting stays" forall (state) {
                  Start(state) == state
                }
              }
            }
            """);

        var reopens = Claim(output, "forall_St_a_stated_reason_reopens");
        Assert.True(reopens.State == VerificationState.Refused, $"{reopens.State}: {reopens.Message}");
        Assert.True(reopens.Message!.Contains("`Closed(reason)`", StringComparison.Ordinal), reopens.Message);
        Assert.Contains("binds `reason`", reopens.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A case or a record built with an <c>Option</c> or a <c>List</c> value
    /// (#744; recheck R5 of d6450973): those fields have no scalar sort, so
    /// the build refuses and the sampler is asked, as it was before cases
    /// were built in Z3. The claim is never left undischarged, which failed
    /// the build.
    /// </summary>
    [Fact]
    public void ACaseOrRecordHoldingAnOptionOrAList_IsRefusedAndSampled_NotUndischarged()
    {
        var output = Run("""
            module Test.Claims

            union Room {
              Free
              Hold(Slot: Option<Integer>)
              Bag(Items: List<Integer>)

              transitions {
                init Free
                Park(n: Integer): Free => Hold(Some(n))
                Clear: Free => Hold(None)
                Fill(n: Integer): Free => Bag([n])

                verify "v" {
                  Park(Free, 1) == Hold(Some(1))
                  Fill(Free, 1) == Bag([1])
                }
                verify "parks" forall (n: Integer) {
                  Park(Free, n) == Hold(Some(n))
                }
                verify "parks one late" forall (n: Integer) where n < 1000 {
                  Park(Free, n) == Hold(Some(n + 1))
                }
                verify "clears" forall (n: Integer) {
                  Clear(Free) == Hold(None)
                }
                verify "fills" forall (n: Integer) {
                  Fill(Free, n) == Bag([n])
                }
              }
            }

            shape Slot {
              At: Option<Integer>
            }

            pure Reserve(n: Integer): Room
              verify "h" { (1) == Hold(Some(1)) }
              verify "holds" forall (n: Integer) { (n) == Hold(Some(n)) }
            {
              return Hold(Some(n));
            }

            pure Place(n: Integer): Slot
              verify "p" { (1) == Slot { At: Some(1) } }
              verify "places" forall (n: Integer) { (n) == Slot { At: Some(n) } }
            {
              return Slot { At: Some(n) };
            }
            """);

        foreach (var entry in new[]
        {
            "forall_Room_parks", "forall_Room_parks_one_late", "forall_Room_clears", "forall_Room_fills",
            "forall_Reserve_holds", "forall_Place_places",
        })
        {
            var claim = Claim(output, entry);
            Assert.True(claim.State != VerificationState.Unverified,
                $"{entry} is undischarged: {claim.Message}");
            Assert.True(claim.State == VerificationState.Refused || claim.SampledCases is > 0,
                $"{entry} was not refused to the sampler: {claim.State}: {claim.Message}");
            Assert.True(claim.State != VerificationState.Failed || entry == "forall_Room_parks_one_late",
                $"{entry}: {claim.Message}");
        }
    }
}
