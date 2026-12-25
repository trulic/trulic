using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// How <see cref="MutationRunner"/> runs variants: pure scopes on the Core-IR
/// evaluator (ADR-0049) with the results of compiled C#, a negative control
/// that shows the comparison can fail, the fallback of a scope the evaluator
/// refuses, the scopes variants run over, and the variant outcome cache (hits,
/// the edits that must miss, and each kind of corrupt entry).
/// </summary>
public sealed class MutationExecutionTests : IDisposable
{
    private readonly string _tempDir;

    public MutationExecutionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutbatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Grade = """
        module Probe.BatchGrade

        pure Grade(n: Integer): Integer
        {
          if (n < 10) {
            return 0
          }
          return 1

          verify "graded" {
            (5) == 0
            (20) == 1
          }
        }
        """;

    private const string Share = """
        module Probe.BatchShare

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

    private const string Step = """
        module Probe.BatchStep

        pure Step(n: Integer): Integer
        {
          if (n > 0) {
            return n + 1
          } else {
            return n - 1
          }

          verify "step" {
            (1) == 2
            (-1) == -2
          }
        }
        """;

    private MutationBaseline Baseline(params string[] sources)
    {
        var directory = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var paths = new List<string>();
        for (var i = 0; i < sources.Length; i++)
        {
            var path = Path.Combine(directory, $"m{i}.trulic");
            File.WriteAllText(path, sources[i]);
            paths.Add(path);
        }
        var result = MutationBaseline.Run(paths);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    private static List<string> Render(MutationRunReport report) => report.Variants
        .Select(v => string.Join("|",
            v.Variant.TargetFqn, v.Variant.Location.Line, v.Variant.Location.Column,
            v.Variant.Op, v.Variant.Original, v.Variant.Replacement,
            v.Outcome, v.OracleRowCount, v.DisqualifiedRowCount, v.ExecutedRowCount, v.SiteReached))
        .ToList();

    private static MutationRunOptions Options(string? cacheRoot = null) => new()
    {
        CheckEquivalence = false,
        CacheRoot = cacheRoot,
    };

    /// <summary>The production stage, per-variant only: it does not offer a batch.</summary>
    private sealed class PerVariantStage : IVariantExecutionStage
    {
        private readonly ExecutionStageAdapter _inner = new();

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ParsedModule> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken) =>
            _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
    }

    /// <summary>The production compiled-C# stage with a counter. It is not the production stage itself, so the runner
    /// runs every variant on it, never on the evaluator.</summary>
    private sealed class CountingStage : IVariantExecutionStage
    {
        private readonly ExecutionStageAdapter _inner = new();
        private readonly System.Collections.Concurrent.ConcurrentBag<string> _moduleSets = [];
        private int _runs;

        /// <summary>The module names of each run, joined.</summary>
        public IReadOnlyList<string> ModuleSets => _moduleSets.Order(StringComparer.Ordinal).ToList();

        public int Executions => Volatile.Read(ref _runs);

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ParsedModule> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runs);
            _moduleSets.Add("run " + string.Join(",", modules.Select(m => m.Name)));
            return _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
        }
    }

    /// <summary>The production stage, per-variant only, keeping every row a
    /// variant run gave.</summary>
    private sealed class RowKeepingStage : IVariantExecutionStage
    {
        private readonly ExecutionStageAdapter _inner = new();

        public System.Collections.Concurrent.ConcurrentBag<VerificationResult> Rows { get; } = new();

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ParsedModule> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            var fragment = _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);
            foreach (var row in fragment.Results) Rows.Add(row);
            return fragment;
        }
    }

    /// <summary>A control: the production stage, given the baseline's modules in place of each variant's, so every
    /// variant runs unchanged.</summary>
    private sealed class BaselineStage(MutationBaseline baseline) : IVariantExecutionStage
    {
        private readonly ExecutionStageAdapter _inner = new();

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ParsedModule> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            var unchanged = modules.Select(m => baseline.Modules.Single(b => b.Name == m.Name)).ToList();
            return _inner.Run(unchanged, modulePaths, config, references, entryFilter, cancellationToken);
        }
    }

    [Fact]
    public void AVariantRun_RecordsNoCalls()
    {
        // Review N10: a variant's rows are scored, and nothing reads their call
        // records, so a variant run records none. The baseline's rows of the
        // same function do.
        var baseline = Baseline(Grade);
        Assert.All(baseline.Results, row => Assert.NotNull(row.Calls));

        var perVariant = new RowKeepingStage();
        using (var runner = new MutationRunner(perVariant))
            runner.Run(baseline, Options());

        Assert.NotEmpty(perVariant.Rows);
        Assert.All(perVariant.Rows, row => Assert.Null(row.Calls));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnImportedExampleRunsItsChecksOnTheSameRowInBothEngines(bool callerFirst)
    {
        const string item = """
            module Test.Item

            error E { Invalid }
            type Money: Integer
              check value >= 0 rejects E.Invalid
              verify "nonnegative" {
                (-1) rejects E.Invalid
                (0) == 0
              }
            type Rate: Integer
              check value > 0 rejects E.Invalid
              verify "positive" {
                (0) rejects E.Invalid
                (1) == 1
              }
            shape Order {
              Total: Money
              example Draft { Total: 20 }
            }
            pure AmountDue(order: Order, discount: Rate): Integer {
              return order.Total - discount
              verify "local" { (Order.Draft, 2) == 18 }
            }
            """;
        static string Importer(string name) => $$"""
            module Test.{{name}}
            import Test.Item { Order, Rate, AmountDue }
            pure Due(order: Order, discount: Rate): Integer {
              return AmountDue(order, discount)
              verify "due" { (Order.Draft, 2) == 18 }
            }
            """;
        var consumer = Importer("Consumer");
        var sibling = Importer("Sibling");
        var baseline = callerFirst ? Baseline(consumer, sibling, item) : Baseline(item, sibling, consumer);
        var comparison = CoreEvaluatorParity.Compare(baseline.Modules, baseline.ModulePaths, config: null);
        Assert.True(comparison.Ran && comparison.Mismatches.Count == 0, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Equal(7, comparison.Compared);
        for (var index = 0; index < baseline.Modules.Count; index++)
        {
            var scope = MutationScope.Of(baseline, index);
            var trust = MutationEvaluatorStage.CheckScope(baseline, scope, config: null, default);
            Assert.True(trust.Trusted, string.Join(Environment.NewLine, trust.Differences));
            Assert.Empty(trust.Refusals);
            Assert.Equal(baseline.Modules[index].Name == "Test.Item" ? 7 : 6, trust.Rows.Count);
        }
    }

    [Fact]
    public void TheEvaluator_GivesTheCompiledResults_AndAControlThatRunsTheBaselineDoesNot()
    {
        var baseline = Baseline(Grade, Share, Step);

        using var compiled = new MutationRunner();
        var expected = Render(compiled.Run(baseline, Options() with { UseEvaluator = false }));

        using var evaluated = new MutationRunner();
        var report = evaluated.Run(baseline, Options());
        var actual = Render(report);

        using var control = new MutationRunner(new BaselineStage(baseline));
        var controlled = Render(control.Run(baseline, Options()));

        Assert.True(expected.Count >= 6, string.Join("\n", expected));
        Assert.Equal(expected, actual);
        Assert.Equal(report.Variants.Count(v => v.ExecutedRowCount > 0), report.Evaluator.Variants);
        Assert.Empty(report.Evaluator.Fallbacks);
        Assert.Empty(report.Evaluator.Disagreements);
        Assert.Empty(report.Evaluator.Refusals);
        // Unchanged, every variant passes its rows, so no row tells one apart.
        Assert.NotEqual(expected, controlled);
        Assert.DoesNotContain(controlled, line => line.Contains("|DistinguishedByRowFailure|", StringComparison.Ordinal));
        Assert.Contains(expected, line => line.Contains("|DistinguishedByRowFailure|", StringComparison.Ordinal));
    }

    /// <summary>Each engine assesses every variant, and both give one outcome: of a rule whose rows read an example of
    /// another module, of a function that loses its only event, and of an arm that binds
    /// <c>when</c>.</summary>
    [Theory]
    [InlineData("example", """
        module Probe.Items

        shape Item { Total: Integer
          example Ex { Total: 4 } }
        """, """
        module Probe.Uses
        import Probe.Items { Item }

        pure Doubled(i: Item): Integer
        {
          return i.Total > 3 ? i.Total * 2 : 0

          verify "doubles" { (Item.Ex) == 8 }
        }
        """)]
    [InlineData("event", """
        module Probe.Items

        union Event { Logged(Value: Integer) }
        """, """
        module Probe.Uses
        import Probe.Items { Event }

        contextual Log(n: Integer): Integer
          using [Moment]
        {
          emit Event.Logged { Value: n }
          return n

          verify "log" { (1, Moment: "2026-01-20T12:00:00Z") == 1 }
        }

        contextual Relay(n: Integer): Integer
          using [Moment]
        {
          return Log(n)

          verify "relay" { (1, Moment: "2026-01-20T12:00:00Z") == 1 }
        }
        """)]
    [InlineData("binder", """
        module Probe.Items

        union Choice { Card(Amount: Integer), Ready }
        """, """
        module Probe.Uses
        import Probe.Items { Choice }

        pure Fee(c: Choice): Integer
        {
          return match c {
            Choice.Card when(amount) when amount > 0 => when.Amount
            _ => 7
          }

          verify "fee" {
            (Choice.Card(5)) == 5
            (Choice.Card(0)) == 7
          }
        }
        """)]
    public void EveryVariant_HasOneOutcomeInBothEngines(string name, string library, string user)
    {
        var baseline = Baseline(library, user);

        using var compiled = new MutationRunner();
        var compiledReport = compiled.Run(baseline, Options() with { UseEvaluator = false });
        using var evaluated = new MutationRunner();
        var evaluatedReport = evaluated.Run(baseline, Options());

        Assert.Equal(Render(compiledReport), Render(evaluatedReport));
        Assert.True(compiledReport.Variants.Count > 0, name);
        Assert.All(compiledReport.Variants, v => Assert.NotEqual(MutationVariantOutcome.Unassessed, v.Outcome));
    }

    // The parser runs the check of the first field before it reads the second.
    [Fact]
    public void ACheckOfTheFirstField_CompilesInARunThatKeepsEveryCheckParameter()
    {
        var baseline = Baseline("""
            module Probe.EvalWindow

            error WindowError { Reversed, Late }

            shape Window {
              From: Integer
              To: Integer
              check From >= 0 rejects WindowError.Reversed
              check To <= 90 rejects WindowError.Late
            }

            pure Make(from: Integer, to: Integer): Window
              rejects WindowError
            {
              return Window { From: from, To: to }

              verify "all" {
                (1, 2) == Window { From: 1, To: 2 }
                (-3, 2) rejects WindowError.Reversed
                (3, 200) rejects WindowError.Late
              }
            }
            """);

        using var compiled = new MutationRunner();
        var expected = Render(compiled.Run(baseline, Options() with { UseEvaluator = false }));
        using var evaluated = new MutationRunner();

        Assert.Equal(Render(evaluated.Run(baseline, Options())), expected);
        Assert.Contains(expected, line => line.Contains("|DistinguishedByRowFailure|", StringComparison.Ordinal));
    }

    [Fact]
    public void ARowTheEvaluatorRefuses_SendsItsVariantsToCompiledCSharp_AndTheRunSaysWhy()
    {
        // The evaluator holds no case of a generic union, so it refuses the scope's rows, and their variants run as
        // compiled C#.
        const string lower = """
            module Probe.EvalLower

            union Box<T> { Full(Item: T), Empty }

            pure Size(n: Integer): Integer
            {
              let box: Box<Integer> = Box.Full(n)
              if (n == 3 && box != Box.Empty) {
                return 3
              }
              return 2

              verify "size" {
                (2) == 2
                (3) == 3
              }
            }
            """;
        var baseline = Baseline(lower, Grade);

        using var compiled = new MutationRunner();
        var expected = Render(compiled.Run(baseline, Options() with { UseEvaluator = false }));
        using var evaluated = new MutationRunner();
        var report = evaluated.Run(baseline, Options());

        Assert.Equal(expected, Render(report));
        Assert.Contains(report.Evaluator.Refusals, line => line.Contains("Probe.EvalLower.Size", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Evaluator.Refusals, line => line.Contains("Probe.BatchGrade", StringComparison.Ordinal));
        Assert.Empty(report.Evaluator.Disagreements);
        Assert.Equal(
            report.Variants.Count(v => v.ExecutedRowCount > 0 && v.Variant.TargetFqn.StartsWith("Probe.BatchGrade.", StringComparison.Ordinal)),
            report.Evaluator.Variants);
    }

    [Fact]
    public void AVariantThatReachesWhatTheEvaluatorRefuses_FallsBackToCompiledCSharp_AndTheRunSaysWhich()
    {
        // The baseline rows of Late never reach the generic union, so the scope's rows run on the evaluator. The variant that
        // deletes the guard reaches it, the evaluator refuses that variant's run, and the variant runs as compiled C#.
        const string late = """
            module Probe.EvalFallback

            union Box<T> { Full(Item: T), Empty }

            pure Held(n: Integer): Integer
            {
              let box: Box<Integer> = Box.Full(n)
              return box == Box.Empty ? 0 : n

              verify "held" {
                (3) == 3
              }
            }

            pure Late(n: Integer): Integer
            {
              if (n < 9) {
                return 1
              }
              return Held(3)

              verify "late" {
                (1) == 1
                (5) == 1
              }
            }
            """;
        var baseline = Baseline(late);

        using var compiled = new MutationRunner();
        var expected = Render(compiled.Run(baseline, Options() with { UseEvaluator = false }));
        using var evaluated = new MutationRunner();
        var report = evaluated.Run(baseline, Options());

        Assert.Equal(expected, Render(report));
        Assert.True(
            report.Evaluator.Fallbacks.Any(line => line.StartsWith("Probe.EvalFallback.Late ", StringComparison.Ordinal)),
            string.Join("\n", [.. expected, "refusals:", .. report.Evaluator.Refusals, "fallbacks:", .. report.Evaluator.Fallbacks, $"variants: {report.Evaluator.Variants}"]));
        Assert.Empty(report.Evaluator.Disagreements);
        Assert.True(report.Evaluator.Variants > 0, "no variant of Late ran on the evaluator");
    }

    [Fact]
    public void ABaselineRowTheEvaluatorDisagreesWith_KeepsTheWholeScopeOnCompiledCSharp_AndTheRunSaysWhich()
    {
        // A baseline whose recorded rows of Grade carry a message the evaluator does not give: the scope's evidence
        // differs, so none of its variants run on the evaluator. Step's scope still does.
        var paths = new List<string>();
        var directory = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        foreach (var (name, source) in new[] { ("grade.trulic", Grade), ("step.trulic", Step) })
        {
            File.WriteAllText(Path.Combine(directory, name), source);
            paths.Add(Path.Combine(directory, name));
        }
        var run = VerifyRunner.RunFiles(paths, cacheRoot: null, config: null, configDirectory: null, CancellationToken.None);
        var tampered = run with
        {
            Results = run.Results
                .Select(r => r.TargetFunction?.StartsWith("Probe.BatchGrade.", StringComparison.Ordinal) == true ? r with { Message = "tampered" } : r)
                .ToList(),
        };
        var created = MutationBaseline.From(tampered, config: null);
        Assert.True(created.IsOk, created.IsError ? created.Error.ToString() : "");
        var baseline = created.Value;

        using var compiled = new MutationRunner();
        var expected = Render(compiled.Run(baseline, Options() with { UseEvaluator = false }));
        using var evaluated = new MutationRunner();
        var report = evaluated.Run(baseline, Options());

        Assert.Equal(expected, Render(report));
        Assert.Contains(report.Evaluator.Disagreements, line => line.Contains("Probe.BatchGrade.Grade", StringComparison.Ordinal) && line.Contains("Message:", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Evaluator.Disagreements, line => line.Contains("Probe.BatchStep", StringComparison.Ordinal));
        Assert.Equal(
            report.Variants.Count(v => v.ExecutedRowCount > 0 && v.Variant.TargetFqn.StartsWith("Probe.BatchStep.", StringComparison.Ordinal)),
            report.Evaluator.Variants);
    }

    private const string Lib = """
        module Probe.ScopeLib

        pure Limit(n: Integer): Integer
        {
          if (n > 10) {
            return 10
          }
          return n

          verify "limit" {
            (5) == 5
            (20) == 10
          }
        }
        """;

    private const string App = """
        module Probe.ScopeApp

        import Probe.ScopeLib

        pure Fee(n: Integer): Integer
        {
          return Limit(n) + 1

          verify "fee" {
            (5) == 6
            (20) == 11
          }
        }
        """;

    [Fact]
    public void AVariant_IsAnalyzedAndRunOverTheModulesThatImportItsModule_AndTheirImports()
    {
        var baseline = Baseline(Lib, App, Grade);
        var stage = new CountingStage();
        using var compiled = new MutationRunner(stage);
        var expected = Render(compiled.Run(baseline, Options()));

        using var evaluated = new MutationRunner();
        var actual = Render(evaluated.Run(baseline, Options()));

        Assert.Equal(expected, actual);
        // Pinned on its own, not only against the compiled run, which uses the
        // same scope: each Limit variant meets its two "limit" rows and App's two
        // "fee" rows, since Fee calls Limit.
        Assert.Equal(
            [
                "Probe.ScopeLib.Limit|5|3|GuardDeletion|if (n > 10) { … }|(removed)|DistinguishedByRowFailure|4|0|4|True",
                "Probe.ScopeLib.Limit|5|7|RelationalSwap|>|>=|Indistinguishable|4|0|4|True",
                "Probe.ScopeApp.Fee|7|10|ArithmeticSwap|+|-|DistinguishedByRowFailure|2|0|2|True",
                "Probe.BatchGrade.Grade|5|3|GuardDeletion|if (n < 10) { … }|(removed)|DistinguishedByRowFailure|2|0|2|True",
                "Probe.BatchGrade.Grade|5|7|RelationalSwap|<|<=|Indistinguishable|2|0|2|True",
            ],
            actual);
        // Lib's variants share App's scope, which holds both; Grade imports neither.
        Assert.Equal(
            [
                "run Probe.BatchGrade", "run Probe.BatchGrade",
                "run Probe.ScopeLib,Probe.ScopeApp", "run Probe.ScopeLib,Probe.ScopeApp", "run Probe.ScopeLib,Probe.ScopeApp",
            ],
            stage.ModuleSets);
    }

    [Fact]
    public void AScopeOf_TakesTheImportersOfTheModule_AndEverythingTheyImport()
    {
        static ParsedModule M(string name, params string[] imports) =>
            TrulicParser.Parse($"module {name}\n{string.Concat(imports.Select(i => $"import {i}\n"))}");
        // A <- B <- C -> F, A <- D, E alone.
        List<ParsedModule> modules = [M("A"), M("B", "A"), M("C", "B", "F"), M("D", "A"), M("E"), M("F")];

        Assert.Equal([0, 1, 2, 5], MutationScope.IndicesOf(modules, 1));
        Assert.Equal([0, 1, 2, 3, 5], MutationScope.IndicesOf(modules, 0));
        Assert.Equal([4], MutationScope.IndicesOf(modules, 4));
        Assert.Equal([0, 1, 2, 5], MutationScope.IndicesOf(modules, 5));
    }

    [Fact]
    public void AScopeOf_TakesTheModuleOfAnExternThatGivesAnErrorOfTheScopeUnexpected()
    {
        // App imports Lib. Ext imports Lib too, and its Result<Integer, Oops> gives
        // Lib's Oops its Unexpected case, so analysis of App needs Ext although App
        // does not import it. Other declares its own Oops, which no extern reaches.
        List<ParsedModule> modules =
        [
            Parse("""
                module Probe.CoupledApp

                import Probe.CoupledLib
                """),
            Parse("""
                module Probe.CoupledLib

                error Oops {
                  Bad
                }
                """),
            Parse("""
                extern module Probe.CoupledExt

                import Probe.CoupledLib

                public extern Get(n: Integer): Result<Integer, Oops>
                  because "a test double"
                """),
            Parse("""
                module Probe.CoupledOther

                error Oops {
                  Bad
                }
                """),
        ];

        Assert.Equal([0, 1, 2], MutationScope.IndicesOf(modules, 0));
        Assert.Equal([3], MutationScope.IndicesOf(modules, 3));
    }

    [Fact]
    public void AScopeWithHostCode_RunsOverTheWholeSystem()
    {
        // Host C# can name any emitted module, so the run set cannot follow imports alone.
        List<ParsedModule> modules =
        [
            Parse("""
                extern module Probe.HostWide impl "HostWide.impl.cs"

                public extern Offset(n: Integer): Integer
                  because "a test double"
                """),
            Parse("""
                module Probe.HostWideUser

                import Probe.HostWide

                pure Shift(n: Integer): Integer {
                  return n
                }
                """),
            Parse("""
                module Probe.HostWideOther

                pure Same(n: Integer): Integer {
                  return n
                }
                """),
        ];

        Assert.Equal([0, 1], MutationScope.IndicesOf(modules, 1));
        Assert.Equal([0, 1, 2], MutationScope.RunIndicesOf(modules, MutationScope.IndicesOf(modules, 1)));
        Assert.Equal([2], MutationScope.RunIndicesOf(modules, MutationScope.IndicesOf(modules, 2)));
    }

    [Fact]
    public void ARowOutsideTheScope_DoesNotJudgeTheVariant_ThoughItsSubjectCallsAFunctionOfTheSameName()
    {
        // Twin does not import Lib; its Cap calls its own Limit.
        const string twin = """
            module Probe.ScopeTwin

            pure Limit(n: Integer): Integer
            {
              return n

              verify "same" {
                (3) == 3
              }
            }

            pure Cap(n: Integer): Integer
            {
              return Limit(n)

              verify "cap" {
                (5) == 5
                (20) == 20
              }
            }
            """;
        var baseline = Baseline(Lib, twin);
        using var runner = new MutationRunner(new CountingStage());

        var lib = runner.Run(baseline, Options()).Variants
            .Where(v => v.Variant.TargetFqn == "Probe.ScopeLib.Limit")
            .ToList();

        Assert.NotEmpty(lib);
        // Lib's own two rows are the only judges; Twin's rows counted among Lib's oracle rows before (#1014).
        Assert.All(lib, v => Assert.Equal(2, v.OracleRowCount + v.DisqualifiedRowCount));
    }

    [Fact]
    public void AScopeOf_TakesHostCodeThatNamesTheModule_AsAnImporter()
    {
        // Caller's C# calls ScopeLib with no Trulic import; Client reaches ScopeLib through Caller.
        var directory = Path.Combine(_tempDir, "host-names");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Caller.impl.cs"), """
            using Probe.ScopeLib;

            namespace Probe.HostCaller;

            public static partial class HostCallerFunctions
            {
                private static partial long Get__Impl(long n) => ScopeLibFunctions.Limit(n);
            }
            """);
        List<ParsedModule> modules =
        [
            Parse("module Probe.ScopeLib"),
            Parse("""
                extern module Probe.HostCaller impl "Caller.impl.cs"

                public extern Get(n: Integer): Integer
                  because "a test double"
                """),
            Parse("""
                module Probe.HostClient

                import Probe.HostCaller
                """),
            Parse("module Probe.HostOther"),
        ];
        var paths = modules.Select(m => Path.Combine(directory, m.Name + ".trulic")).ToList();

        var hostNames = MutationScope.HostNamesOf(modules, paths);

        Assert.Equal([0], hostNames[1]);
        Assert.Equal([0], MutationScope.IndicesOf(modules, 0));
        Assert.Equal([0, 1, 2], MutationScope.IndicesOf(modules, 0, hostNames));
        Assert.Equal([0, 1, 2, 3], MutationScope.RunIndicesOf(modules, MutationScope.IndicesOf(modules, 0, hostNames)));
        Assert.Equal([3], MutationScope.IndicesOf(modules, 3, hostNames));
    }

    [Fact]
    public void AScope_HoldsADeclaration_ByTheLongestModuleNameThatPrefixesIt()
    {
        var scope = new MutationScope(
            [0], [Parse("module A.B")], ["b.trulic"], ["/b.trulic"], null, [0], ["b.trulic"],
            new HashSet<string>(StringComparer.Ordinal) { "A.B" },
            new HashSet<string>(StringComparer.Ordinal) { "A", "A.B.C" });

        Assert.True(scope.Holds("A.B.F"));
        Assert.True(scope.Holds("A.B.Transitions.Ship"));
        Assert.False(scope.Holds("A.G"));
        Assert.False(scope.Holds("A.B.C.F"));
        Assert.True(scope.Holds("Unknown.F"));
        Assert.True(scope.Holds(""));
    }

    private static ParsedModule Parse(string source)
    {
        var (module, diagnostics) = Trulic.Compiler.Syntax.TrulicParser.TryParse(source);
        Assert.True(module is not null, string.Join("\n", diagnostics.Select(d => d.Message)));
        return module!;
    }

    [Fact]
    public void AScopeWithHostCode_RunsEachVariantOnItsOwn_AndIsNotCached_AndAnotherScopeIs()
    {
        var directory = Path.Combine(_tempDir, "host");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Ext.trulic"), """
            extern module Probe.Ext impl "Ext.impl.cs"

            public extern Offset(n: Integer): Integer
            """);
        File.WriteAllText(Path.Combine(directory, "Ext.impl.cs"), """
            namespace Probe.Ext;

            public static partial class ExtFunctions
            {
                private static partial long Offset__Impl(long n) => n + 1;
            }
            """);
        File.WriteAllText(Path.Combine(directory, "Uses.trulic"), """
            module Probe.UsesExt

            import Probe.Ext

            pure Shift(n: Integer): Integer
              rejects ExternFault
            {
              if (n < 0) {
                return 0
              }
              return Offset(n)

              verify "shift" {
                (5) == 6
                (-5) == 0
              }
            }
            """);
        var gradePath = Path.Combine(directory, "Grade.trulic");
        File.WriteAllText(gradePath, Grade);
        var result = MutationBaseline.Run(
            [Path.Combine(directory, "Ext.trulic"), Path.Combine(directory, "Uses.trulic"), gradePath]);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");

        // Host code can keep state across rows, so an outcome can depend on their order.
        var cacheRoot = Path.Combine(_tempDir, "cache");
        var stage = new CountingStage();
        MutationRunReport compiled;
        using (var runner = new MutationRunner(stage))
            compiled = runner.Run(result.Value, Options(cacheRoot));
        var again = new CountingStage();
        using (var runner = new MutationRunner(again))
            runner.Run(result.Value, Options(cacheRoot));

        // A scope with host code runs over the whole system.
        var hostRuns = stage.ModuleSets.Count(set => set == "run Probe.Ext,Probe.UsesExt,Probe.BatchGrade");
        Assert.True(hostRuns > 0);
        var pureRuns = stage.ModuleSets.Count(set => set == "run Probe.BatchGrade");
        Assert.True(pureRuns > 0);
        Assert.Equal(hostRuns + pureRuns, stage.Executions);
        Assert.Equal(hostRuns, again.Executions);
        Assert.Equal(pureRuns, Directory.GetFiles(Path.Combine(cacheRoot, ".trulic", "mutation-cache"), "*.json").Length);

        // On the production stage the pure scope runs on the evaluator; the scope with host code never does.
        using var production = new MutationRunner();
        var report = production.Run(result.Value, Options());
        Assert.Equal(Render(compiled), Render(report));
        Assert.Equal(pureRuns, report.Evaluator.Variants);
        Assert.Empty(report.Evaluator.Disagreements);
    }

    [Fact]
    public void ASecondRun_ReadsEveryExecutedVariantFromTheCache()
    {
        var baseline = Baseline(Grade, Step);
        var cacheRoot = Path.Combine(_tempDir, "cache");

        var first = new CountingStage();
        using var firstRunner = new MutationRunner(first);
        var fresh = Render(firstRunner.Run(baseline, Options(cacheRoot)));

        var second = new CountingStage();
        using var secondRunner = new MutationRunner(second);
        var cached = Render(secondRunner.Run(baseline, Options(cacheRoot)));

        Assert.True(first.Executions > 0);
        Assert.Equal(0, second.Executions);
        Assert.Equal(fresh, cached);
        Assert.Equal(first.Executions, Directory.GetFiles(Path.Combine(cacheRoot, ".trulic", "mutation-cache"), "*.json").Length);
    }

    /// <summary>A per-variant stage whose every run lost its execution.</summary>
    private sealed class LosingStage : IVariantExecutionStage
    {
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ParsedModule> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runs);
            return new ExecutionStage.RunFragment(
                [new Trulic.Compiler.Diagnostics.Diagnostic(
                    Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratedCodeCompileFailure, "lost",
                    Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, new SourceLocation(0, 0))],
                [], new Dictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>>(), Executed: false);
        }
    }

    [Fact]
    public void ALostRun_IsNotStored()
    {
        var baseline = Baseline(Grade);
        var cacheRoot = Path.Combine(_tempDir, "cache");

        var first = new LosingStage();
        using (var runner = new MutationRunner(first))
            runner.Run(baseline, Options(cacheRoot));
        var second = new LosingStage();
        using (var runner = new MutationRunner(second))
            runner.Run(baseline, Options(cacheRoot));

        Assert.True(first.Runs > 0);
        Assert.Equal(first.Runs, second.Runs);
    }

    [Fact]
    public void AnotherGlobalization_MovesTheKey()
    {
        // Invariant mode cannot be switched inside one process; the identity stands for it.
        var modules = Baseline(Grade).Modules;
        (string, string)[] selected = [("Probe.BatchGrade.Grade", "graded")];
        var icu = MutationOutcomeCache.ForRoot(_tempDir, "\u0131");
        var invariant = MutationOutcomeCache.ForRoot(_tempDir, "i");

        Assert.Equal(
            icu.Key(modules, "Probe.BatchGrade.Grade", selected),
            MutationOutcomeCache.ForRoot(_tempDir, "\u0131").Key(modules, "Probe.BatchGrade.Grade", selected));
        Assert.NotEqual(
            icu.Key(modules, "Probe.BatchGrade.Grade", selected),
            invariant.Key(modules, "Probe.BatchGrade.Grade", selected));
        Assert.Equal(MutationOutcomeCache.GlobalizationIdentity(), MutationOutcomeCache.GlobalizationIdentity());
    }

    [Fact]
    public void AMissingTarget_HasNoOutcomeCacheKey()
    {
        var baseline = Baseline(Grade);
        var cache = MutationOutcomeCache.ForRoot(_tempDir);

        Assert.Null(cache.Key(baseline.Modules, "Probe.BatchGrade.Unknown", []));
    }

    [Fact]
    public void AnEditedRowExpectation_MissesTheCache_AndAnUnrelatedEditDoesNot()
    {
        var cacheRoot = Path.Combine(_tempDir, "cache");
        using (var warm = new MutationRunner(new CountingStage()))
            warm.Run(Baseline(Grade, Step), Options(cacheRoot));

        // The same row names with another expectation: the Logic Hash stays, the outcome may not.
        var regraded = Grade.Replace("(20) == 1", "(30) == 1", StringComparison.Ordinal);
        var afterRowEdit = new CountingStage();
        using (var runner = new MutationRunner(afterRowEdit))
        {
            var cached = Render(runner.Run(Baseline(regraded, Step), Options(cacheRoot)));
            using var uncached = new MutationRunner(new PerVariantStage());
            Assert.Equal(Render(uncached.Run(Baseline(regraded, Step), Options())), cached);
        }

        var unrelated = new CountingStage();
        using (var runner = new MutationRunner(unrelated))
            runner.Run(Baseline(Grade, Step + "\n// unrelated\n"), Options(cacheRoot));

        Assert.True(afterRowEdit.Executions > 0, "an edited row expectation replayed a stored outcome");
        Assert.Equal(0, unrelated.Executions);
    }

    /// <summary>Each case damages one part of a real warmed entry and keeps the rest,
    /// so only the check named by the case can turn it into a miss.</summary>
    [Theory]
    [InlineData(nameof(Corruption.NotJson))]
    [InlineData(nameof(Corruption.NullRow))]
    [InlineData(nameof(Corruption.UnknownState))]
    [InlineData(nameof(Corruption.MissingState))]
    [InlineData(nameof(Corruption.MissingEntryName))]
    [InlineData(nameof(Corruption.MissingExecuted))]
    [InlineData(nameof(Corruption.NotExecuted))]
    [InlineData(nameof(Corruption.NoRows))]
    [InlineData(nameof(Corruption.MissingRow))]
    [InlineData(nameof(Corruption.OtherRow))]
    [InlineData(nameof(Corruption.DuplicateRow))]
    public void ACorruptEntry_IsAMiss_AndTheRunRewritesIt(string corruptionName)
    {
        var corruption = Enum.Parse<Corruption>(corruptionName);
        var baseline = Baseline(Grade);
        var cacheRoot = Path.Combine(_tempDir, "cache");
        List<string> fresh;
        using (var warm = new MutationRunner(new CountingStage()))
            fresh = Render(warm.Run(baseline, Options(cacheRoot)));
        var entries = Directory.GetFiles(Path.Combine(cacheRoot, ".trulic", "mutation-cache"), "*.json");
        Assert.NotEmpty(entries);
        foreach (var entry in entries)
        {
            var node = JsonNode.Parse(File.ReadAllText(entry))!.AsObject();
            var rows = node["Rows"]!.AsArray();
            // Grade's one verify block has two cases, and every variant selects both.
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.StartsWith("Grade_graded_Case", (string?)r!["EntryName"], StringComparison.Ordinal));
            var first = rows[0]!.AsObject();
            switch (corruption)
            {
                case Corruption.NotJson: File.WriteAllText(entry, "{ not json"); continue;
                case Corruption.NullRow: rows[0] = null; break;
                case Corruption.UnknownState: first["State"] = 99; break;
                case Corruption.MissingState: first.Remove("State"); break;
                case Corruption.MissingEntryName: first.Remove("EntryName"); break;
                case Corruption.MissingExecuted: node.Remove("Executed"); break;
                case Corruption.NotExecuted: node["Executed"] = false; break;
                case Corruption.NoRows: rows.Clear(); break;
                case Corruption.MissingRow: rows.RemoveAt(0); break;
                case Corruption.OtherRow: first["EntryName"] = "Grade_graded_Case3"; break;
                case Corruption.DuplicateRow: rows[1] = first.DeepClone(); break;
            }
            File.WriteAllText(entry, node.ToJsonString());
        }

        var stage = new CountingStage();
        using var runner = new MutationRunner(stage);
        var rewritten = Render(runner.Run(baseline, Options(cacheRoot)));

        Assert.Equal(entries.Length, stage.Executions);
        Assert.Equal(fresh, rewritten);
        var reread = new CountingStage();
        using var again = new MutationRunner(reread);
        Assert.Equal(fresh, Render(again.Run(baseline, Options(cacheRoot))));
        Assert.Equal(0, reread.Executions);
    }

    public enum Corruption
    {
        NotJson,
        NullRow,
        UnknownState,
        MissingState,
        MissingEntryName,
        MissingExecuted,
        NotExecuted,
        NoRows,
        MissingRow,
        OtherRow,
        DuplicateRow,
    }
}
