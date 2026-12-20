using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// End-to-end tests for <see cref="VerifyRunner"/>: parse → analyze →
/// emit → Roslyn compile → manifest discover → execute, all from a
/// .trulic source file on disk.
/// </summary>
public class VerifyRunnerTests : IDisposable
{
    [Theory]
    [InlineData("m.set(k, b)", 19, VerificationState.Unverified)]
    [InlineData("(k == \"b\" ? m : m.set(\"a\", b)).set(k, b)", 20, VerificationState.Verified)]
    public void StoredMapChecksTheCompletedCallAndItsElementsOnce(string call, int column, VerificationState replaced)
    {
        WriteSource("T.trulic", $$"""
            module Test.ElementCheck
            error E { Bad }
            shape B { N: Integer }
            type BA: B check value.N >= 0 rejects E.Bad
              verify "neg" { (B { N: -1 }) rejects E.Bad }
            type Prices: Map<String, BA>
              check value.Length > 1 rejects E.Bad
              verify "short" { (Map { "a": BA(B { N: 3 }) }) rejects E.Bad }
            pure F(m: Map<String, B>, b: B, k: String): Integer
            {
              let p: Prices = {{call}};
              return p.Length;

              verify "ok" { (Map<String, B> { "a": B { N: 3 } }, B { N: 3 }, "b") == 2 }
              verify "replace" { (Map<String, B> { "a": B { N: -3 } }, B { N: 3 }, "c") == 2 }
              verify "invalid" { (Map<String, B> { "a": B { N: -3 } }, B { N: 3 }, "b") == 2 }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        AssertMapDiagnostics(run,
            (11, column, "implicit stored-container landing into `BA` requires an element proof the encoder cannot express",
                "construct each checked element explicitly, proving its checks or handling its rejection before storing the container"),
            SetRefusal(11, column, call));
        var verified = VerificationState.Verified;
        var invalid = VerificationState.Unverified;
        Assert.Equal([("F_ok", verified), ("F_replace", replaced), ("F_invalid", invalid),
                ("type_BA_neg", verified), ("type_Prices_short", verified)],
            run.Results.Where(r => r.Claim == ModuleVcClaim.None).Select(r => (r.EntryName, r.State)));
        Assert.All(run.Results.Where(r => r.State == invalid),
            r => Assert.Contains("is not a valid BA", r.Message));
    }

    [Fact]
    public void ConditionalMapChecksEachBranchAndTheLaterSetOnce()
    {
        WriteSource("T.trulic", """
            module Test.BranchDest
            error E { Bad }
            type Prices: Map<String, Integer> check value.Length > 1 rejects E.Bad
              verify "short" { (Map { "a": 1 }) rejects E.Bad }
            pure H(m: Map<String, Integer>, o: Map<String, Integer>, flag: Boolean): Integer
            {
              let q: Prices = flag ? m : o;
              let p: Prices = q.set("c", 3);
              return p.Length;

              verify "t" { (m: Map { "a": 1, "b": 2 }, o: Map { "a": 1 }, flag: true) == 3 }
              verify "f" { (m: Map { "a": 1 }, o: Map { "a": 1, "b": 2 }, flag: false) == 3 }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        AssertMapDiagnostics(run, BranchFailure(26, "m"), BranchFailure(30, "o"), SetRefusal(8, 19, "q.set(\"c\", 3)"));
        Assert.Equal(["H_t", "H_f", "type_Prices_short"], run.Results
            .Where(r => r.Claim == ModuleVcClaim.None).Select(r => r.EntryName));
        Assert.All(run.Results.Where(r => r.Claim == ModuleVcClaim.None), r => Assert.Equal(VerificationState.Verified, r.State));
    }

    private static (int, int, string, string) BranchFailure(int column, string name) =>
        (7, column, $"`{name}` may not be a valid Prices: Z3 found a value of it, which fails `value.Length > 1` (E.Bad).",
            PricesHelp(name, $"`{name}`"));

    private static (int, int, string, string) SetRefusal(int line, int column, string call) =>
        (line, column, $"cannot prove that `{call}` is a valid Prices: Z3 does not read `{call}` (member call `set` is not encoded).",
            PricesHelp(call, "the value"));

    private static string PricesHelp(string value, string subject) =>
        $"Remedies, in order: 1) take {subject} as a `Prices` parameter, so the caller lands it; "
        + $"2) guard the landing with `if ({value}.Length > 1) {{ … }}`; "
        + $"3) handle it with `match Prices({value}) {{ E.Bad => …  w => … }}`; "
        + "4) declare the rejection: `rejects E.Bad`.";

    private static void AssertMapDiagnostics(VerifyRun run, params (int Line, int Column, string Message, string Help)[] errors)
    {
        Assert.Equal(errors.Select(e => ("TRULIC3020", DiagnosticSeverity.Error, e.Line, e.Column, e.Message, e.Help)),
            run.Diagnostics.Select(d => (d.Code, d.Severity, d.Location.Line, d.Location.Column, d.Message, d.Help!)));
    }

    private readonly string _tempDir;

    public VerifyRunnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Empty_Input_Directory_Returns_Empty_Run()
    {
        var run = VerifyRunner.Run(_tempDir);

        Assert.Empty(run.Diagnostics);
        Assert.Empty(run.Results);
        Assert.False(run.HasFailures);
    }

    [Fact]
    public void Passing_Verify_Yields_Verified_Result()
    {
        WriteSource("test.trulic", """
            module Test.E

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
        var (verified, _, _, _) = run.Counts();
        Assert.Equal(1, verified);
    }

    [Fact]
    public void CollectionIntrinsicChain_InARowValue_CompilesAndVerifies()
    {
        // A verify-row value built from collection intrinsics over a numeric
        // list literal — `([1, 2].map(x => x * 2)) == 6`-style — failed HOST
        // compile twice over: the manifest lowers `.map` to
        // `.Select(...).ToImmutableList()` but its header carried no
        // `using System.Linq` / `System.Collections.Immutable` (CS1061), and
        // the un-coerced list literal emitted `TrulicList.Of(1, 2)` at `int`
        // width against the parameter's `TrulicList<long>` element
        // expectation (CS1503). The hole row is the differential: Verified
        // must mean the row RAN and agreed, so a wrong expected value on the
        // identical shape must report Failed.
        WriteSource("test.trulic", """
            module Test.Rows

            pure Total(xs: List<Integer>): Integer
            {
              return xs.reduce((acc, x) => acc + x)

              verify "doubled then totalled" {
                ([1, 2].map(x => x * 2)) == 6
              }
            }

            pure MissedTotal(xs: List<Integer>): Integer
            {
              return xs.reduce((acc, x) => acc + x)

              verify "hole" {
                ([1, 2].map(x => x * 2)) == 7
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(2, run.Results.Count);
        var verified = Assert.Single(run.Results, r => r.State == VerificationState.Verified);
        Assert.Contains("Total", verified.EntryName, StringComparison.Ordinal);
        var failed = Assert.Single(run.Results, r => r.State == VerificationState.Failed);
        Assert.Contains("MissedTotal", failed.EntryName, StringComparison.Ordinal);
    }

    [Fact]
    public void FoldSeedWidth_InARowValue_CompilesAndVerifies()
    {
        // Fold-seed width in a verify-row value: `([1, 2, 3].fold(0, …)) == 6`
        // failed HOST compile — the list literal pins `TrulicList.Of<long>`
        // (55775a9) but the bare integer seed fixed TAccumulate=int against
        // the `long` elements (CS0266/CS1662). The row input is targeted at
        // the parameter's declared scalar, so EmitCoerced pins the seed width:
        // `long` for the Integer rows (negated seed included, 322cbf0's
        // shape family), `decimal` for the Decimal row. The hole row is the
        // differential: Verified must mean the row RAN and agreed, so the
        // identical shape with a wrong expected value must report Failed.
        WriteSource("test.trulic", """
            module Test.FoldSeed

            pure Identity(n: Integer): Integer
            {
              return n

              verify "folded seeds" {
                ([1, 2, 3].fold(0, (acc, x) => acc + x)) == 6
                ([5, 10].fold(-3, (acc, x) => acc + x)) == 12
              }
            }

            pure MissedIdentity(n: Integer): Integer
            {
              return n

              verify "hole" {
                ([1, 2, 3].fold(0, (acc, x) => acc + x)) == 7
              }
            }

            pure PassThrough(d: Decimal): Decimal
            {
              return d

              verify "decimal folded seed" {
                ([1.5, 2.5].fold(0, (acc, x) => acc + x).toDecimalExact()) == 4.0
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(4, run.Results.Count);
        var byState = run.Results.GroupBy(r => r.State).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(3, byState[VerificationState.Verified]);
        Assert.Equal(1, byState[VerificationState.Failed]);
        Assert.Equal(2, byState.Count);
        var failed = Assert.Single(run.Results, r => r.State == VerificationState.Failed);
        Assert.Contains("MissedIdentity", failed.EntryName, StringComparison.Ordinal);
    }

    [Fact]
    public void UnannotatedLet_FromVariantValue_Verifies_And_Still_Distinguishes_A_Hole()
    {
        // Owner-level differential for the variant-value typing widening:
        // `let c = Channel.RowFailure` now
        // types, so the match over it qualifies and the rows EXECUTE — and
        // `Verified` must mean proved, not merely typed, so the same fixture
        // narrowed to leave a real hole (a row asserting the wrong value)
        // must report Failed through the identical pipeline.
        WriteSource("test.trulic", """
            module Test.LetVariant

            union Channel {
              RowFailure
              Defect(Code: Integer)
            }

            pure Classify(flag: Boolean): Integer
            {
              let c = flag ? Channel.RowFailure : Channel.Defect(7)
              return match c {
                RowFailure => 1
                Defect(code) => code
              }

              verify "classified" {
                (true) == 1
                (false) == 7
              }
            }

            pure Misclassify(flag: Boolean): Integer
            {
              let c = flag ? Channel.RowFailure : Channel.Defect(7)
              return match c {
                RowFailure => 1
                Defect(code) => code
              }

              verify "hole" {
                (true) == 2
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(3, run.Results.Count);
        var byState = run.Results.GroupBy(r => r.State).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(2, byState[VerificationState.Verified]);
        Assert.Equal(1, byState[VerificationState.Failed]);
        Assert.Equal(2, byState.Count);
        var failed = Assert.Single(run.Results, r => r.State == VerificationState.Failed);
        Assert.Contains("Misclassify", failed.EntryName, StringComparison.Ordinal);
    }

    [Fact]
    public void Negative_Expected_Literal_Yields_Verified_Result()
    {
        // A negated numeric literal on the expected side parses as
        // UnaryExpr("-", literal) and must go through the LiteralCastType
        // width coercion — otherwise the boxed `long` actual never equals
        // the boxed `int` expected, failing a row whose rendered actual and
        // expected are identical ("-3" vs "-3").
        WriteSource("test.trulic", """
            module Test.Neg

            pure Negate(n: Integer): Integer
            {
              return 0 - n

              verify "negated" {
                (3) == -3
              }
            }

            pure Halve(d: Decimal): Rational
            {
              return d / 2.0

              verify "halved" {
                (-5.0) == -2.5
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void Comparison_Verify_Yields_Verified_When_Ordering_Holds()
    {
        // A verify row with `<=` must dispatch through Comparer<T>, not
        // EqualityComparer<T> — otherwise `(2) <= 5` would compare 4
        // (the actual) with 5 by equality and fail, even though 4 <= 5.
        WriteSource("test.trulic", """
            module Test.Cmp

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "less or equal" {
                (2) <= 5
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    [Fact]
    public void Comparison_Verify_Yields_Failed_When_Ordering_Breaks()
    {
        // `Double(2)` yields 4 which is *not* `< 4`. The ordering check
        // must surface as a real Failed outcome; the failure message
        // includes the operator so the diagnostic is unambiguous about
        // why a non-equal value tripped the check.
        WriteSource("test.trulic", """
            module Test.CmpFail

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "strictly less" {
                (2) < 4
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Failed, run.Results[0].State);
        Assert.Equal("4", run.Results[0].Actual);
        Assert.Contains("4", run.Results[0].Expected);
        Assert.Contains("<", run.Results[0].Expected);
    }

    [Fact]
    public void BareIs_And_IsNot_Verify_Dispatch_Equality_And_Inequality()
    {
        // `is value` is a synonym for `== value`; `is not value` is `!=`.
        WriteSource("test.trulic", """
            module Test.IsForms

            union Status { Draft, Active }

            pure Activate(s: Status): Status
            {
              return Status.Active

              verify "is forms" {
                (Status.Draft) is Status.Active
                (Status.Draft) is not Status.Draft
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void Pattern_Predicate_Verify_Yields_Verified_When_All_Hold()
    {
        // Boolean predicates inside `is { ... }` evaluate against the result:
        // `Total > 50.00` and the `.contains` intrinsic both pass here, and
        // mix freely with a `Status: Value` equality item.
        WriteSource("test.trulic", """
            module Test.Pred

            shape Order {
              Total: Decimal
              Status: String
              Items: List<String>
            }

            pure Build(): Order
            {
              return Order { Total: 60.00, Status: "Submitted", Items: ["widget"] }

              verify "constraints" {
                () is {
                  Total: > 50.00,
                  Status: "Submitted",
                  Items.contains("widget"),
                }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    [Fact]
    public void Pattern_Predicate_Verify_Lowers_Ufcs_Call_On_Subject_Field()
    {
        // A UFCS call on a bare subject field (`Amount.IsPositive()`, where
        // Amount is a primitive Decimal) must lower to `IsPositive(__value.Amount)`.
        // If it stayed a member call the emitted manifest would not compile, so
        // a Verified result proves the call both compiled and evaluated true.
        WriteSource("test.trulic", """
            module Test.PredUfcs

            shape Account {
              Amount: Decimal
            }

            pure IsPositive(amount: Decimal): Boolean
            {
              return amount > 0.00

              verify "positivity" {
                (1.00) == true
                (0.00) == false
              }
            }

            pure Build(): Account
            {
              return Account { Amount: 10.00 }

              verify "positive balance" {
                () is {
                  Amount.IsPositive(),
                }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // Three verify rows (IsPositive's two plus Build's one) all compile and
        // pass; a compile failure or a stray member call would surface here.
        Assert.False(run.HasFailures);
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void Pattern_Predicate_Verify_Yields_Failed_With_Predicate_Label()
    {
        // A false predicate must surface as Failed, with the predicate's
        // source text as the mismatch site.
        WriteSource("test.trulic", """
            module Test.PredFail

            shape Order {
              Total: Decimal
            }

            pure Build(): Order
            {
              return Order { Total: 10.00 }

              verify "too cheap" {
                () is {
                  Total: > 50.00,
                }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Failed, run.Results[0].State);
        Assert.Contains("Total > 50.00", run.Results[0].Actual);
    }

    [Theory]
    [InlineData("2026-02-01T10:00:00Z", VerificationState.Verified)]
    [InlineData("2026-03-01T10:00:00Z", VerificationState.Failed)]
    public void SampledClockClaimsUseEachRowsOwnValue(string clock, VerificationState expected)
    {
        WriteSource("test.trulic", $$"""
            module Test.Clock
            contextual Due(fixedDate: Boolean): Instant using [Moment] {
              if (fixedDate) {
                return "2026-02-01T10:00:00Z"
              }
              return Moment

              verify "deadline" { (true) == "2026-02-01T10:00:00Z" }
              verify "deadline is now" forall (fixedDate) {
                (fixedDate, Moment: "{{clock}}") == it(!fixedDate)
                (true) == it(false, Moment: "2026-02-01T10:00:00Z")
              }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        var claim = Assert.Single(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal((expected, true), (claim.State, claim.SampledCases is not null));
    }

    [Fact]
    public void A_Failed_Row_Skips_Its_Functions_Forall_Claims_And_No_Others()
    {
        // Q48: a red example row means the function's logic is wrong, so its
        // forall claim is not run; the claim of the function beside it still is.
        WriteSource("test.trulic", """
            module Test.Skip

            pure Wrong(n: Integer): Integer
            {
              return n * 2

              verify "wrong expectation" {
                (3) == 7
              }
              verify "doubling is even" forall (n) where n >= 0 && n <= 1000 {
                (n) == n + n
              }
            }

            pure Right(n: Integer): Integer
            {
              return n * 2

              verify "doubles" {
                (3) == 6
              }
              verify "doubling is even" forall (n) where n >= 0 && n <= 1000 {
                (n) == n + n
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var skipped = Assert.Single(run.SkippedClaims);
        Assert.Equal("Test.Skip.Wrong", skipped.TargetFunction);
        Assert.Equal(Trulic.Runtime.Internal.Verification.ClaimKind.Forall, skipped.Kind);
        Assert.DoesNotContain(run.Results, r => r.TargetFunction == "Test.Skip.Wrong" && r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        var rightProof = Assert.Single(run.Results, r => r.TargetFunction == "Test.Skip.Right" && r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, rightProof.State);
        Assert.Single(run.Results, r => r.State == VerificationState.Failed);
    }

    [Fact]
    public void Failing_Verify_Yields_Failed_Result_With_Actual_And_Expected()
    {
        WriteSource("test.trulic", """
            module Test.F

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 5
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Failed, run.Results[0].State);
        Assert.Equal("4", run.Results[0].Actual);
        Assert.Equal("5", run.Results[0].Expected);
    }

    [Fact]
    public void Multiple_Verifies_All_Execute()
    {
        WriteSource("test.trulic", """
            module Test.M

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "value 1" {
                (1) == 2
              }
              verify "value 2" {
                (3) == 6
              }
              verify "value 3" {
                (5) == 10
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void Parse_Error_Is_Surfaced_As_Diagnostic_With_No_Results()
    {
        WriteSource("test.trulic", "this is not valid trulic");

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        Assert.NotEmpty(run.Diagnostics);
        Assert.Empty(run.Results);
    }

    [Fact]
    public void Semantic_Error_Halts_Pipeline_Before_Emit()
    {
        // Reference to an undeclared shape produces a semantic error. The
        // pipeline must surface it as a diagnostic and skip emit/execute —
        // this exercises the post-analyzer HasErrors early-return branch.
        WriteSource("test.trulic", """
            module Test.SemanticErr

            pure NoSuchShape(x: NotDeclared): Integer
            {
              return 0

              verify "v" { (0) == 0 }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        Assert.NotEmpty(run.Diagnostics);
        Assert.Contains(run.Diagnostics, d =>
            d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Empty(run.Results);
    }

    [Fact]
    public void Cancellation_Mid_Parse_Throws_OperationCanceledException()
    {
        // Cancellation between file reads is the early bail-out path. We
        // write enough files that the cancellation token has time to fire
        // before parse completes.
        for (int i = 0; i < 5; i++)
        {
            WriteSource($"f{i}.trulic", $$"""
                module Test.Cancel{{i}}
                pure F(): Integer
                {
                  return 1

                  verify "v" { () == 1 }
                }
                """);
        }

        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<System.OperationCanceledException>(
            () => VerifyRunner.Run(_tempDir, cancellationToken: cts.Token));
    }

    private static string[] UntakenOutcomes(VerifyRun run) =>
        [.. run.Diagnostics.Where(d => d.Code == "TRULIC3005")
            .Select(d => $"({d.Location.Line},{d.Location.Column}) {d.Message}")];

    [Fact]
    public void OutcomeObligation_NamesEachOutcome_NoRowTakes()
    {
        // Two rows that both take the path of n = 10 pass, and leave the then
        // branches of the first three `if`s and the false side of the fourth
        // untaken: one TRULIC3005 each, at the outcome (#302).
        WriteSource("test.trulic", """
            module Test.D

            pure Classify(n: Integer): Integer
            {
              if (n > 100) { return 4 }
              if (n > 50)  { return 3 }
              if (n > 25)  { return 2 }
              if (n > 0)   { return 1 }
              return 0

              verify "row 1" {
                (10) == 1
              }
              verify "row 2" {
                (10) == 1
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        var untaken = UntakenOutcomes(run).ToArray();
        Assert.Equal(4, untaken.Length);
        static void AssertClassifyOutcome(string actual, string prefix, Func<long, bool> domain)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                actual,
                $"^{System.Text.RegularExpressions.Regex.Escape(prefix)}"
                + @"The inputs \(n = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
            Assert.True(match.Success, $"Unexpected untaken outcome message:\n{actual}");
            Assert.True(domain(long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)), $"Out-of-domain witness:\n{actual}");
        }
        AssertClassifyOutcome(untaken[0], "(5,16) Classify: then branch of `if (n > 100)` (line 5) is reached by no verify row. ", n => n > 100);
        AssertClassifyOutcome(untaken[1], "(6,16) Classify: then branch of `if (n > 50)` (line 6) is reached by no verify row. ", n => n > 50 && n <= 100);
        AssertClassifyOutcome(untaken[2], "(7,16) Classify: then branch of `if (n > 25)` (line 7) is reached by no verify row. ", n => n > 25 && n <= 50);
        AssertClassifyOutcome(untaken[3], "(8,3) Classify: the false side of `if (n > 0)` (line 8) is reached by no verify row. ", n => n <= 0);
    }

    [Fact]
    public void OutcomeObligation_IsMet_WhenRowsTakeEveryOutcome()
    {
        // The same body, with one row per path through it.
        WriteSource("test.trulic", """
            module Test.D

            pure Classify(n: Integer): Integer
            {
              if (n > 100) { return 4 }
              if (n > 50)  { return 3 }
              if (n > 25)  { return 2 }
              if (n > 0)   { return 1 }
              return 0

              verify "paths" {
                (200) == 4
                (60) == 3
                (30) == 2
                (10) == 1
                (0) == 0
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Empty(UntakenOutcomes(run));
    }

    private const string StatusMatch = """
        module Test.M

        union Status {
          Draft
          Submitted
          Paid
          Refunded
          Cancelled
        }

        pure Describe(s: Status): Integer
        {
          return match s {
            Draft => 0
            Submitted => 1
            Paid => 2
            Refunded => 3
            _ => -1
          };

        {ROWS}
        }
        """;

    [Fact]
    public void OutcomeObligation_Differentiates_Match_Arms()
    {
        // Regression for the #42 emitter-instrumentation gap: a function that
        // branches only via match must record the arm each row took, so rows
        // on every arm meet the obligation.
        WriteSource("match.trulic", StatusMatch.Replace("{ROWS}", """
              verify "arms" {
                (Status.Draft) == 0
                (Status.Submitted) == 1
                (Status.Paid) == 2
                (Status.Refunded) == 3
                (Status.Cancelled) == -1
              }
            """.TrimEnd(), System.StringComparison.Ordinal));

        var run = VerifyRunner.Run(_tempDir);

        var detail = string.Join("; ",
            run.Diagnostics.Select(d => $"{d.Code}:{d.Message}")
                .Concat(run.Results.Select(r => $"{r.EntryName}={r.State} actual={r.Actual} expected={r.Expected}")));
        Assert.False(run.HasFailures, detail);
        Assert.Empty(UntakenOutcomes(run));
    }

    [Fact]
    public void OutcomeObligation_NamesTheArms_RowsOnOneArmLeave()
    {
        // Counterpart: both rows take the Draft arm, so the other four are named.
        WriteSource("match.trulic", StatusMatch.Replace("{ROWS}", """
              verify "draft 1" {
                (Status.Draft) == 0
              }
              verify "draft 2" {
                (Status.Draft) == 0
              }
            """.TrimEnd(), System.StringComparison.Ordinal));

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        Assert.Equal(new[]
        {
            "(15,5) Describe: arm `Submitted => 1` (line 15) is reached by no verify row. The inputs (s = Status.Submitted) reach it: `trulic compile fix` adds the row `(Status.Submitted) == ___`, and the expected value is yours to state",
            "(16,5) Describe: arm `Paid => 2` (line 16) is reached by no verify row. The inputs (s = Status.Paid) reach it: `trulic compile fix` adds the row `(Status.Paid) == ___`, and the expected value is yours to state",
            "(17,5) Describe: arm `Refunded => 3` (line 17) is reached by no verify row. The inputs (s = Status.Refunded) reach it: `trulic compile fix` adds the row `(Status.Refunded) == ___`, and the expected value is yours to state",
            "(18,5) Describe: arm `_ => -1` (line 18) is reached by no verify row. The inputs (s = Status.Cancelled) reach it: `trulic compile fix` adds the row `(Status.Cancelled) == ___`, and the expected value is yours to state",
        }, UntakenOutcomes(run));
    }

    [Fact]
    public void Distinct_Trace_Aggregation_Differentiates_Table_Rows()
    {
        // Table-only branching: a decision table has one branch ID, with
        // outcome = row index. Four verify rows hitting the four distinct
        // RHS values must produce four distinct trace hashes: each row takes
        // its own table row.
        WriteSource("table.trulic", """
            module Test.T

            pure ShippingFee(zip: Integer): Decimal
            {
              return table (zip) {
                (90210) => 15.00
                (10001) => 0.00
                (30301) => 10.00
                (_) => 5.00
              }

              verify "premium" {
                (90210) == 15.00
              }
              verify "free" {
                (10001) == 0.00
              }
              verify "standard" {
                (30301) == 10.00
              }
              verify "other" {
                (99999) == 5.00
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var detail = string.Join("; ",
            run.Diagnostics.Select(d => $"{d.Code}:{d.Message}")
                .Concat(run.Results.Select(r => $"{r.EntryName}={r.State} a={r.Actual} e={r.Expected} m={r.Message}")));
        Assert.False(run.HasFailures, detail);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC3005");
    }

    [Fact]
    public void Verify_Runner_Handles_Rich_Source_With_Match_Reject_And_With_Update()
    {
        // Comprehensive shape: union, error, contextual function with
        // capabilities, pattern-match dispatch, reject + with-update + emit
        // — exercises many ManifestEmitter and walker branches in one
        // end-to-end test.
        WriteSource("rich.trulic", """
            module Test.Rich

            union OrderStatus {
              Draft
              Submitted
              Paid
            }

            shape Order {
              Id: Integer
              Status: OrderStatus
            }

            error OrderError {
              InvalidStateTransition(From: OrderStatus, To: OrderStatus)
            }

            contextual Submit(o: Order): Order
              rejects OrderError
              using [Moment]
            {
              match o.Status {
                Draft => {
                  return o with { Status: OrderStatus.Submitted }
                }
                _ => reject OrderError.InvalidStateTransition { From: o.Status, To: OrderStatus.Submitted }
              }

              verify "draft submits" {
                (Order { Id: 1, Status: OrderStatus.Draft }) == Order { Id: 1, Status: OrderStatus.Submitted }
                (Order { Id: 1, Status: OrderStatus.Paid }) rejects OrderError.InvalidStateTransition
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures, string.Join("; ",
            run.Diagnostics.Select(d => $"{d.Code}:{d.Message}")
                .Concat(run.Results.Where(r => r.State != VerificationState.Verified)
                    .Select(r => $"{r.EntryName}={r.State}"))));
        // Filter out module-VC rows (#201). This test was written for the
        // verify-row pipeline only; module VCs flow through the same
        // channel now, so the verify-row count is what we assert on.
        Assert.Equal(2, run.Results.Count(r => r.Claim == ModuleVcClaim.None));
    }

    [Fact]
    public void Verify_Row_Equality_Over_Nested_Entity_Uses_Identity()
    {
        // Ratification pin for #367 (Option A): `==` in a verify row applies
        // each field's DECLARED equality, so an entity nested in the expected
        // shape compares by identity — the expectation names a Buyer with the
        // same Id but a different Name than the actual, and the row verifies.
        WriteSource("entity-eq.trulic", """
            module Test.EntityEq

            entity Customer {
              Id: String
              Name: String
            }

            shape Order {
              Buyer: Customer
              Qty: Integer
            }

            pure Place(id: String): Order
            {
              return Order { Buyer: Customer { Id: id, Name: "Alice" }, Qty: 3 }

              verify "expectation follows the buyer's identity equality" {
                ("c-1") == Order { Buyer: Customer { Id: "c-1", Name: "Bob" }, Qty: 3 }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures, string.Join("; ",
            run.Diagnostics.Select(d => $"{d.Code}:{d.Message}")
                .Concat(run.Results.Where(r => r.State != VerificationState.Verified)
                    .Select(r => $"{r.EntryName}={r.State}"))));
        var row = Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.None);
        Assert.Equal(VerificationState.Verified, row.State);
    }

    [Fact]
    public void Verify_Row_Equality_Over_Nested_Entity_Fails_On_Differing_Identity()
    {
        // The false direction of the same pin: a buyer with a different Id is
        // a different entity, so the row must fail — identity equality still
        // distinguishes, it does not collapse everything to "equal".
        WriteSource("entity-eq-fail.trulic", """
            module Test.EntityEqFail

            entity Customer {
              Id: String
              Name: String
            }

            shape Order {
              Buyer: Customer
              Qty: Integer
            }

            pure Place(id: String): Order
            {
              return Order { Buyer: Customer { Id: id, Name: "Alice" }, Qty: 3 }

              verify "differing buyer identity fails the row" {
                ("c-1") == Order { Buyer: Customer { Id: "c-2", Name: "Alice" }, Qty: 3 }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        var row = Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.None);
        Assert.Equal(VerificationState.Failed, row.State);
    }

    [Fact]
    public void Result_SourceFile_Is_Populated_From_Originating_Trulic_Path()
    {
        // The VerifyRunner reads the file path itself, so it stamps the
        // originating .trulic path onto every VerifyEntry — failure
        // renderers, TRX descriptions, and JUnit `file` attrs carry a
        // navigable path.
        var path = Path.Combine(_tempDir, "navigable.trulic");
        File.WriteAllText(path, """
            module Test.SF

            pure One(): Integer
            {
              return 1

              verify "value" {
                () == 1
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Single(run.Results);
        Assert.Equal(path, run.Results[0].SourceFile);
        Assert.NotEqual(string.Empty, run.Results[0].SourceFile);
    }

    [Fact]
    public void Multiple_Files_Discover_All_Manifests()
    {
        WriteSource("a.trulic", """
            module Test.A

            pure One(): Integer
            {
              return 1

              verify "a" { () == 1 }
            }
            """);
        WriteSource("b.trulic", """
            module Test.B

            pure Two(): Integer
            {
              return 2

              verify "b" { () == 2 }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        Assert.Equal(2, run.Results.Count);
    }

    [Fact]
    public void Verify_Run_Uses_Collectible_AssemblyLoadContext_That_GC_Reclaims()
    {
        WriteSource("test.trulic", """
            module Test.ALC

            pure One(): Integer
            {
              return 1

              verify "one" {
                () == 1
              }
            }
            """);

        // Run the pipeline inside a NoInlining frame and return only a
        // WeakReference to the ALC. If the runner correctly loads into a
        // collectible ALC and calls Unload(), then after GC the ALC has no
        // strong roots and becomes reclaimable.
        var alcRef = RunAndGetLoadContextWeakRef(_tempDir);

        for (int i = 0; i < 10 && alcRef.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(alcRef.IsAlive,
            "VerifyRunner's AssemblyLoadContext should be collectible and " +
            "reclaimed by GC after Unload — otherwise repeated runs leak.");
    }

    [Fact]
    public async Task TheLoadContextObserver_SeesOnlyItsOwnFlow()
    {
        WriteSource("test.trulic", """
            module Test.ALCObserver

            pure One(): Integer
            {
              return 1

              verify "one" {
                () == 1
              }
            }
            """);

        var seen = 0;
        using (VerifyRunner.ObserveLoadContextsForTests(_ => Interlocked.Increment(ref seen)))
        {
            // A run in another flow, as a parallel test collection makes. It
            // runs on a pool thread: a thread of its own would run generated
            // code and then exit, which ADR-0043 forbids.
            Task other;
            using (ExecutionContext.SuppressFlow())
                other = Task.Run(() => VerifyRunner.Run(_tempDir));
            await other;
            Assert.Equal(0, seen);

            VerifyRunner.Run(_tempDir);
            Assert.Equal(1, seen);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunAndGetLoadContextWeakRef(string dir)
    {
        // Hook into VerifyRunner so we observe the ALC before Unload + GC
        // collapses it. Returning only a WeakReference is the standard
        // collectible-ALC test pattern from the BCL — strong references
        // would defeat the GC reclamation we're trying to prove.
        AssemblyLoadContext? captured = null;
        using (VerifyRunner.ObserveLoadContextsForTests(alc => captured = alc))
            VerifyRunner.Run(dir);

        Assert.NotNull(captured);
        Assert.True(captured!.IsCollectible,
            "Runner's ALC must be created with isCollectible: true");
        var weak = new WeakReference(captured);
        captured = null;
        return weak;
    }

    // -----------------------------------------------------------------------
    // #306: emit-namespace prefixes flow through the verification pipeline
    // -----------------------------------------------------------------------

    [Fact]
    public void ConfigNamespacePrefix_Verifies_EndToEnd_SingleModule()
    {
        // The domain code and the manifest must agree on the resolved emit
        // namespace (from trulic.json namespace_prefix, ADR-0014), or the
        // manifest's `using` fails to compile in-memory.
        WriteSource("test.trulic", """
            module Test.Ns

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);

        var config = new Trulic.Compiler.Config.TrulicProjectConfig(
            new System.Collections.Generic.Dictionary<string, string>(),
            new System.Collections.Generic.Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme.Domain");

        var run = VerifyRunner.Run(_tempDir, config: config);

        Assert.False(run.HasFailures);
        Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, run.Results[0].State);
    }

    [Fact]
    public void ConfigNamespacePrefix_Verifies_EndToEnd_AcrossModules()
    {
        // Cross-module call under a project-wide namespace_prefix: the
        // emitted using directives, qualified Functions references, and the
        // manifest namespace must all resolve consistently.
        WriteSource("shared.trulic", """
            module Lib.Shared

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer
            {
              if (value < min) { return min }
              return value

              verify "passes through in-range values" {
                (5, 0, 100) == 5
              }
            }
            """);
        WriteSource("app.trulic", """
            module App.Orders

            import Lib.Shared as Shared { Clamp }

            pure Normalize(raw: Integer): Integer
            {
              return Shared.Clamp(raw, 0, 100)

              verify "clamps below minimum" {
                (-5) == 0
              }
            }
            """);

        var config = new Trulic.Compiler.Config.TrulicProjectConfig(
            new System.Collections.Generic.Dictionary<string, string>(),
            new System.Collections.Generic.Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme.Apps");

        var run = VerifyRunner.Run(_tempDir, config: config);

        Assert.False(run.HasFailures, DescribeRun(run));
        // One entry per verify row: Lib.Shared.Clamp and App.Orders.Normalize.
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void Failing_Verify_Captures_Value_Trace_End_To_End()
    {
        // #344: a failing verify row is re-run with capture, attaching a
        // value-level trace with the parameter and `let` binding values.
        WriteSource("trace.trulic", """
            module Test.Trace

            pure Pay(amount: Integer, total: Integer): Integer
            {
              let shortfall = total - amount
              return amount

              verify "exact payment required" {
                (90, 100) == 100
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures, DescribeRun(run));
        var result = Assert.Single(run.Results);
        Assert.Equal(VerificationState.Failed, result.State);

        Assert.NotNull(result.Trace);
        var byName = result.Trace!.Bindings.ToDictionary(b => b.Name, b => b.RenderedValue);
        Assert.Equal("90", byName["amount"]);
        Assert.Equal("100", byName["total"]);
        Assert.Equal("10", byName["shortfall"]);
    }

    /// <summary>
    /// A captured binding of a declared variant renders as the row's actual
    /// does (§3.1.2, #825): one rendering per value in one trace.
    /// </summary>
    [Fact]
    public void Failing_Verify_Trace_RendersADeclaredVariantBinding_AsTheRowsActual()
    {
        WriteSource("trace.trulic", """
            module Test.TraceVariant

            union Status {
              Active
              Ready(Label: String)
            }

            pure Relabel(s: Status): Status
            {
              let next = s
              return next

              verify "a variant binding renders as the row does" {
                (Status.Ready("a")) == Status.Active
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var result = Assert.Single(run.Results);
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal("Ready(\"a\")", result.Actual);
        Assert.Equal(
            new[] { "values:", "  s = Ready(\"a\")", "  next = Ready(\"a\")" },
            ExecutionTraceRenderer.Render(result.Trace));
    }

    private static string DescribeRun(VerifyRun run) =>
        "Diagnostics:\n" + string.Join("\n", run.Diagnostics.Select(d => $"  {d}")) +
        "\nResults:\n" + string.Join("\n", run.Results.Select(r =>
            $"  {r.EntryName}: {r.State} {r.Message} (actual: {r.Actual}, expected: {r.Expected})"));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
