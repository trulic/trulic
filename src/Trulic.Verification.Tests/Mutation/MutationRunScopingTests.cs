using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// Two runner contracts the CLI surfaces:
/// <c>MutationRunOptions.TargetFqn</c> scopes a run to one declaration
/// (`--target`), and variant re-analysis runs under the SAME module-identity
/// regime as the baseline (ADR-0014). The identity fixture is a folder-mode
/// project whose declared leaf differs from its derived FQN: the baseline
/// resolves <c>module Fee</c> to <c>Acme.Fee</c>, so a re-analysis that
/// derived identities AGAIN would rename every module (derivation is not
/// idempotent), no manifest key would match a baseline oracle row, zero rows
/// would execute, and the variant would fold the identity into a false
/// Indistinguishable — the strengthened body pins Distinguished instead.
/// </summary>
public sealed class MutationRunScopingTests : IDisposable
{
    private readonly string _tempDir;

    public MutationRunScopingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-mutscope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string TwoDeclarationSource = """
        module Probe.MutationScope

        /// Bulk-rate threshold.
        pure IsBulk(weightKg: Integer): Boolean
          verify "bulk threshold" {
            (30) == true
            (10) == false
          }
        {
          return weightKg > 20;
        }

        /// Express surcharge threshold.
        pure IsExpress(hours: Integer): Boolean
          verify "express threshold" {
            (1) == true
            (72) == false
          }
        {
          return hours < 24;
        }
        """;

    private MutationBaseline GreenBaseline(string fileName, string source, TrulicProjectConfig? config = null, string? configDirectory = null)
    {
        var path = Path.Combine(_tempDir, fileName);
        File.WriteAllText(path, source);
        var result = MutationBaseline.Run(new[] { path }, config, configDirectory);
        Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
        return result.Value;
    }

    [Fact]
    public void TargetFqn_ScopesTheRunToOneDeclaration()
    {
        var baseline = GreenBaseline("MutationScope.trulic", TwoDeclarationSource);
        using var runner = new MutationRunner();

        var full = runner.Run(baseline);
        var scoped = runner.Run(baseline, new MutationRunOptions
        {
            TargetFqn = "Probe.MutationScope.IsExpress",
        });

        // The unscoped run assesses both declarations; the scoped run assesses
        // exactly the target's variants, unchanged in content and order.
        Assert.Equal(2, full.Variants.Count);
        Assert.Equal(
            new[] { "Probe.MutationScope.IsBulk", "Probe.MutationScope.IsExpress" },
            full.Variants.Select(v => v.Variant.TargetFqn));
        var scopedVariant = Assert.Single(scoped.Variants);
        Assert.Equal("Probe.MutationScope.IsExpress", scopedVariant.Variant.TargetFqn);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, scopedVariant.Outcome);

        // Scoping selects — it never reclassifies: the same variant assessed
        // in the full run carries the same outcome and counters.
        var counterpart = full.Variants.Single(
            v => v.Variant.TargetFqn == "Probe.MutationScope.IsExpress");
        Assert.Equal(counterpart.Outcome, scopedVariant.Outcome);
        Assert.Equal(counterpart.OracleRowCount, scopedVariant.OracleRowCount);
        Assert.Equal(counterpart.ExecutedRowCount, scopedVariant.ExecutedRowCount);
    }

    private const string FolderModeStrengthenedSource = """
        module Fee

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer
          verify "Bulk and standard rates" {
            (30) == 12
            (20) == 5
            (10) == 5
          }
        {
          return if (weightKg > 20) { 12 } else { 5 };
        }
        """;

    [Fact]
    public void FolderDerivedIdentity_VariantReanalysisKeepsTheBaselineIdentities()
    {
        var config = TrulicProjectConfig.Empty with
        {
            ModuleNames = new ModuleNamesConfig(ModuleNamesMode.Folders, Root: null, Prefix: "Acme"),
        };
        var baseline = GreenBaseline("Fee.trulic", FolderModeStrengthenedSource, config, _tempDir);

        // The baseline itself carries the DERIVED identity, not the leaf.
        Assert.Equal("Acme.Fee", Assert.Single(baseline.Modules).Name);
        Assert.Equal(_tempDir, baseline.ConfigDirectory);

        using var runner = new MutationRunner();
        var report = runner.Run(baseline);

        // The strengthened rows execute against the variant and fail it. Under
        // a re-derived (double-prefixed) identity no manifest key would match
        // any baseline row, zero rows would run, and the fold's identity would
        // report a false Indistinguishable.
        var variant = Assert.Single(report.Variants);
        Assert.Equal("Acme.Fee.ParcelFee", variant.Variant.TargetFqn);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, variant.Outcome);
        Assert.Equal(3, variant.OracleRowCount);
        Assert.Equal(3, variant.ExecutedRowCount);
    }
}
