using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// End-to-end contract of <see cref="MutationRunner"/> over real baselines:
/// the differential pair (a weak verify surface leaves a variant
/// indistinguishable; one added row distinguishes it), oracle-closure
/// disqualification and the no-independent-oracle finding, the
/// analysis-rejection gate (never compiled, pinned through the stage-seam
/// counter), defect classification, the coverage pre-filter's exact
/// selection, and run determinism.
/// </summary>
public sealed class MutationRunnerTests : IDisposable
{
    private readonly string _tempDir;

    public MutationRunnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutrun-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>Write sources, run the full baseline pipeline, and assert the
    /// baseline gate accepts it (which subsumes analysis-clean: the gate
    /// refuses on any error diagnostic).</summary>
    private MutationBaseline Baseline(params string[] sources) => Baseline(null, sources);

    private MutationBaseline Baseline(Trulic.Compiler.Config.TrulicProjectConfig? config, params string[] sources)
    {
        var paths = new List<string>();
        foreach (var source in sources)
        {
            var path = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".trulic");
            File.WriteAllText(path, source);
            paths.Add(path);
        }
        var result = MutationBaseline.Run(paths, config);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    /// <summary>Production stage wrapped with an invocation counter, so a
    /// test can pin that a classified-without-compiling variant never reached
    /// emit/compile/execute.</summary>
    private sealed class CountingStage : IVariantExecutionStage
    {
        private readonly ExecutionStageAdapter _inner = new();
        private int _invocations;

        public int Invocations => Volatile.Read(ref _invocations);

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ParsedModule> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _invocations);
            return _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
        }
    }

    [Fact]
    public void ConcatenationAndGrouping_ObserveBothListsAndTheOrderInsideEachGroup()
    {
        using var runner = new MutationRunner();
        var result = runner.Run(Baseline("""
            module Test.Delivery
            pure Routes(a: List<String>, b: List<String>): Map<Integer, List<String>> {
              return a.concat(b).groupBy(code => code.Length)
              verify "keep order" {
                (a: ["zz", "a"], b: ["bb"]) == Map<Integer, List<String>> { 1: ["a"], 2: ["zz", "bb"] }
              }
            }
            """));
        var calls = result.Variants.Where(v => v.Variant.Op == MutationOp.IntrinsicCallReplacement).ToList();
        Assert.Equal(2, calls.Count);
        Assert.All(calls, variant => Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome));
    }

    [Theory]
    [InlineData("a.sort(x => x) == b.sort(y => y)", false)]
    [InlineData("a.sort(x => x) == b", true)]
    [InlineData("[0].all(k => a.sort(x => x) == b.sort(y => k))", true)]
    [InlineData("a.zip(b, (x, y) => x) != None", false)]
    [InlineData("a.zip(b, (x, y) => x) == Some([2, 1])", true)]
    public void ListParameterSwapsDependOnWhatTheComparisonReads(string comparison, bool directional)
    {
        using var runner = new MutationRunner();
        var result = runner.Run(Baseline($$"""
            module Test.Compare
            pure Same(a: List<Integer>, b: List<Integer>): Boolean {
              return {{comparison}}
              verify "pair" { (a: [2, 1], b: [1, 2]) == true }
            }
            """));
        var swaps = result.Variants.Where(v => v.Variant.Op == MutationOp.ParameterTransposition)
            .Select(v => v.Outcome).ToArray();
        Assert.Equal(directional ? [MutationVariantOutcome.DistinguishedByRowFailure] : Array.Empty<MutationVariantOutcome>(), swaps);
    }

    [Theory]
    [InlineData("Level", "Level.Customer, Level.Staff, Level.Staff", "Level.Staff, Level.Customer", 1)]
    [InlineData("Boolean", "true, false, false", "false, true", 1)]
    [InlineData("Boolean", "false, false", "false", 2)]
    public void SetEditsMustChangeMembership(string type, string items, string values, int edits)
    {
        using var runner = new MutationRunner();
        var result = runner.Run(Baseline($$"""
            module Test.Levels
            union Level { Staff, Customer }
            pure Levels(): List<{{type}}> {
              return Set<{{type}}> { {{items}} }.Values
              verify "distinct" { () == [{{values}}] }
            }
            """));
        Assert.Equal(Enumerable.Repeat(MutationVariantOutcome.DistinguishedByRowFailure, edits),
            result.Variants.Select(v => v.Outcome));
    }

    [Fact]
    public void ASetElementStillNeedsExamplesForBothOperators()
    {
        using var runner = new MutationRunner();
        var result = runner.Run(Baseline("""
            module Test.Checks
            pure Flags(a: Boolean, n: Integer): Set<Boolean> {
              return Set<Boolean> { a && n > 0 }
              verify "one" { (a: true, n: 5) == Set<Boolean> { true } }
            }
            """));
        Assert.Equal(new[]
        {
            (MutationOp.RelationalSwap, MutationVariantOutcome.Indistinguishable),
            (MutationOp.BooleanConnectiveSwap, MutationVariantOutcome.Indistinguishable),
        }, result.Variants.Select(v => (v.Variant.Op, v.Outcome)).OrderBy(v => v.Op));
    }

    [Fact]
    public void OnlyDirectionalSetOperationsNeedAParameterSwapExample()
    {
        using var runner = new MutationRunner();
        var result = runner.Run(Baseline("""
            module Test.Permissions
            pure Shared(a: Set<Integer>, b: Set<Integer>): Integer {
              return a.intersect(b).Length
              verify "overlap" { (a: Set<Integer> { 2 }, b: Set<Integer> { 1, 2 }) == 1 }
            }
            pure Combine(a: Set<Integer>, b: Set<Integer>): Set<Integer> {
              return a.union(b)
              verify "both" { (a: Set<Integer> { 1 }, b: Set<Integer> { 2 }) == Set<Integer> { 1, 2 } }
            }
            pure Remaining(a: Set<Integer>, b: Set<Integer>): Set<Integer> {
              return a.except(b)
              verify "first only" { (a: Set<Integer> { 1 }, b: Set<Integer> { 2 }) == Set<Integer> { 1 } }
            }
            """));
        var swap = Assert.Single(result.Variants.Where(v => v.Variant.Op == MutationOp.ParameterTransposition));
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, swap.Outcome);
    }

    [Fact]
    public void MissingInputsChangeKeysAndPairCountsEvenWhenOrderDoesNotMatter()
    {
        using var runner = new MutationRunner();
        var result = runner.Run(Baseline("""
            module Test.Inventory
            pure Codes(xs: List<String>): List<String> {
              return xs.groupBy(x => x).Keys
              verify "unique" { (["tea", "cup", "cup"]) == ["cup", "tea"] }
            }
            pure Pair(xs: List<Integer>): Option<List<Integer>> {
              return xs.zip(xs, (x, y) => y)
              verify "one per item" { ([2, 1]) == Some([2, 1]) }
            }
            pure Total(prices: Map<String, Integer>): Integer {
              return prices.Entries.sum(r => r.Value)
              verify "total" { (Map { "tea": 2, "cup": 1 }) == 3 }
            }
            pure Copy(xs: List<Integer>): List<Integer> {
              return xs.concat([])
              verify "same" { ([2, 1]) == [2, 1] }
            }
            """));
        var calls = result.Variants.Where(v => v.Variant.Op == MutationOp.IntrinsicCallReplacement).ToList();
        Assert.Equal(2, calls.Count);
        Assert.All(calls, variant => Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome));
    }

    [Fact]
    public void BranchSelection_Allocations_StayLocal_WhenUnrelatedFunctionsGrow()
    {
        var small = Allocated(0);
        var large = Allocated(16);
        Assert.True(large < 3 * small, $"Branch selection allocated {small} bytes alone and {large} bytes with unrelated functions.");

        long Allocated(int others)
        {
            var baseline = Baseline("""
                module Probe.Selection

                pure Pick(n: Integer): Integer {
                  if (n > 0) { return n + 1 }
                  return 0
                  verify "pick" {
                    (1) == 2
                    (0) == 0
                  }
                }
                """ + string.Concat(Enumerable.Range(0, others).Select(i =>
                    $"\npure Other{i}(n: Integer): Integer {{ return n\n verify \"one\" {{ (1) == 1 }}\n}}")));
            var module = Assert.Single(baseline.Modules);
            var variant = Assert.Single(MutationVariantGenerator.Generate(baseline.SourceOf(module)!),
                v => v.Op == MutationOp.ArithmeticSwap);
            var oracle = new MutationOracleIndex(baseline);
            var site = Assert.Single(baseline.BranchTables[variant.TargetFqn]);
            var expected = (site.BranchId, site.Outcomes[0].OutcomeId);
            Assert.Equal(expected, Assert.Single(oracle.RequiredSteps(variant)));
            var before = GC.GetAllocatedBytesForCurrentThread();
            var steps = oracle.RequiredSteps(variant);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(expected, Assert.Single(steps));
            return allocated;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnObservationDetectsAChangeToTheFunctionThatProducedItsState(bool fact)
    {
        var command = "Tick: _ => with { Count: Advance(Count) }";
        var source = $$"""
            module Shop
            union Notice { Tick }
            private pure Advance(n: Integer): Integer {
              if (n == 0) { return n + 1 }
              return n
            }
            shape Log {
              Count: Integer
              Tag: Integer
              transitions {
                init { Count: 0, Tag: 1 }
                {{(fact ? "Notice { " + command + " }" : command)}}
                verify "changed" {
                  {{(fact ? "[Notice.Tick]" : "Tick(Log { Count: 0, Tag: 1 })")}} is { Tag: 1 }
                  and Read() == 1
                }
              }
            }

            private pure Read(log: Log): Integer {
              return log.Count
            }
            """;
        using var runner = new MutationRunner();
        var variant = Assert.Single(runner.Run(Baseline(source)).Variants, v => v.Variant.Op == MutationOp.ArithmeticSwap);
        Assert.Equal((MutationVariantOutcome.DistinguishedByRowFailure, 2, 2, 0),
            (variant.Outcome, variant.OracleRowCount, variant.ExecutedRowCount, variant.DisqualifiedRowCount));
    }

    [Fact]
    public void OnlyStateChangesCarryAnEntangledInputToLaterSteps()
    {
        var baseline = Baseline("""
            module Shop

            private pure Read(order: Order, n: Integer): Integer {
              return n + 1
            }

            union Order {
              Draft
              Paid

              transitions {
                init Draft
                Pay(n: Integer): Draft => Paid
                verify "two orders" {
                  Pay(Order.Draft, 1) == Order.Paid
                  and Read(Read(Order.Draft, 0)) == 2
                  and Read(2) == 3
                  Pay(Order.Draft, Read(Order.Draft, 0)) == Order.Paid
                  and Read(4) == 5
                }
              }
            }
            """);
        using var runner = new MutationRunner();
        var variant = Assert.Single(runner.Run(baseline).Variants, v => v.Variant.Op == MutationOp.ArithmeticSwap);
        Assert.Equal((MutationVariantOutcome.DistinguishedByRowFailure, 1, 1, 2),
            (variant.Outcome, variant.OracleRowCount, variant.ExecutedRowCount, variant.DisqualifiedRowCount));
    }

    [Fact]
    public void PrivateHelper_IsMutatedAndKilledOnlyThroughCallerRows()
    {
        var baseline = Baseline("""
            module Probe.PrivateMutation
            private pure Bump(n: Integer): Integer { return n + 1 }
            pure Caller(n: Integer): Integer
            {
              return Bump(n)

              verify "caller" { (3) == 4 }
            }
            """);
        using var runner = new MutationRunner();
        var report = runner.Run(baseline);
        var variant = Assert.Single(report.Variants);
        Assert.Equal(("Probe.PrivateMutation.Bump", MutationOp.ArithmeticSwap,
            MutationVariantOutcome.DistinguishedByRowFailure, 1, 1, 0),
            (variant.Variant.TargetFqn, variant.Variant.Op, variant.Outcome,
                variant.OracleRowCount, variant.ExecutedRowCount, variant.DisqualifiedRowCount));
        Assert.Equal((1, 0), (report.DistinguishedCount, report.IndistinguishableCount));
    }

    [Fact]
    public void PositionalLabelledAndReorderedRows_GiveMutantsTheSameVerdicts()
    {
        var baseline = Baseline("""
            module Probe.RowLabelMutation

            pure Positional(a: Integer, b: Integer): Integer
            {
              return a < b ? 0 : 1

              verify "rows" {
                (1, 2) == 0
                (2, 1) == 1
                (1, 1) == 1
              }
            }

            pure Labelled(a: Integer, b: Integer): Integer
            {
              return a < b ? 0 : 1

              verify "rows" {
                (a: 1, b: 2) == 0
                (a: 2, b: 1) == 1
                (a: 1, b: 1) == 1
              }
            }

            pure Reordered(a: Integer, b: Integer): Integer
            {
              return a < b ? 0 : 1

              verify "rows" {
                (b: 2, a: 1) == 0
                (b: 1, a: 2) == 1
                (b: 1, a: 1) == 1
              }
            }
            """);
        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        var byTarget = report.Variants.GroupBy(variant => variant.Variant.TargetFqn)
            .ToDictionary(group => group.Key.Split('.')[^1], group => group
                .Select(variant => (variant.Variant.Op, variant.Outcome, variant.OracleRowCount,
                    variant.ExecutedRowCount, variant.DisqualifiedRowCount))
                .OrderBy(item => item.Op).ThenBy(item => item.Outcome).ToArray());
        Assert.Equal(byTarget["Positional"], byTarget["Labelled"]);
        Assert.Equal(byTarget["Positional"], byTarget["Reordered"]);
        Assert.Contains(byTarget["Positional"], item =>
            item.Outcome == MutationVariantOutcome.DistinguishedByRowFailure);
        var weak = Baseline("""
            module Probe.WeakRowLabelMutation

            pure Positional(a: Decimal, b: Decimal): Rational
            {
              return a rounded HalfUp to 2

              verify "rows" { (10.0, 2.0) == 10.00 }
            }

            pure Labelled(a: Decimal, b: Decimal): Rational
            {
              return a rounded HalfUp to 2

              verify "rows" { (a: 10.0, b: 2.0) == 10.00 }
            }

            pure Reordered(a: Decimal, b: Decimal): Rational
            {
              return a rounded HalfUp to 2

              verify "rows" { (b: 2.0, a: 10.0) == 10.00 }
            }
            """);
        using var weakRunner = new MutationRunner();
        var weakByTarget = weakRunner.Run(weak).Variants.GroupBy(variant => variant.Variant.TargetFqn)
            .ToDictionary(group => group.Key.Split('.')[^1], group => group
                .Select(variant => (variant.Variant.Op, variant.Outcome, variant.OracleRowCount,
                    variant.ExecutedRowCount, variant.DisqualifiedRowCount))
                .OrderBy(item => item.Op).ThenBy(item => item.Outcome).ToArray());
        Assert.Equal(weakByTarget["Positional"], weakByTarget["Labelled"]);
        Assert.Equal(weakByTarget["Positional"], weakByTarget["Reordered"]);
        Assert.Contains(weakByTarget["Positional"], item =>
            item.Outcome == MutationVariantOutcome.Indistinguishable);
    }

    // ---- (a) the differential pair -------------------------------------------

    private const string WeakGrade = """
        module Probe.MutationWeak

        pure Grade(n: Integer): Integer
        {
          return n < 10 ? 0 : 1

          verify "graded" {
            (5) == 0
            (20) == 1
          }
        }
        """;

    private const string StrongGrade = """
        module Probe.MutationWeak

        pure Grade(n: Integer): Integer
        {
          return n < 10 ? 0 : 1

          verify "graded" {
            (5) == 0
            (20) == 1
            (10) == 1
          }
        }
        """;

    [Fact]
    public void DifferentialPair_OneAddedRow_FlipsTheSameVariantFromIndistinguishableToDistinguished()
    {
        using var runner = new MutationRunner();

        var weak = runner.Run(Baseline(WeakGrade));
        var weakVariant = Assert.Single(weak.Variants);
        Assert.Equal(MutationOp.RelationalSwap, weakVariant.Variant.Op);
        Assert.Equal("<", weakVariant.Variant.Original);
        Assert.Equal("<=", weakVariant.Variant.Replacement);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, weakVariant.Outcome);
        Assert.True(weakVariant.SiteReached);
        Assert.Equal(2, weakVariant.ExecutedRowCount);
        Assert.True(weakVariant.CountsInDenominator);
        Assert.Equal(2, weak.EffectiveOracleSize);
        Assert.Equal(1, weak.IndistinguishableCount);
        Assert.Equal(0, weak.DistinguishedCount);

        var strong = runner.Run(Baseline(StrongGrade));
        var strongVariant = Assert.Single(strong.Variants);
        // The SAME edit — operator, spelling, site — now separated by the
        // boundary row: the feature's own verification-outcome-flip differential.
        Assert.Equal(weakVariant.Variant.Op, strongVariant.Variant.Op);
        Assert.Equal(weakVariant.Variant.Original, strongVariant.Variant.Original);
        Assert.Equal(weakVariant.Variant.Replacement, strongVariant.Variant.Replacement);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, strongVariant.Outcome);
        Assert.Equal(3, strongVariant.ExecutedRowCount);
        Assert.Equal(1, strong.DistinguishedCount);
        Assert.Equal(0, strong.IndistinguishableCount);
    }

    [Fact]
    public void CheckOperandDrop_RequiresTheRowThatOnlyTheRemovedBoundDecides()
    {
        const string weak = """
            module Probe.PercentageOperandDrop

            type Percentage: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidPercentage
              verify "range" {
                (-0.1) rejects InvalidPercentage
                (0.0) == 0.0
                (1.0) == 1.0
              }
            """;
        using var runner = new MutationRunner();

        var missing = Assert.Single(runner.Run(Baseline(weak)).Variants, variant =>
            variant.Variant.Op == MutationOp.CheckOperandDrop
            && variant.Variant.Replacement == "value >= 0.0");
        var covered = Assert.Single(runner.Run(Baseline(weak.Replace(
            "    (1.0) == 1.0", "    (1.0) == 1.0\n    (1.1) rejects InvalidPercentage", StringComparison.Ordinal))).Variants,
            variant => variant.Variant.Op == MutationOp.CheckOperandDrop
                && variant.Variant.Replacement == "value >= 0.0");

        Assert.Equal(MutationVariantOutcome.Indistinguishable, missing.Outcome);
        Assert.Equal("(1.1) rejects InvalidPercentage", missing.EquivalenceAssessment?.Row);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, covered.Outcome);
    }

    /// <summary>
    /// The four body edits of #1374, each over its issue's module: with the
    /// issue's second row the edit is distinguished. With the one row, a sign
    /// and a product survive; the negated condition sends the row to the other
    /// branch, so the one row already shows it; and the flip of a result no
    /// row takes is not measured, because the outcome obligation (TRULIC3005)
    /// owns an outcome with no row. The variant is named by its edit, so a
    /// different edit at the same site cannot stand in for it.
    /// </summary>
    [Theory]
    [InlineData( // #1371
        """
        module Probe.BareCondition

        pure Rate(loyal: Boolean): Integer
        {
          if (loyal) {
            return 10
          } else {
            return 0
          }

          verify "rate" {
            (true) == 10
          }
        }
        """,
        "    (true) == 10", "    (false) == 0", nameof(MutationOp.ConditionNegation), "if (!loyal)",
        nameof(MutationVariantOutcome.DistinguishedByRowFailure))]
    [InlineData( // #1039
        """
        module Probe.BooleanReturn

        pure Eligible(age: Integer): Boolean
        {
          if (age > 17) {
            return true
          }
          return false

          verify "eligible" {
            (20) == true
          }
        }
        """,
        "    (20) == true", "    (10) == false", nameof(MutationOp.VariantValueStep), "true", "")]
    [InlineData( // #1372
        """
        module Probe.Negation

        pure Refund(amount: Integer): Integer
        {
          return -amount

          verify "refund" {
            (0) == 0
          }
        }
        """,
        "    (0) == 0", "    (5) == -5", nameof(MutationOp.NegationRemoval), "amount",
        nameof(MutationVariantOutcome.Indistinguishable))]
    [InlineData( // #1373
        """
        module Probe.IntegerTimes

        pure Total(quantity: Integer, packs: Integer): Integer
        {
          return quantity * packs

          verify "total" {
            (2, 2) == 4
          }
        }
        """,
        "    (2, 2) == 4", "    (2, 3) == 6", nameof(MutationOp.ArithmeticSwap), "+",
        nameof(MutationVariantOutcome.Indistinguishable))]
    public void BodyEdit_TheIssuesSecondRowDistinguishesIt(
        string source, string row, string secondRow, string op, string replacement, string oneRowOutcome)
    {
        source = source.ReplaceLineEndings("\n");
        var strong = source.Replace(row, row + "\n" + secondRow, StringComparison.Ordinal);
        Assert.NotEqual(source, strong);
        using var runner = new MutationRunner();

        bool Edit(MutationVariantResult variant) =>
            variant.Variant.Op == Enum.Parse<MutationOp>(op) && variant.Variant.Replacement == replacement;
        var weak = runner.Run(Baseline(source)).Variants.Where(Edit).Select(variant => variant.Outcome.ToString());
        var covered = Assert.Single(runner.Run(Baseline(strong)).Variants, Edit);

        Assert.Equal(oneRowOutcome == "" ? [] : [oneRowOutcome], weak);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, covered.Outcome);
    }

    /// <summary>
    /// A negated condition survives when both branches give the same result
    /// for every row, and a row on the other branch tells it apart (#1371).
    /// </summary>
    [Fact]
    public void ConditionNegation_SurvivesRowsOnWhichBothBranchesAgree()
    {
        const string weak = """
            module Probe.AgreeingBranches

            pure Rate(loyal: Boolean, base: Integer): Integer
            {
              if (loyal) {
                return base
              } else {
                return 10
              }

              verify "rate" {
                (true, 10) == 10
              }
            }
            """;
        using var runner = new MutationRunner();

        var survivor = Assert.Single(runner.Run(Baseline(weak)).Variants,
            variant => variant.Variant.Op == MutationOp.ConditionNegation);
        var covered = Assert.Single(runner.Run(Baseline(weak.Replace(
                "    (true, 10) == 10", "    (true, 10) == 10\n    (false, 0) == 10", StringComparison.Ordinal))).Variants,
            variant => variant.Variant.Op == MutationOp.ConditionNegation);

        Assert.Equal(MutationVariantOutcome.Indistinguishable, survivor.Outcome);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, covered.Outcome);
    }

    [Fact]
    public void ADecisionOutsideTheImportGraphDoesNotKillASurvivor()
    {
        const string rule = """
            module Orders
            pure Fee(loyal: Boolean, price: Integer): Integer {
                if (loyal) { return price }
                return 2
                verify "loyal" { (true, 2) == 2 }
            }
            """;
        const string definition = """
            module Policy
            [#Rate]: "Charge?"
            """;
        using var runner = new MutationRunner();
        var plain = runner.Run(Baseline(rule)).Variants;
        var marked = runner.Run(Baseline(rule.Replace("return 2", "return 2 [#Policy.Rate]", StringComparison.Ordinal), definition)).Variants;
        Assert.Contains(plain, v => v.Outcome == MutationVariantOutcome.Indistinguishable);
        Assert.Equal(plain.Select(v => (v.Variant.Op, v.Outcome)), marked.Select(v => (v.Variant.Op, v.Outcome)));
    }

    [Fact]
    public void CheckOperandDrop_RequiresRowsForASoleConditionAndEachAlternative()
    {
        var baseline = Baseline("""
            module Probe.CheckOperandRows

            type Email: String
              check value.contains("@") rejects InvalidEmail
              verify "email" {
                ("a@b") == "a@b"
              }

            type Handle: String
              check value.contains("@") || value == "anonymous" rejects InvalidHandle
              verify "handle" {
                ("nobody") rejects InvalidHandle
              }
            """);
        using var runner = new MutationRunner();

        var drops = runner.Run(baseline).Variants
            .Where(variant => variant.Variant.Op == MutationOp.CheckOperandDrop).ToArray();

        Assert.Equal(3, drops.Length);
        Assert.All(drops, variant => Assert.Equal(MutationVariantOutcome.Indistinguishable, variant.Outcome));
        Assert.Contains(drops, variant => variant.Variant.TargetFqn == "Probe.CheckOperandRows.Email"
            && variant.Variant.Replacement == "true");
        Assert.Equal(
            ["value == \"anonymous\"", "value.contains(\"@\")"],
            drops.Where(variant => variant.Variant.TargetFqn == "Probe.CheckOperandRows.Handle")
                .Select(variant => variant.Variant.Replacement).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CollationElision_SwedishBoundaryRowDistinguishesTheOrdinalMutation()
    {
        const string weakSource = """
            module Probe.CollationMutation

            contextual Rank(values: List<String>): List<String>
              using [Collation]
            {
              return values.sort(value => value, Collation)

              verify "same order" { (["Åke", "Zed"], Collation: "sv-SE") == ["Zed", "Åke"] }
            }
            """;
        const string strongSource = """
            module Probe.CollationMutation

            contextual Rank(values: List<String>): List<String>
              using [Collation]
            {
              return values.sort(value => value, Collation)

              verify "same order" { (["Åke", "Zed"], Collation: "sv-SE") == ["Zed", "Åke"] }
              verify "different order" { (["Zed", "aron"], Collation: "sv-SE") == ["aron", "Zed"] }
            }
            """;
        using var runner = new MutationRunner();

        var weak = Assert.Single(runner.Run(Baseline(weakSource)).Variants);
        Assert.Equal(MutationOp.CollationCapabilityElision, weak.Variant.Op);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, weak.Outcome);
        Assert.Equal(1, weak.ExecutedRowCount);

        var strong = Assert.Single(runner.Run(Baseline(strongSource)).Variants);
        Assert.Equal(weak.Variant.Op, strong.Variant.Op);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, strong.Outcome);
        Assert.Equal(2, strong.ExecutedRowCount);
    }

    [Fact]
    public void SliceDifferential_PartialRangeRow_DistinguishesReceiverReplacement()
    {
        const string weakSource = """
            module Probe.MutationSlice

            pure Window(value: String, start: Integer, count: Integer): String
            {
              return value.slice(start, count)

              verify "window" {
                ("trulic", 0, 6) == "trulic"
              }
            }
            """;
        const string strongSource = """
            module Probe.MutationSlice

            pure Window(value: String, start: Integer, count: Integer): String
            {
              return value.slice(start, count)

              verify "window" {
                ("trulic", 0, 6) == "trulic"
                ("trulic", 1, 3) == "rul"
              }
            }
            """;
        using var runner = new MutationRunner();

        var weak = runner.Run(Baseline(weakSource));
        var weakVariant = Assert.Single(weak.Variants, v => v.Variant.Op == MutationOp.IntrinsicCallReplacement);
        Assert.Equal("value.slice(start, count)", weakVariant.Variant.Original);
        Assert.Equal("value", weakVariant.Variant.Replacement);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, weakVariant.Outcome);
        Assert.Equal(1, weakVariant.ExecutedRowCount);

        var strong = runner.Run(Baseline(strongSource));
        var strongVariant = Assert.Single(strong.Variants, v => v.Variant.Op == MutationOp.IntrinsicCallReplacement);
        Assert.Equal(weakVariant.Variant.Original, strongVariant.Variant.Original);
        Assert.Equal(weakVariant.Variant.Replacement, strongVariant.Variant.Replacement);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, strongVariant.Outcome);
        Assert.Equal(2, strongVariant.ExecutedRowCount);
    }

    [Fact]
    public void AliasReceiverReplacements_AllReachTheOracleWithoutVariantLoss()
    {
        const string source = """
            module Probe.AliasReceiverMutation

            type Text: String
            type WorkText: Text
            type Values: List<Integer>
            type WorkValues: Values
            type Index: Map<String, Integer>
            type WorkIndex: Index

            pure Window(value: WorkText): String
            {
              return value.slice(1, 1)

              verify "window" { ("abc") == "b" }
            }

            pure Unique(values: WorkValues): List<Integer>
            {
              return values.Distinct

              verify "unique" { ([1, 2, 1]) == [1, 2] }
            }

            pure Without(values: WorkIndex): Map<String, Integer>
            {
              return values.remove("a")

              verify "without" { (Map<String, Integer> { "a": 1 }) == Map<String, Integer> { } }
            }
            """;
        using var runner = new MutationRunner();

        var report = runner.Run(Baseline(source));

        Assert.Equal(3, report.EffectiveOracleSize);
        Assert.Equal(3, report.Variants.Count);
        Assert.Equal(3, report.DenominatorSize);
        Assert.Equal(3, report.DistinguishedCount);
        Assert.Equal(0, report.IndistinguishableCount);
        Assert.All(report.Variants, variant =>
        {
            Assert.Equal(MutationOp.IntrinsicCallReplacement, variant.Variant.Op);
            Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome);
            Assert.True(variant.SiteReached);
            Assert.Equal(1, variant.ExecutedRowCount);
            Assert.True(variant.CountsInDenominator);
        });
        Assert.Equal(
            ["value.Value.Value", "values.Value.Value", "values.Value.Value"],
            report.Variants.Select(variant => variant.Variant.Replacement).ToList());
    }

    /// <summary>
    /// <c>a.equalsIgnoringCase(b)</c> is replaced with <c>a == b</c> over both
    /// operands' <c>String</c> bases, for every pairing of a <c>String</c>, an
    /// alias and an alias of an alias. Each replacement analyzes clean and the
    /// row whose inputs differ in case kills it, so no operand kind drops the
    /// case check from the denominator (#792 review R10).
    /// </summary>
    [Fact]
    public void EqualsIgnoringCaseReplacement_IsKilledForEveryOperandKind()
    {
        var kinds = new[] { ("S", "String", ""), ("L", "Label", ".Value"), ("D", "Deep", ".Value.Value") };
        var functions = from receiver in kinds
                        from argument in kinds
                        select (Name: receiver.Item1 + argument.Item1, receiver, argument);
        var cells = functions.ToList();
        var source = "module Probe.EqualityOperandMutation\n\ntype Label: String\ntype Deep: Label\n"
            + string.Concat(cells.Select(cell => $$"""

                pure {{cell.Name}}(a: {{cell.receiver.Item2}}, b: {{cell.argument.Item2}}): Boolean
                {
                  return a.equalsIgnoringCase(b)

                  verify "case" { (a: "a", b: "A") == true }
                }

                """));
        using var runner = new MutationRunner();

        var report = runner.Run(Baseline(source));

        var replacements = report.Variants
            .Where(variant => variant.Variant.Op == MutationOp.IntrinsicCallReplacement)
            .ToList();
        Assert.Equal(9, replacements.Count);
        Assert.Equal(
            cells.Select(cell => $"a{cell.receiver.Item3} == b{cell.argument.Item3}").ToList(),
            replacements.Select(variant => variant.Variant.Replacement).ToList());
        Assert.All(replacements, variant =>
        {
            Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome);
            Assert.True(variant.CountsInDenominator);
        });
    }

    // ---- (b) oracle closure ---------------------------------------------------

    [Fact]
    public void OracleClosure_RowsReferencingTheMutatedShape_AreDisqualifiedAndCounted()
    {
        // Lamp's executable logic (its check, its rejection kind) is mutated
        // while two function rows reference Lamp — one in its input
        // construction, one on its expected side. Both are disqualified; the
        // shape's own transition row is the test, not entanglement, and stays.
        const string source = """
            module Probe.MutationClosure

            union LampState {
              On
              Off
            }

            error LampError {
              TooBright(Level: Integer)
              TooDim(Level: Integer)
            }

            shape Lamp {
              State: LampState
              Level: Integer
              check Level <= 100 rejects LampError.TooBright(Level)

              example Dim {
                State: LampState.Off
                Level: 10
              }

              transitions on State {
                init Off

                TurnOn {
                  Off => On
                }

                verify "turns on" {
                  TurnOn(Lamp.Dim) is { State: LampState.On }
                }
              }
            }

            pure Brightness(lamp: Lamp): Integer
            {
              return lamp.Level

              verify "brightness" {
                (Lamp { State: LampState.Off, Level: 10 }) == 10
              }
            }

            pure MakeLamp(): Lamp
            {
              return Lamp { Level: 10 }

              verify "made" {
                () == Lamp { Level: 10 }
              }
            }
            """;
        // MakeLamp builds a constant Lamp: a level it took unguarded would
        // owe the landing proof of Lamp's check (#751).
        using var runner = new MutationRunner();
        var report = runner.Run(Baseline(source));

        // Lamp's check variants: the check's relational swap and the
        // rejection-kind swap (TooBright → TooDim, identical payloads).
        // `Off => On` is a plain arrow (#744), whose target the mutation step
        // does not step.
        Assert.Equal(3, report.Variants.Count);
        Assert.DoesNotContain(report.Variants, v => v.Variant.Op == MutationOp.ArrowTargetSwap);
        var checkEdits = report.Variants.ToList();
        Assert.Equal(3, checkEdits.Count);
        Assert.All(checkEdits, v =>
        {
            Assert.Equal("Probe.MutationClosure.Lamp", v.Variant.TargetFqn);
            // Brightness' input construction and MakeLamp's expected side
            // both reference Lamp: disqualified and counted. The transition
            // row (subject == mutated declaration) remains the oracle.
            Assert.Equal(2, v.DisqualifiedRowCount);
            Assert.Equal(1, v.OracleRowCount);
            Assert.Equal(1, v.ExecutedRowCount);
            // Dim's level (10) sits on neither edited boundary, so the kept
            // row agrees — honest under-constraint evidence.
            Assert.Equal(MutationVariantOutcome.Indistinguishable, v.Outcome);
        });
    }

    [Fact]
    public void OracleClosure_RowWhoseExpectedSideCallsTheMutatedHelper_IsDisqualifiedAndCounted()
    {
        const string source = """
            module Probe.MutationHelperCall

            pure Bump(n: Integer): Integer
            {
              return n + 1

              verify "bumped" {
                (3) == 4
              }
            }

            pure Twice(n: Integer): Integer
            {
              return Bump(Bump(n))

              verify "twice" {
                (3) == Bump(4)
              }
            }
            """;
        using var runner = new MutationRunner();
        var report = runner.Run(Baseline(source));

        // The only mutable site is Bump's `+`. Twice's row is entangled (its
        // expected side calls Bump) and is disqualified; Bump's own row is
        // the test, not entanglement — it stays, judges, and fails.
        var variant = Assert.Single(report.Variants);
        Assert.Equal("Probe.MutationHelperCall.Bump", variant.Variant.TargetFqn);
        Assert.Equal(1, variant.DisqualifiedRowCount);
        Assert.Equal(1, variant.OracleRowCount);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome);
    }

    [Fact]
    public void OracleClosure_RowWhoseRejectsSideNamesTheMutatedHelper_IsDisqualifiedAndCounted()
    {
        // Entanglement is judged over EVERY expression a row carries — the
        // `rejects` payload included. The undefined-reference analyzer's
        // value-reference restriction (#636 withholds a row's rejects form
        // from `EmittedNonExecutableValueRoots`, because there a dotted name is
        // an error NAME) must not leak into `ExpressionRootEnumerator.RootsOf`:
        // for the oracle closure a rejects payload naming the mutated helper
        // is a mirroring judge like any other, and the row is disqualified.
        // Route's BODY calls Bump so its rows are candidate judges for Bump's
        // variant (subject reach walks executable logic only — verify blocks
        // are skipped by the Logic Hash surface); the rejects row's ONLY
        // row-expression reference to Bump is its rejects payload.
        const string source = """
            module Probe.MutationRejectsEntangled

            error RouteError {
              Bad(Code: Integer)
            }

            pure Bump(n: Integer): Integer
            {
              return n + 1

              verify "bumped" {
                (3) == 4
              }
            }

            pure Route(n: Integer): Integer
              rejects RouteError
              check n >= 0 rejects RouteError.Bad(n)
            {
              return Bump(n) - 1

              verify "route" {
                (0) == 0
                (-1) rejects RouteError.Bad(Bump(-2))
              }
            }
            """;
        var baseline = Baseline(source);
        Assert.Equal(0, baseline.RefusedVerifyRowCount);
        Assert.Equal(3, baseline.EffectiveOracleSize);
        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        // Bump's `+` variant: Bump's own row is the test and stays (and
        // fails: 3 - 1 != 4); Route's `(0) == 0` row carries no Bump
        // reference and stays; Route's rejects row names Bump ONLY inside
        // its rejects payload and is disqualified.
        var bumpVariant = Assert.Single(
            report.Variants,
            v => v.Variant.TargetFqn == "Probe.MutationRejectsEntangled.Bump");
        Assert.Equal(1, bumpVariant.DisqualifiedRowCount);
        Assert.Equal(2, bumpVariant.OracleRowCount);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, bumpVariant.Outcome);
    }

    [Fact]
    public void OracleClosure_EveryEntitledRowEntangled_ClassifiesNoIndependentOracle()
    {
        // Wallet has no rows of its own (no transitions), and the only row
        // reaching it constructs a Wallet in its input — the mirroring
        // tautology: mutate the check and the would-be judge is disqualified.
        const string source = """
            module Probe.MutationEntangled

            error WalletError {
              Negative(Amount: Integer)
              Excessive(Amount: Integer)
            }

            shape Wallet {
              Balance: Integer
              check Balance >= 0 rejects WalletError.Negative(Balance)
              check Balance <= 1000 rejects WalletError.Excessive(Balance)
            }

            pure Spend(w: Wallet, amount: Integer): Integer
            {
              return w.Balance - amount

              verify "spend" {
                (Wallet { Balance: 10 }, 3) == 7
              }
            }
            """;
        using var runner = new MutationRunner();
        var report = runner.Run(Baseline(source));

        var byOutcome = report.Variants
            .GroupBy(v => v.Outcome)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Wallet variants: two relational swaps + two rejection-kind swaps,
        // all with the one reaching row disqualified.
        var noOracle = byOutcome[MutationVariantOutcome.NoIndependentOracle];
        Assert.Equal(6, noOracle.Count);
        Assert.All(noOracle, v =>
        {
            Assert.Equal("Probe.MutationEntangled.Wallet", v.Variant.TargetFqn);
            Assert.Equal(1, v.DisqualifiedRowCount);
            Assert.Equal(0, v.OracleRowCount);
            Assert.Equal(0, v.ExecutedRowCount);
            Assert.False(v.CountsInDenominator);
        });

        // Spend's own arithmetic variant is judged by Spend's own row.
        var distinguished = Assert.Single(byOutcome[MutationVariantOutcome.DistinguishedByRowFailure]);
        Assert.Equal("Probe.MutationEntangled.Spend", distinguished.Variant.TargetFqn);
        Assert.Equal(7, report.Variants.Count);
    }

    // ---- (c) analysis rejection ----------------------------------------------

    private sealed class FixedVariantSource : IMutationVariantSource
    {
        private readonly IReadOnlyList<MutationVariant> _variants;

        public FixedVariantSource(params MutationVariant[] variants) => _variants = variants;

        public IReadOnlyList<MutationVariant> VariantsOf(
            ParsedModule module, IReadOnlyList<ParsedModule> allModules, SourceModule? source) => _variants;
    }

    [Fact]
    public void AnalysisRejectedVariant_IsDistinguishedByAnalysis_AndNeverCompiled()
    {
        var baseline = Baseline(WeakGrade);

        // A hand-built variant whose module the analyzer rejects (undefined
        // identifier). The type-aware generator declines such edits on legal
        // code, so the gate is pinned through the variant-source seam.
        var (broken, parseDiagnostics) = TrulicParser.TryParse("""
            module Probe.MutationWeak

            pure Grade(n: Integer): Integer
            {
              if (n < ghost) {
                return 0
              }
              return 1

              verify "graded" {
                (5) == 0
                (20) == 1
              }
            }
            """);
        Assert.NotNull(broken);
        Assert.DoesNotContain(parseDiagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

        var injected = new MutationVariant(
            broken!, "Probe.MutationWeak.Grade", MutationOp.RelationalSwap,
            new SourceLocation(9, 7), null, "10", "ghost", MutationSubjectKind.Function);
        var stage = new CountingStage();
        using var runner = new MutationRunner(stage, new FixedVariantSource(injected));

        var report = runner.Run(baseline);

        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, variant.Outcome);
        Assert.Equal(0, variant.ExecutedRowCount);
        Assert.False(variant.SiteReached);
        // Excluded from the distinguishing-power denominator, and the stage
        // seam proves the variant was never emitted, compiled, or executed.
        Assert.False(variant.CountsInDenominator);
        Assert.Equal(0, report.DenominatorSize);
        Assert.Equal(0, report.DistinguishedCount);
        Assert.Equal(0, stage.Invocations);
    }

    // A variant of WeakGrade's Grade whose match dispatches on comparisons
    // with no `_` arm: TRULIC2030, a warning a strict project raises to an
    // error. It computes what Grade computes for the rows, while 10 remains
    // uncovered so the warning stays observable.
    private const string GradeWithAnOpenMatch = """
        module Probe.MutationWeak

        pure Grade(n: Integer): Integer
        {
          return match n {
            < 10 => 0
            > 10 => 1
          }

          verify "graded" {
            (5) == 0
            (20) == 1
          }
        }
        """;

    private static Trulic.Compiler.Config.TrulicProjectConfig RaisingTRULIC2030() =>
        Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                ["TRULIC2030"] = Trulic.Compiler.Config.ConfigSeverityOverride.Error,
            },
        };

    private static MutationVariant OpenMatchVariant()
    {
        var (module, parseDiagnostics) = TrulicParser.TryParse(GradeWithAnOpenMatch);
        Assert.NotNull(module);
        Assert.Empty(parseDiagnostics);
        Assert.Equal(
            ["TRULIC2030 Warning 5:10"],
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module!]).Diagnostics
                .Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column}"));
        return new MutationVariant(
            module!, "Probe.MutationWeak.Grade", MutationOp.RelationalSwap,
            new SourceLocation(9, 7), null, "if", "match", MutationSubjectKind.Function);
    }

    [Fact]
    public void AVariantWithAWarningTheProjectRaisesToAnError_IsDistinguishedByAnalysis_AndNeverCompiled()
    {
        // Pass-8 N17: the build fails on a warning trulic.json raises to an
        // error, so the variant is one the build rejects. The gate asked
        // whether the diagnostics stop a run, which no raised warning does,
        // so the variant was compiled and run.
        var baseline = Baseline(RaisingTRULIC2030(), WeakGrade);
        var stage = new CountingStage();
        using var runner = new MutationRunner(stage, new FixedVariantSource(OpenMatchVariant()));

        var variant = Assert.Single(runner.Run(baseline).Variants);

        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, variant.Outcome);
        Assert.Equal(0, variant.ExecutedRowCount);
        Assert.Equal(0, stage.Invocations);
    }

    [Fact]
    public void AVariantWithAWarningTheProjectLeavesAWarning_GoesToTheStage()
    {
        // The twin: at its default severity the warning fails no build, so
        // the variant passes the analysis gate and goes to the stage.
        var baseline = Baseline(WeakGrade);
        var stage = new CountingStage();
        using var runner = new MutationRunner(stage, new FixedVariantSource(OpenMatchVariant()));

        var variant = Assert.Single(runner.Run(baseline).Variants);

        Assert.NotEqual(MutationVariantOutcome.DistinguishedByAnalysis, variant.Outcome);
        Assert.Equal(1, stage.Invocations);
    }

    // ---- (d) defect introduction ---------------------------------------------

    [Fact]
    public void FirstDefectDeterminesTheVerdictAndLaterFailuresStillNameBothRows()
    {
        // `-` → `+` at long.MaxValue overflows the checked runtime integer:
        // a defect the original never had, surfaced by the row as Unverified
        // with the exception — the ByDefect channel.
        const string source = """
            module Probe.MutationDefect

            pure Nudge(n: Integer): Integer
            {
              return n - 1

              verify "nudged" {
                (9223372036854775807) == 9223372036854775806
                (2) == 1
                (4) == 3
              }
            }
            """;
        using var runner = new MutationRunner();
        var baseline = Baseline(source);
        var report = runner.Run(baseline, new MutationRunOptions { IncludeProofTier = true, CheckEquivalence = true });

        var variant = Assert.Single(report.Variants);
        Assert.Equal(MutationOp.ArithmeticSwap, variant.Variant.Op);
        Assert.Equal(MutationVariantOutcome.DistinguishedByDefect, variant.Outcome);
        Assert.Equal(3, variant.ExecutedRowCount);
        Assert.Null(variant.EquivalenceAssessment);
        var expected = baseline.Results.Skip(1).Select(row => (row.TargetFunction, row.EntryName)).OrderBy(row => row.EntryName, StringComparer.Ordinal);
        Assert.Equal(2, variant.FailedRows.Count);
        Assert.Equal(expected, variant.FailedRows);
        Assert.True(variant.CountsInDenominator);
        Assert.Equal(1, report.DistinguishedCount);
    }

    [Fact]
    public void GeneratedVariantTheAnalyzerRejects_IsDistinguishedByAnalysis_AndNeverCompiled()
    {
        // The `>` → `>=` swap on the division guard breaks the TRULIC2053
        // division-safety guarantee: a REAL generated variant the type system
        // itself distinguishes, statically, before any compile. The `/` → `*`
        // swap in the then-arm stays a plain row failure — and only the (4.0)
        // row reaches the division. Deleting the guard returns 0.0 for every
        // input, which the (4.0) row also sees: two stage runs.
        const string source = """
            module Probe.MutationGuard

            pure Share(n: Decimal): Rational
            {
              if (n > 0.0) {
                return 100.0 / n
              }
              return 0.0

              verify "share" {
                (0.0) == 0.0
                (4.0) == 25.0
              }
            }
            """;
        var stage = new CountingStage();
        using var runner = new MutationRunner(stage);
        var report = runner.Run(Baseline(source));

        Assert.Equal(3, report.Variants.Count);
        var byOp = report.Variants.ToDictionary(v => v.Variant.Op);

        var relational = byOp[MutationOp.RelationalSwap];
        Assert.Equal(MutationVariantOutcome.DistinguishedByAnalysis, relational.Outcome);
        Assert.Equal(0, relational.ExecutedRowCount);
        Assert.False(relational.CountsInDenominator);

        var arithmetic = byOp[MutationOp.ArithmeticSwap];
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, arithmetic.Outcome);
        Assert.Equal(1, arithmetic.ExecutedRowCount);

        var deletion = byOp[MutationOp.GuardDeletion];
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, deletion.Outcome);

        // The relational variant was never compiled or executed.
        Assert.Equal(2, stage.Invocations);
        Assert.Equal(2, report.DenominatorSize);
        Assert.Equal(2, report.DistinguishedCount);
    }

    // ---- (i) coverage pre-filter ---------------------------------------------

    // One row, taking the then-arm only: the else arm is an outcome no row
    // takes.
    private const string UntakenElseSource = """
        module Probe.MutationCoverage

        pure Step(n: Integer): Integer
        {
          if (n > 0) {
            return n + 1
          } else {
            return n - 1
          }

          verify "step" {
            (1) == 2
          }
        }
        """;

    /// <summary>
    /// A variant inside an outcome TRULIC3005 names is not in the report
    /// (#302): no row reaches it, which TRULIC3005 already says, so a run
    /// would only add a survivor for the same reason. The rest of the
    /// declaration is mutated as before.
    /// </summary>
    [Fact]
    public void AVariantOnAnUntakenArm_IsNotInTheReport()
    {
        var baseline = Baseline(UntakenElseSource);
        var stage = new CountingStage();
        using var runner = new MutationRunner(stage);
        var report = runner.Run(baseline);

        var untaken = Assert.Single(baseline.UntakenOutcomes);
        Assert.Equal("Probe.MutationCoverage.Step", untaken.Key);
        Assert.Equal(
            [">", "+"],
            report.Variants.Select(v => v.Variant.Original));
        Assert.Equal(2, stage.Invocations);
    }

    [Theory]
    [InlineData("alias", false)]
    [InlineData("alias", true)]
    [InlineData("shape", false)]
    [InlineData("entity", false)]
    public void SkipFailedRows_PreservesTheOtherDeclarationNamespace(string kind, bool failedAlias)
    {
        var type = kind == "alias"
            ? "type Item: Integer check value > 0 rejects Fault.Bad\n verify \"alias\" { (1) == " + (failedAlias ? "2" : "1") + "\n (0) rejects Fault.Bad }\n"
            : kind + " Item { Id: Integer\n check Id > 0 rejects Fault.Bad }\n"
                + "pure Build(n: Integer): Integer rejects Fault {\n  let item = Item { Id: n }; return n\n\n  verify \"record\" { (1) == 1\n   (0) rejects Fault.Bad }\n}\n";
        var source = "module Probe.SkipOwner\nerror Fault { Bad }\n" + type
            + "pure Item(flag: Boolean): Integer { return 0;\n verify \"function\" { (false) == " + (failedAlias ? "0" : "1") + " } }\n";
        var path = Path.Combine(_tempDir, "skip.trulic");
        File.WriteAllText(path, source);
        var run = VerifyRunner.RunFiles([path]);
        var baseline = MutationBaseline.From(run, config: null, skipFailedDeclarations: true);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
        var skipped = failedAlias ? MutationSubjectKind.TypeAlias : MutationSubjectKind.Function;
        var expected = MutationVariantGenerator.Generate(baseline.Value.Modules.Single()).Where(variant => variant.SubjectKind != skipped || variant.TargetFqn != "Probe.SkipOwner.Item")
            .Select(variant => (variant.SubjectKind, variant.Location, variant.Original, variant.Replacement)).OrderBy(item => item.Location.Line).ThenBy(item => item.Location.Column).ThenBy(item => item.Replacement, StringComparer.Ordinal).ToArray();
        using var runner = new MutationRunner();
        var report = runner.Run(baseline.Value);
        Assert.Equal(expected, report.Variants.Select(result => (result.Variant.SubjectKind, result.Variant.Location, result.Variant.Original, result.Variant.Replacement))
            .OrderBy(item => item.Location.Line).ThenBy(item => item.Location.Column).ThenBy(item => item.Replacement, StringComparer.Ordinal));
        Assert.Equal(expected.Length, report.Variants.Count);
    }

    [Fact]
    public void AliasVariantOnAnUntakenArm_IsNotInTheReport()
    {
        var baseline = Baseline("module Probe.AliasMutationCoverage\ntype Step: Integer\n"
            + " check value > 0 ? value < 10 : value > -10 rejects Bad\n"
            + " verify \"positive\" { (1) == 1\n (10) rejects Bad }\n");
        var alias = baseline.Modules.Single().Declarations.OfType<Trulic.Compiler.Syntax.Views.TypeAliasDeclarationSyntax>().Single();
        var conditional = Assert.IsType<Trulic.Compiler.Syntax.Views.TernaryExpressionSyntax>(alias.Checks.Single().Condition);
        var generated = MutationVariantGenerator.Generate(baseline.Modules.Single());
        var omitted = generated.Where(variant => variant.Location.Column >= conditional.ElseBranch!.Location.Column && variant.Location.Column < conditional.ElseBranch.End.Column
            && variant.Location.Line == conditional.ElseBranch.Location.Line).ToArray();
        Assert.NotEmpty(omitted);
        var wanted = generated.Except(omitted).Select(variant => (variant.Location, variant.Original, variant.Replacement))
            .OrderBy(item => item.Location.Line).ThenBy(item => item.Location.Column).ThenBy(item => item.Original, StringComparer.Ordinal).ThenBy(item => item.Replacement, StringComparer.Ordinal).ToArray();
        using var runner = new MutationRunner();
        var report = runner.Run(baseline);
        Assert.Equal(wanted, report.Variants.Select(result => (result.Variant.Location, result.Variant.Original, result.Variant.Replacement))
            .OrderBy(item => item.Location.Line).ThenBy(item => item.Location.Column).ThenBy(item => item.Original, StringComparer.Ordinal).ThenBy(item => item.Replacement, StringComparer.Ordinal));
        Assert.Equal(wanted.Length, report.Variants.Count);
    }

    // Rows run code inside outcomes no row takes: a guard leaf runs whichever
    // side it takes, and the guard and pattern of an arm, and the pattern of
    // a table row, run whenever the match or table tries it.
    private const string RunButUntakenSource = """
        module Probe.MutationRunButUntaken

        pure Pick(n: Integer): Integer
        {
          return match n {
            _ when n >= 0 => 1
            _ => 0
          }

          verify "pick" {
            (0) == 1
          }
        }

        pure Big(n: Integer): Integer
        {
          return match n {
            _ when n > 10 => 2
            _ => 0
          }

          verify "big" {
            (0) == 0
          }
        }

        pure Band(n: Integer): Integer
        {
          return match (n, n) {
            (< 0, _) => 0
            (_, _) => 1
          }

          verify "band" {
            (5) == 1
          }
        }
        """;

    /// <summary>
    /// Only a variant in code that runs when the untaken outcome is taken is
    /// left out (review r4438976701, N5): the `&gt;=` of a guard whose false
    /// side no row takes, the `&gt;` of an arm no row takes, and the `&lt;` of a
    /// table row no row takes all run under the one row, so each is mutated
    /// and judged. The outcome's span named the first side of a leaf, and
    /// the whole arm or row with its pattern and guard.
    /// </summary>
    [Fact]
    public void AVariantThatARowRuns_InsideAnUntakenOutcomesDecision_IsMutated()
    {
        var baseline = Baseline(RunButUntakenSource);
        using var runner = new MutationRunner(new CountingStage());
        var report = runner.Run(baseline);

        Assert.Equal(
            ["Probe.MutationRunButUntaken.Band", "Probe.MutationRunButUntaken.Big", "Probe.MutationRunButUntaken.Pick"],
            baseline.UntakenOutcomes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(
            [
                "Pick 5:10 GuardDeletion _ when n >= 0 -> _",
                "Pick 6:12 RelationalSwap >= -> >",
                "Big 17:10 GuardDeletion _ when n > 10 -> _",
                "Big 18:12 RelationalSwap > -> >=",
                "Band 30:6 RelationalSwap < -> <=",
            ],
            report.Variants.Select(v => $"{v.Variant.TargetFqn.Split('.')[^1]} {v.Variant.Location.Line}:{v.Variant.Location.Column} {v.Variant.Op} {v.Variant.Original} -> {v.Variant.Replacement}"));
    }

    // `Step`'s one row takes the then side, which returns, so the code after
    // the `if` runs only on the false side no row takes. `Both`'s one row
    // finds `n > 0` false, so `n < 10` never runs.
    private const string FallThroughSource = """
        module Probe.MutationFallThrough

        pure Step(n: Integer): Integer
        {
          if (n > 0) {
            return n + 1
          }
          return n - 1

          verify "step" {
            (1) == 2
          }
        }

        pure Both(n: Integer): Integer
        {
          return match n {
            _ when n > 0 && n < 10 => 1
            _ => 0
          }

          verify "both" {
            (-1) == 0
          }
        }
        """;

    /// <summary>
    /// A variant in code that runs only when an untaken outcome is taken is
    /// left out, though no decision's span holds it (Copilot r4441051816,
    /// review N17): `n - 1` after an `if` whose then side returns needs the
    /// false side, and `n &lt; 10` after `n &gt; 0 &amp;&amp;` needs the leaf
    /// before it true. Both were mutated and survived beside the TRULIC3005
    /// that names the hole.
    /// </summary>
    [Fact]
    public void AVariantAfterAnExitOrAShortCircuit_NeedsTheOutcomeThatLeadsThere()
    {
        var baseline = Baseline(FallThroughSource);
        using var runner = new MutationRunner(new CountingStage());
        var report = runner.Run(baseline);

        Assert.Equal(
            [
                "Step 5:3 GuardDeletion if (n > 0) { … } -> (removed)",
                "Step 5:7 RelationalSwap > -> >=",
                "Step 6:12 ArithmeticSwap + -> -",
                "Both 17:10 GuardDeletion _ when n > 0 && n < 10 -> _",
                "Both 18:12 BooleanConnectiveSwap && -> ||",
                "Both 18:12 RelationalSwap > -> >=",
            ],
            report.Variants.Select(v => $"{v.Variant.TargetFqn.Split('.')[^1]} {v.Variant.Location.Line}:{v.Variant.Location.Column} {v.Variant.Op} {v.Variant.Original} -> {v.Variant.Replacement}"));
    }

    /// <summary>
    /// Whether the then side exits is the emitter's answer: an arm it drops
    /// after a Boolean pair never runs, so a non-exiting one does not free
    /// `n - 1` from needing the untaken false side.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("\n              _ => { let unused = 9; }")]
    public void AVariantAfterAnExitingMatch_NeedsTheFalseSide_WhateverADroppedArmDoes(string dropped)
    {
        var source = $$"""
            module Probe.MutationFallThroughMatch

            pure Step(n: Integer, b: Boolean): Integer
            {
              if (n > 0) {
                match b {
                  true => return n + 1
                  false => return 3{{dropped}}
                }
              }
              return n - 1

              verify "step" {
                (1, true) == 2
                (1, false) == 3
              }
            }
            """;
        var baseline = Baseline(source);
        using var runner = new MutationRunner(new CountingStage());
        var report = runner.Run(baseline);

        var line = Array.FindIndex(source.ReplaceLineEndings("\n").Split('\n'), l => l.Trim() == "return n - 1;") + 1;
        Assert.Contains(report.Variants, v => v.Variant.Original == "+");
        Assert.DoesNotContain(report.Variants, v => v.Variant.Location.Line == line);
    }

    [Fact]
    public void CoveragePreFilter_ClassifiesUnreachedSitesWithoutCompiling_AndSelectsCoveringRows()
    {
        // A proof covers the else arm without a concrete row that takes it.
        var stage = new CountingStage();
        using var runner = new MutationRunner(stage);
        var report = runner.Run(Baseline(UntakenElseSource.Replace("(1) == 2",
            "(1) == 2 } verify \"zero\" forall (n) where n == 0 { (n) == -1", StringComparison.Ordinal)));

        Assert.Equal(3, report.Variants.Count);
        var byOriginal = report.Variants.ToDictionary(v => v.Variant.Original, StringComparer.Ordinal);

        var condition = byOriginal[">"];
        Assert.Equal(MutationVariantOutcome.Indistinguishable, condition.Outcome);
        Assert.True(condition.SiteReached);
        Assert.Equal(1, condition.ExecutedRowCount);

        var thenArm = byOriginal["+"];
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, thenArm.Outcome);
        Assert.True(thenArm.SiteReached);
        Assert.Equal(1, thenArm.ExecutedRowCount);

        var elseArm = byOriginal["-"];
        Assert.Equal(MutationVariantOutcome.Indistinguishable, elseArm.Outcome);
        Assert.False(elseArm.SiteReached);
        Assert.Equal(0, elseArm.ExecutedRowCount);
        Assert.Equal(1, elseArm.OracleRowCount);

        // Exactly the two reached variants were compiled and executed.
        Assert.Equal(2, stage.Invocations);
    }

    [Fact]
    public void ADroppedArmGuard_IsJudgedByTheRowTheGuardSentElsewhere()
    {
        // Only (Pending, 3) tells the deletion apart, and the guard sent it to
        // the `_` arm, not the arm whose guard the edit drops.
        var baseline = Baseline(
            """
            module Probe.MutationArmGuard

            union Status {
              Pending
              Overdue
              Done
            }

            pure Age(status: Status, days: Integer): Status
            {
              return match status {
                Pending when days > 30 => Status.Overdue
                _ => status
              }

              verify "age" {
                (Status.Pending, 40) == Status.Overdue
                (Status.Pending, 3) == Status.Pending
                (Status.Done, 40) == Status.Done
              }
            }
            """);
        using var runner = new MutationRunner();

        var report = runner.Run(baseline);

        var deletion = Assert.Single(report.Variants, v => v.Variant.Op == MutationOp.GuardDeletion);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, deletion.Outcome);
        Assert.Equal(3, deletion.ExecutedRowCount);
    }

    // ---- (h) determinism ------------------------------------------------------

    [Fact]
    public void TwoRuns_ProduceIdenticalOrderingAndOutcomes()
    {
        var baseline = Baseline(
            """
            module Probe.MutationDetA

            pure Share(n: Decimal): Rational
            {
              if (n > 0.0) {
                return 100.0 / n
              }
              return 0.0

              verify "share" {
                (0.0) == 0.0
                (4.0) == 25.0
              }
            }
            """,
            """
            module Probe.MutationDetB

            pure Step(n: Integer): Integer
            {
              if (n > 0) {
                return n + 1
              } else {
                return n - 1
              }

              verify "step" {
                (1) == 2
              }
            }
            """);

        static List<string> Render(MutationRunReport report) => report.Variants
            .Select(v => string.Join("|",
                v.Variant.TargetFqn,
                v.Variant.Location.Line, v.Variant.Location.Column,
                v.Variant.Op, v.Variant.Original, v.Variant.Replacement,
                v.Outcome, v.OracleRowCount, v.DisqualifiedRowCount,
                v.ExecutedRowCount, v.SiteReached))
            .ToList();

        using var first = new MutationRunner();
        using var second = new MutationRunner();
        var a = Render(first.Run(baseline, new MutationRunOptions { MaxDegreeOfParallelism = 4 }));
        var b = Render(second.Run(baseline, new MutationRunOptions { MaxDegreeOfParallelism = 1 }));

        // Share: guard deletion, `>`, `/`. Step: `>`, `+`; its else arm is
        // untaken, so its `-` is not generated.
        Assert.Equal(5, a.Count);
        Assert.Equal(a, b);

        // Ordering is module order, then site location.
        var moduleOrder = a.Select(line => line.Split('|')[0]).ToList();
        Assert.Equal(moduleOrder.OrderBy(
            m => m == "Probe.MutationDetA.Share" ? 0 : 1).ToList(), moduleOrder);
    }
}
