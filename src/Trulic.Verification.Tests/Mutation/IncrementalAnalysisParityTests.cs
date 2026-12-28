using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>The incremental analysis of a mutation variant against the full analysis of the same variant, over every
/// variant the generator makes of a corpus: both report the same diagnostics.</summary>
public sealed class IncrementalAnalysisParityTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("mod")]
    [InlineData("rem")]
    public void AWeakerDivisorGuardBlocksIncrementalEmission(string operation)
    {
        var leaf = TrulicParser.Parse("""
            module Probe.Leaf
            import Probe.Root { Remainder }
            pure Use(n: Integer): Integer {
              return Remainder(n)
              verify "positive" { (5) == 2 }
            }
            """);
        var safe = $$"""
            module Probe.Root
            pure Remainder(n: Integer): Integer {
              return n > 0 ? 12.{{operation}}(n) : 0
              verify "positive" { (5) == 2 }
            }
            """;
        string[] Errors(string source) => IncrementalProjectPipeline.Analyze(
                [TrulicParser.Parse(source), leaf], ["Root.trulic", "Leaf.trulic"], null, null, EmitMode.Production)
            .ModuleDiagnostics.Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Diagnostic.Code).ToArray();

        Assert.Empty(Errors(safe));
        Assert.Equal([DiagnosticCodes.DivisionByZeroNotGuarded], Errors(safe.Replace("n > 0", "n >= 0", StringComparison.Ordinal)));
    }

    [Fact]
    public void EveryVariantOfTheRepositoryProject_GetsTheDiagnosticsOfAFullAnalysis()
    {
        // The repository is a workspace (ADR-0050): each member with its own settings.
        var workspace = TrulicRoot.Open(Path.Combine(RecordedProjectMetadata.RepositoryRoot, "trulic.json"));
        Assert.True(workspace.IsWorkspace && workspace.Members.Count > 0);
        var incremental = 0;
        var full = 0;
        foreach (var member in workspace.Members)
        {
            var parity = Compare(member.ConfigPath);
            output.WriteLine(member.Directory + ": " + parity.Report);
            Assert.True(parity.Mismatches.Count == 0, parity.Report);
            incremental += parity.Incremental;
            full += parity.Full;
        }
        Assert.True(incremental > full, $"{incremental} incremental, {full} full");
    }

    /// <summary>A function that raises a kind only at its entry, through an alias parameter, does not hand that kind on
    /// to its callers, and only its body shows which kinds those are. A change to such a function, or to a caller in its
    /// module, changes what another function's analysis reports. A module over the complexity ceiling loses those
    /// warnings when a change gives it an error.</summary>
    internal const string EntryFixture = """
        module Probe.Entry

        error NumError {
          NonPositive
          TooBig
        }

        type Positive: Integer
          check value > 0 rejects NumError.NonPositive
          verify "positive" {
            (1) == 1
            (0) rejects NumError.NonPositive
          }

        pure One(): Positive
        {
          return 1

          verify "one" {
            () == 1
          }
        }

        pure Hundred(): Positive
        {
          return 100

          verify "hundred" {
            () == 100
          }
        }

        pure Callee(p: Positive): Integer
          rejects NumError
          check p < 100 rejects NumError.TooBig
        {
          return p

          verify "bounded" {
            (5) == 5
            (200) rejects NumError.TooBig
          }
        }

        pure Caller(x: Integer, big: Boolean): Integer
          rejects NumError
          check x >= 0 rejects NumError.NonPositive
        {
          if (big) {
            return Callee(Hundred())
          }
          return Callee(One())

          verify "calls" {
            (5, false) == 1
            (-1, false) rejects NumError.NonPositive
            (5, true) rejects NumError.TooBig
          }
        }

        pure Flagged(p: Positive, flag: Boolean): Integer
          rejects NumError
          check !flag || p > 1 rejects NumError.NonPositive
          check p < 100 rejects NumError.TooBig
        {
          return p

          verify "flagged" {
            (5, true) == 5
            (1, true) rejects NumError.NonPositive
            (200, false) rejects NumError.TooBig
          }
        }

        pure Relies(flag: Boolean): Integer
          rejects NumError
        {
          return Flagged(One(), flag)

          verify "relies" {
            (true) rejects NumError.NonPositive
            (false) == 1
          }
        }

        """;

    /// <summary>Two functions over the complexity ceiling of 1, in a module a change to one body is analyzed
    /// incrementally in.</summary>
    internal const string CeilingFixture = """
        module Probe.Steps

        pure Branchy(a: Integer, b: Integer): Integer
        {
          if (a < 0) {
            return b
          }
          if (b < 0) {
            return a
          }
          return a + b

          verify "branches" {
            (a: 1, b: 2) == 3
            (a: -1, b: 2) == 2
            (a: 1, b: -2) == 1
          }
        }

        pure Steps(a: Integer): Integer
        {
          if (a < 0) {
            return 0
          }
          return a

          verify "steps" {
            (1) == 1
            (-1) == 0
          }
        }
        """;

    [Fact]
    public void EveryVariantOfAFixtureOfEntryRejectionsAndAComplexityCeiling_GetsTheDiagnosticsOfAFullAnalysis()
    {
        var parity = CompareFixture("""{ "complexity": { "max": 1 } }""", ("Entry.trulic", EntryFixture), ("Steps.trulic", CeilingFixture));
        output.WriteLine(parity.Report);
        Assert.True(parity.Mismatches.Count == 0, parity.Report);
        Assert.True(parity.FullBecause.ContainsKey("Probe.Entry.Callee raises a kind at its entry"), parity.Report);
    }

    /// <summary>A shared module and one that imports it, with matches, a table, checks and rejections: the corpus the
    /// single-function fast path this analysis replaced was compared over.</summary>
    internal const string SharedFixture = """
        module FastParity.Shared

        type Rate: Decimal
          check value >= 0.0 && value <= 1.0 rejects InvalidRate("Rate must be in [0, 1]")
          verify "bounds" {
            (0.0) == 0.0
            (1.0) == 1.0
            (-0.1) rejects InvalidRate
          }

        pure Clamp(x: Integer, lo: Integer, hi: Integer): Integer
        {
          if (x < lo) {
            return lo
          }
          if (x > hi) {
            return hi
          }
          return x

          verify "clamps" {
            (5, 0, 10) == 5
            (-1, 0, 10) == 0
            (20, 0, 10) == 10
          }
        }
        """;

    internal const string AppFixture = """
        module FastParity.App

        import FastParity.Shared

        union Tier {
          Bronze
          Silver
          Gold
        }

        error QuoteError {
          NegativeAmount
        }

        pure TierBonus(tier: Tier, qty: Integer): Integer
        {
          return match tier {
            Bronze => 0
            Silver => Clamp(qty, 0, 10) * 5
            Gold => Clamp(qty, 0, 10) * 10
          }

          verify "bonuses" {
            (Tier.Bronze, 1) == 0
            (Tier.Silver, 2) == 10
            (Tier.Gold, 3) == 30
          }
        }

        pure ShippingTier(tier: Tier, amount: Integer): Integer
        {
          return match (tier, amount) {
            (Gold, _) => 0
            (Silver, >= 100) => 5
            (Silver, _) => 10
            (Bronze, >= 100) => 8
            (_, _) => 15
          }

          verify "table" {
            (Tier.Bronze, 50) == 15
            (Tier.Silver, 100) == 5
            (Tier.Gold, 10) == 0
          }
        }

        pure QuotedBonus(tier: Tier, qty: Integer): Integer
          rejects QuoteError
          check qty >= 0 rejects QuoteError.NegativeAmount
        {
          return TierBonus(tier, qty)

          verify "quoted" {
            (Tier.Silver, 2) == 10
            (Tier.Silver, -1) rejects QuoteError.NegativeAmount
          }
        }
        """;

    [Fact]
    public void EveryVariantOfAnImportingFixture_GetsTheDiagnosticsOfAFullAnalysis()
    {
        var parity = CompareFixture("{}", ("Shared.trulic", SharedFixture), ("App.trulic", AppFixture));
        output.WriteLine(parity.Report);
        Assert.True(parity.Mismatches.Count == 0, parity.Report);
        Assert.True(parity.Incremental > 10, parity.Report);
    }

    internal const string EdgeFixture = """
        module FastParity.Edge

        union Color {
          Red
          Green
          Blue
        }

        pure Score(c: Color, x: Integer): Integer
        {
          return match c {
            Red => x
            Green => x + 1
            Blue => x + 2
          }

          verify "scores" {
            (Color.Red, 1) == 1
            (Color.Green, 1) == 2
            (Color.Blue, 1) == 3
          }
        }
        """;

    internal const string ReceiverFixture = """
        module FastParity.Receiver

        error E {
          Bad
        }

        pure Risky(n: Integer): Integer
          rejects E
        {
          if (n < 0) {
            reject E.Bad
          }
          return n

          verify "risky" {
            (2) == 2
            (-1) rejects E.Bad
          }
        }

        pure Host(x: Integer): Integer
          rejects E
        {
          return Risky(x)

          verify "host" {
            (2) == 2
            (-1) rejects E.Bad
          }
        }
        """;

    /// <summary>Changes the generator does not make, written by hand: a match arm of another type, a match that loses
    /// an arm, a call in a conditional position written plainly and as a receiver call, and a body that does not
    /// type-check in a module over the complexity ceiling (which a module with such an error does not report).</summary>
    [Theory]
    [InlineData("Edge", "Score", "Green => x + 1", "Green => \"not-an-int\"", "{}")]
    [InlineData("Edge", "Score", "    Blue => x + 2\n", "", "{}")]
    [InlineData("Receiver", "Host", "  return Risky(x)", "  return x > 0 ? Risky(x) : 0", "{}")]
    [InlineData("Receiver", "Host", "  return Risky(x)", "  return x > 0 ? x.Risky() : 0", "{}")]
    [InlineData("Steps", "Branchy", "return a + b", "return true", """{ "complexity": { "max": 1 } }""")]
    public void AHandWrittenChangeToOneBody_GetsTheDiagnosticsOfAFullAnalysis(
        string fixture, string function, string find, string replace, string config)
    {
        var source = (fixture switch
        {
            "Edge" => EdgeFixture,
            "Receiver" => ReceiverFixture,
            _ => CeilingFixture,
        }).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains(find, source, StringComparison.Ordinal);
        var directory = Directory.CreateTempSubdirectory("trulic-incremental-change-");
        try
        {
            var configPath = Path.Combine(directory.FullName, "trulic.json");
            File.WriteAllText(configPath, config);
            File.WriteAllText(Path.Combine(directory.FullName, "Fixture.trulic"), source);
            var root = TrulicRoot.Open(configPath);
            var absolute = root.Sources.Select(Path.GetFullPath).ToList();
            var modules = SemanticAnalyzer.Analyze(
                [TrulicParser.TryParse(source).Module!], root.Config, absolute, directory.FullName).Modules.ToList();
            var analysisConfig = MutationRunner.VariantAnalysisConfig(root.Config);
            _ = function;
            var variant = TrulicParser.TryParse(source.Replace(find, replace, StringComparison.Ordinal)).Module!;

            var changed = IncrementalAnalysis.Of(modules, analysisConfig, absolute, directory.FullName).Analyze(0, variant, out var because);
            Assert.True(changed is not null, because);
            var expected = SemanticAnalyzer.AnalyzeForMutation([variant], analysisConfig, absolute, directory.FullName).Diagnostics;
            Assert.Contains(expected, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Equal(Keys(expected).Order(StringComparer.Ordinal), Keys(changed!.Diagnostics).Order(StringComparer.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>A change that lands a value in the type whose check calls the changed function closes a cycle, which
    /// only a full analysis reports.</summary>
    [Theory]
    [InlineData("n > 0", "Positive(n)", true)]
    [InlineData("n > 0", "Kg(n) > 0", false)]
    public void AChangeToAFunctionThatACheckCalls_IsAnalyzedAloneUnlessItMakesTheType(string find, string replace, bool alone)
    {
        const string source = """
            module Probe.Weight

            type Kg: Integer
              check Heavy(value) rejects "too light"

            pure Heavy(n: Integer): Boolean {
              return n > 0

              verify "limit" { (1) == true }
            }

            pure Positive(n: Integer): Boolean {
              return n > 1

              verify "limit" { (2) == true }
            }
            """;
        var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Modules.ToList();
        var variant = TrulicParser.Parse(source.Replace(find, replace, StringComparison.Ordinal));

        var changed = IncrementalAnalysis.Of(modules, null, null, null).Analyze(0, variant, out var because);

        Assert.Equal(alone ? null : "a check calls Probe.Weight.Heavy, which can now run a check", because);
        Assert.Equal(alone, changed is not null);
        Assert.Equal(alone ? 0 : 2, SemanticAnalyzer.Analyze([variant]).Diagnostics.Count(d => d.Code == DiagnosticCodes.RecursiveCallGraph));
    }

    /// <summary>A changed body gets the diagnostics of a full analysis, also where the rule reads the body from another
    /// declaration. An analysis that cannot answer for the change alone declines it.</summary>
    [Theory]
    [InlineData("F(p: P): P", "p", "p\nverify \"more\" { (P.Sample) is { X: 1, X: 1 } }", "(P.Sample) == P.Sample", "", DiagnosticCodes.DuplicateFieldName)]
    [InlineData("F(p: P): P", "p", "p\nverify \"more\" { (P.Sample) is { Z: 1 } }", "(P.Sample) == P.Sample", "", DiagnosticCodes.InvalidFieldAccess)]
    [InlineData("F(c: Color, n: Integer): Integer", "n", "match (c, n) {\n(Green, _) => 1\n(_, _) => 2 }", "(Red, 1) == 1", "", DiagnosticCodes.UnknownVariantPattern)]
    [InlineData("F(ps: List<P>): List<P>", "ps", "ps.sort(p => Some(p))", "([]) == []", "", DiagnosticCodes.UnorderableKey)]
    [InlineData("F(n: Integer): Integer", "n", "n + P.Sample.X", "(1) == 1", "", DiagnosticCodes.ExampleReferencedInProduction)]
    [InlineData("F(n: Integer): Integer", "n", "G(n)", "(1) == 1", "pure G(n: Integer): Integer { return F(n); verify \"v\" { (1) == 1 } }", DiagnosticCodes.RecursiveCallGraph)]
    [InlineData("F(n: Integer): Integer", "n", "n + C", "(1) == 1", "const C: Integer = F(1)", DiagnosticCodes.ConstantCycle)]
    [InlineData("F(n: Integer): Integer", "n", "n + 9223372036854775807", "(1) == 1", "const C: Integer = F(1)", DiagnosticCodes.ConstantWithoutValue)]
    [InlineData("F(n: Integer, d: Pos): Integer", "n + d", "n.mod(d)", "(1, 1) == 2", "", null)]
    [InlineData("F(n: Integer): Integer", "n", "Keep(n)", "(1) == 1", "pure G(n: Integer): Integer { let x = F(n); return n; verify \"v\" { (1) == 1 } }\npure Keep(p: Pos): Integer { return p; verify \"v\" { (1) == 1 } }", DiagnosticCodes.UnusedBinding)]
    [InlineData("F(d: Pos): Integer", "d", "d\nverify \"more\" { (0) == 0 }", "(1) == 1", "", DiagnosticCodes.SureLandingFailure)]
    public void AChangedBody_GetsTheDiagnosticsOfAFullAnalysis(
        string signature, string before, string after, string rows, string rest, string? code)
    {
        ParsedModule Module(string body) => TrulicParser.Parse($$"""
            module Probe.Changed

            enum Color { Red, Blue }
            type Pos: Integer
              check value > 0 rejects "positive"
            shape P { X: Integer, Y: Integer
              example Sample { X: 1, Y: 2 } }
            pure {{signature}} {
              return {{body}}
              verify "rows" { {{rows}} }
            }
            {{rest}}
            """);
        var original = SemanticAnalyzer.Analyze([Module(before)]);
        Assert.Empty(original.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var changed = IncrementalAnalysis.Of(original.Modules.ToList(), null, null, null).Analyze(0, Module(after), out _, preconditionAdvice: true);

        var full = SemanticAnalyzer.Analyze([Module(after)]).Diagnostics;
        Assert.Equal(code is null ? [] : [code], full.Select(d => d.Code).Where(c => c.StartsWith("TRULIC2", StringComparison.Ordinal)).Distinct());
        if (changed is not null)
            Assert.Equal(Keys(full).Order(StringComparer.Ordinal), Keys(changed.Diagnostics).Order(StringComparer.Ordinal));
    }

    /// <summary>A body that drops the last use of an import, or adds its first, changes the report at the import.</summary>
    [Theory]
    [InlineData("Twice(n)", "n", true)]
    [InlineData("n", "Twice(n)", false)]
    public void AChangedBody_JudgesTheImportsOfItsModule(string before, string after, bool unused)
    {
        var library = TrulicParser.Parse("module P.Lib\npure Twice(n: Integer): Integer {\n  return n * 2\n  verify \"twice\" { (1) == 2 }\n}");
        ParsedModule App(string body) => TrulicParser.Parse(
            $"module P.App\nimport P.Lib\npure Run(n: Integer): Integer {{\n  return {body}\n  verify \"run\" {{ (0) == 0 }}\n}}");
        var original = SemanticAnalyzer.Analyze([library, App(before)]);

        var changed = IncrementalAnalysis.Of(original.Modules.ToList(), null, null, null).Analyze(1, App(after), out var because, preconditionAdvice: true);

        Assert.True(changed is not null, because);
        Assert.Equal(unused ? [DiagnosticCodes.UnusedImport] : [], changed!.Diagnostics.Select(d => d.Code).Where(c => c.StartsWith("TRULIC2", StringComparison.Ordinal)));
        Assert.Equal(Keys(SemanticAnalyzer.Analyze([library, App(after)]).Diagnostics).Order(StringComparer.Ordinal),
            Keys(changed.Diagnostics).Order(StringComparer.Ordinal));
    }

    private static Parity CompareFixture(string config, params (string Name, string Source)[] files)
    {
        var directory = Directory.CreateTempSubdirectory("trulic-incremental-parity-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "trulic.json"), config);
            foreach (var (name, source) in files)
                File.WriteAllText(Path.Combine(directory.FullName, name), source);
            return Compare(Path.Combine(directory.FullName, "trulic.json"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>How the incremental analyses of a corpus's variants compare with their full analyses.</summary>
    internal sealed record Parity(int Incremental, int Full, IReadOnlyDictionary<string, int> FullBecause, IReadOnlyList<string> Mismatches)
    {
        public string Report =>
            $"variants: {Incremental} analyzed incrementally, {Full} in full, {Mismatches.Count} mismatched{Environment.NewLine}"
            + string.Join(Environment.NewLine, FullBecause.OrderByDescending(pair => pair.Value).Select(pair => $"  in full {pair.Value}: {pair.Key}"))
            + Environment.NewLine
            + string.Join(Environment.NewLine, Mismatches.Take(20));
    }

    internal static Parity Compare(string configPath)
    {
        var root = TrulicRoot.Open(configPath);
        Assert.False(root.HasErrors, string.Join(Environment.NewLine, root.Diagnostics.Select(d => d.Message)));
        var paths = root.Sources.ToList();
        var absolute = paths.Select(Path.GetFullPath).ToList();
        var sources = paths.Select(path => SourceModule.TryParse(File.ReadAllText(path)).Module!).ToList();
        var parsed = sources.Select(source => source.Module).ToList();
        var configDirectory = Path.GetDirectoryName(Path.GetFullPath(configPath));
        var analysis = SemanticAnalyzer.Analyze(parsed, root.Config, absolute, configDirectory);
        Assert.True(!analysis.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error),
            string.Join(Environment.NewLine, analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        var modules = analysis.Modules.ToList();
        var config = MutationRunner.VariantAnalysisConfig(root.Config);
        var hostNames = MutationScope.HostNamesOf(modules, paths);

        var scopes = new ConcurrentDictionary<string, Lazy<IncrementalAnalysis>>(StringComparer.Ordinal);
        var work = new List<(MutationScope Scope, int ModuleIndex, MutationVariant Variant)>();
        for (var m = 0; m < modules.Count; m++)
        {
            var scope = MutationScope.Of(modules, paths, absolute, configDirectory, m, hostNames);
            foreach (var variant in MutationVariantGenerator.Generate(modules[m], modules, sources[m]))
                work.Add((scope, m, variant));
        }

        var incremental = 0;
        var full = 0;
        var fullBecause = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var mismatches = new ConcurrentBag<string>();
        Parallel.ForEach(work, item =>
        {
            var (scope, m, variant) = item;
            var local = scope.Indices.ToList().IndexOf(m);
            var analyses = scopes.GetOrAdd(scope.Key, _ => new Lazy<IncrementalAnalysis>(
                () => IncrementalAnalysis.Of(scope.Modules, config, scope.AbsolutePaths, scope.ConfigDirectory))).Value;
            var changed = analyses.Analyze(local, variant.Module, out var because);
            if (changed is null)
            {
                System.Threading.Interlocked.Increment(ref full);
                fullBecause.AddOrUpdate(because ?? "(none)", 1, (_, count) => count + 1);
                return;
            }
            System.Threading.Interlocked.Increment(ref incremental);
            var expected = SemanticAnalyzer.AnalyzeForMutation(
                scope.Substitute(m, variant.Module), config, scope.AbsolutePaths, scope.ConfigDirectory).Diagnostics;
            var missing = Keys(expected).ToList();
            var extra = new List<string>();
            foreach (var key in Keys(changed.Diagnostics))
            {
                if (!missing.Remove(key))
                    extra.Add(key);
            }
            if (missing.Count > 0 || extra.Count > 0)
            {
                mismatches.Add(
                    $"{variant.TargetFqn} {variant.Op} at {variant.Location.Line}:{variant.Location.Column}: "
                    + $"full only [{string.Join("; ", missing)}], incremental only [{string.Join("; ", extra)}]");
            }
        });
        return new Parity(incremental, full, fullBecause, mismatches.Order(StringComparer.Ordinal).ToList());
    }

    private static IEnumerable<string> Keys(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message}");
}
