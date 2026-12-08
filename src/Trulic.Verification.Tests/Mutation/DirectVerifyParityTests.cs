using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

public sealed class DirectVerifyParityTests : IDisposable
{
    private readonly string _tempDir;

    public DirectVerifyParityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-dvparity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string CorpusSource = """
        module DirectParity.Core

        type Positive: Integer
          check value > 0 rejects NotPositive("must be positive")
          verify "positive" {
            (1) == 1
            (0) rejects NotPositive
          }

        union Tier {
          Bronze
          Silver
          Gold
        }

        shape Item {
          Code: String
          Price: Integer
          Count: Positive
        }

        error PriceError {
          TooLarge
        }

        error DivError {
          ZeroDivisor
        }

        pure TotalPrice(item: Item, tier: Tier): Integer
          rejects PriceError
          check item.Price <= 1000 rejects PriceError.TooLarge
          verify "totals" {
            (Item { Code: "A", Price: 100, Count: 2 }, Tier.Bronze) == 200
            (Item { Code: "B", Price: 100, Count: 2 }, Tier.Silver) == 180
            (Item { Code: "C", Price: 100, Count: 2 }, Tier.Gold) == 150
            (Item { Code: "D", Price: 1001, Count: 1 }, Tier.Bronze) rejects PriceError.TooLarge
          }
        {
          let baseTotal = item.Price * item.Count;
          return match tier {
            Bronze => baseTotal
            Silver => baseTotal - 20
            Gold => baseTotal - 50
          };
        }

        pure SafeShare(total: Integer, parts: Integer): Rational
          rejects DivError
          check parts != 0 rejects DivError.ZeroDivisor
          verify "shares" {
            (10, 2) == 5.0
            (10, 0) rejects DivError.ZeroDivisor
          }
        {
          return total / parts;
        }

        pure TagScore(tags: List<String>, tier: Tier): Integer
          verify "table and list" {
            (["vip", "fast"], Tier.Gold) == 20
            (["fast"], Tier.Bronze) == 1
            ([], Tier.Silver) == 0
          }
        {
          let hasVip = tags.any(t => t == "vip");
          return table (tier, hasVip) {
            (Gold, true) => 20
            (Silver, true) => 10
            (_, true) => 5
            (_, _) => tags.Length
          };
        }
        """;

    private sealed class RoslynOnlyBatchStage : IVariantExecutionStage, IVariantBatchStage
    {
        private readonly ExecutionStageAdapter _inner = new();

        public ExecutionStage.RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken) =>
            _inner.Run(modules, modulePaths, config, references, entryFilter, cancellationToken);

        public IVariantBatch Prepare(
            MutationScope scope,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            IReadOnlyList<VariantBatchRequest> requests,
            System.Threading.Tasks.ParallelOptions parallelOptions,
            CancellationToken cancellationToken) =>
            _inner.Prepare(scope, config, references, requests, parallelOptions, cancellationToken);
    }

    [Fact]
    public void DirectVerify_MatchesRoslynOutcome_AcrossFunctionsAliasesRecordsMatchTableAndRejections()
    {
        var path = Path.Combine(_tempDir, "core.trulic");
        File.WriteAllText(path, CorpusSource);
        var baselineResult = MutationBaseline.Run([path]);
        Assert.True(baselineResult.IsOk, baselineResult.IsError ? baselineResult.Error.ToString() : "");
        var baseline = baselineResult.Value;

        var options = new MutationRunOptions { CheckEquivalence = false };
        var directReport = new MutationRunner().Run(baseline, options);
        var roslynReport = new MutationRunner(new RoslynOnlyBatchStage()).Run(baseline, options);

        Assert.NotEmpty(directReport.Variants);
        Assert.Equal(Render(roslynReport), Render(directReport));
    }

    [Fact]
    public void DirectVerify_DefersToRoslyn_WhenTypeAliasMutationReachesContainerParameter()
    {
        const string source = """
            module DirectParity.Container

            type Positive: Integer
              check value > 0 rejects NotPositive("must be positive")
              verify "positive" {
                (1) == 1
                (0) rejects NotPositive
              }

            pure CountAll(items: List<Positive>): Integer
              verify "counts" {
                ([1, 2]) == 2
              }
            {
              return items.Length;
            }
            """;

        var parsed = TrulicParser.Parse(source);
        var analyzed = SemanticAnalyzer.Analyze([parsed]);
        var baselineModules = analyzed.Modules;
        var variants = MutationVariantGenerator.Generate(baselineModules[0], baselineModules);
        var aliasVariants = variants.Where(v => v.SubjectKind == MutationSubjectKind.TypeAlias).ToList();
        Assert.NotEmpty(aliasVariants);

        var session = new ConjectureSampler.DirectVerifySession(baselineModules);
        var selected = new HashSet<(string, string)>
        {
            ("DirectParity.Container.CountAll", "CountAll_counts"),
        };

        foreach (var aliasVariant in aliasVariants)
        {
            var variantAnalyzed = SemanticAnalyzer.Analyze([aliasVariant.Module]);
            var variantAnalyses = ModuleAnalysisSet.Build(variantAnalyzed.Modules);
            var directFragment = session.TryRunVariant(aliasVariant, variantAnalyses, selected, CancellationToken.None);
            Assert.Null(directFragment);
        }
    }

    private static List<string> Render(MutationRunReport report) => report.Variants
        .Select(v => string.Join("|",
            v.Variant.TargetFqn, v.Variant.Location.Line, v.Variant.Location.Column,
            v.Variant.Op, v.Variant.Original, v.Variant.Replacement,
            v.Outcome, v.OracleRowCount, v.DisqualifiedRowCount, v.ExecutedRowCount, v.SiteReached))
        .ToList();
}
