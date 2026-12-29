using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class CheckCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-check-tests-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static (int Exit, string Output) RunIn(string directory, params string[] args)
    {
        using var test = new TestConsole();
        test.Profile.Width = 200;
        test.Profile.Capabilities.Ansi = false;
        test.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
        test.Profile.Capabilities.Unicode = false;
        test.Profile.Capabilities.Interactive = false;

        var previousConsole = AnsiConsole.Console;
        AnsiConsole.Console = test;
        try
        {
            using var _ = CommandInput.StartIn(directory);
            var app = new CommandApp();
            app.Configure(CliApp.Configure);
            var exit = app.Run(CliApp.Arguments(args));
            return (exit, test.Output);
        }
        finally
        {
            AnsiConsole.Console = previousConsole;
        }
    }

    private string CreateMultiModuleShippingProject()
    {
        var dir = Path.Combine(_root, "shipping-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");

        File.WriteAllText(Path.Combine(dir, "Shared.trulic"), """
            module Commerce.Shared

            /// Clamps a discount to the allowed cap.
            pure CapDiscount(amount: Integer): Integer {
              if (amount > 1000) {
                return 1000
              }
              return amount

              verify "cap behavior" {
                (100) == 100
                (1000) == 1000
                (1500) == 1000
              }
            }
            """);

        File.WriteAllText(Path.Combine(dir, "Shipping.trulic"), """
            module Commerce.Shipping

            import Commerce.Shared

            /// Threshold in cents from which shipping is free.
            const FreeShippingFrom: Integer = 5000

            /// Shipping fee in cents.
            pure ShippingFee(subtotalCents: Integer, discountCents: Integer): Integer {
              let capped = CapDiscount(discountCents)
              let due = subtotalCents - capped
              if (due >= FreeShippingFrom) {
                return 0
              }
              return 490

              verify "shipping threshold" {
                (subtotalCents: 4999, discountCents: 0) == 490
                (subtotalCents: 5000, discountCents: 0) == 0
                (subtotalCents: 6000, discountCents: 1500) == 0
                (subtotalCents: 5999, discountCents: 1500) == 490
              }
            }

            /// Flat handling surcharge unrelated to the threshold.
            pure HandlingFee(items: Integer): Integer {
              if (items <= 0) {
                return 0
              }
              return 150

              verify "handling" {
                (0) == 0
                (1) == 150
              }
            }
            """);

        File.WriteAllText(Path.Combine(dir, "Invoicing.trulic"), """
            module Commerce.Invoicing

            import Commerce.Shipping

            /// Invoice total including shipping fee.
            pure InvoiceTotal(subtotalCents: Integer, discountCents: Integer): Integer {
              return subtotalCents + ShippingFee(subtotalCents, discountCents)

              verify "invoice totals" {
                (subtotalCents: 4000, discountCents: 0) == 4490
                (subtotalCents: 5000, discountCents: 0) == 5000
              }
            }
            """);

        File.WriteAllText(Path.Combine(dir, "Tax.trulic"), """
            module Commerce.Tax

            /// Unrelated tax lookup.
            pure TaxPercent(domestic: Boolean): Integer {
              if (domestic) {
                return 25
              }
              return 0

              verify "tax rates" {
                (true) == 25
                (false) == 0
              }
            }
            """);

        return dir;
    }

    [Fact]
    public void ThresholdEdit_FailsExampleAt5000_ShowsDependencyPaths_AndKeepsUnrelatedRuleOutsideSelection()
    {
        var dir = CreateMultiModuleShippingProject();

        // Cold run widens to all own examples (3 + 4 + 2 + 2 + 2 = 13 examples).
        var cold = RunIn(dir, "check");
        Assert.Equal(0, cold.Exit);
        Assert.Contains("widened: no prior check snapshot (cold run)", cold.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 13 ran (13 passed)", cold.Output, StringComparison.Ordinal);
        Assert.Contains("Reused: 0 current (0 passed)", cold.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: 0 example(s) in 0 rule(s)", cold.Output, StringComparison.Ordinal);
        Assert.Contains("Omitted checks:", cold.Output, StringComparison.Ordinal);

        // Warm unchanged run reuses all 13 examples with 0 fresh.
        var unchanged = RunIn(dir, "check");
        Assert.Equal(0, unchanged.Exit);
        Assert.Contains("Fresh: 0 ran (0 passed)", unchanged.Output, StringComparison.Ordinal);
        Assert.Contains("Reused: 13 current (13 passed)", unchanged.Output, StringComparison.Ordinal);

        // Move threshold from 5000 to 5001 cents.
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("= 5000", "= 5001", StringComparison.Ordinal));

        var afterEdit = RunIn(dir, "check", "--explain");
        Assert.Equal(1, afterEdit.Exit);
        Assert.Contains("Scope: affected (2 rule(s), 6 example(s))", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Shipping.FreeShippingFrom -> Commerce.Shipping.ShippingFee", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Shipping.FreeShippingFrom -> Commerce.Shipping.ShippingFee -> Commerce.Invoicing.InvoiceTotal", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: Commerce.Shared.CapDiscount, Commerce.Shipping.HandlingFee, Commerce.Tax.TaxPercent", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 6 ran (3 passed, 3 failed)", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: 7 example(s) in 3 rule(s)", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("first failure:", afterEdit.Output, StringComparison.Ordinal);

        // Compare selected failures with full `trulic compile`.
        var full = RunIn(dir, "compile", "--no-explore");
        Assert.Equal(1, full.Exit);
        Assert.Contains("ShippingFee \"shipping threshold\" row 2", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("ShippingFee \"shipping threshold\" row 2", full.Output, StringComparison.Ordinal);
        Assert.Contains("InvoiceTotal \"invoice totals\" row 2", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("InvoiceTotal \"invoice totals\" row 2", full.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportedHelperEdit_FindsAffectedCallersAcrossModules()
    {
        var dir = CreateMultiModuleShippingProject();
        var first = RunIn(dir, "check");
        Assert.True(first.Exit == 0, first.Output);

        // Break ApplyCap in Shared.trulic.
        var sharedPath = Path.Combine(dir, "Shared.trulic");
        File.WriteAllText(sharedPath, File.ReadAllText(sharedPath).Replace("return amount", "return amount + 1", StringComparison.Ordinal));

        var afterHelperEdit = RunIn(dir, "check", "--explain");
        Assert.Equal(1, afterHelperEdit.Exit);
        Assert.Contains("Commerce.Shared.CapDiscount (edited; 3 fresh)", afterHelperEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Shared.CapDiscount -> Commerce.Shipping.ShippingFee", afterHelperEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Shared.CapDiscount -> Commerce.Shipping.ShippingFee -> Commerce.Invoicing.InvoiceTotal", afterHelperEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: Commerce.Shipping.HandlingFee, Commerce.Tax.TaxPercent", afterHelperEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 9 ran", afterHelperEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: 4 example(s) in 2 rule(s)", afterHelperEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void DistinguishesUnrelatedRuleOutsideSelection_FromSelectedRuleWithCurrentResult()
    {
        var dir = CreateMultiModuleShippingProject();
        var first = RunIn(dir, "check");
        Assert.True(first.Exit == 0, first.Output);

        // Edit ShippingFee threshold, then run focused check on the whole Commerce.Shipping module:
        // - ShippingFee is selected and runs fresh (3 fresh)
        // - HandlingFee is selected (same module) and keeps its current reused results (2 reused)
        // - TaxPercent, ApplyCap, InvoiceTotal are outside the selection (6 outside selection)
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("= 5000", "= 5001", StringComparison.Ordinal));

        var moduleCheck = RunIn(dir, "check", "Commerce.Shipping", "--explain");
        Assert.Equal(1, moduleCheck.Exit);
        Assert.Contains("Commerce.Shipping.ShippingFee (requested; 4 fresh)", moduleCheck.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Shipping.HandlingFee (requested; 0 fresh, 2 reused)", moduleCheck.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: Commerce.Invoicing.InvoiceTotal, Commerce.Shared.CapDiscount, Commerce.Tax.TaxPercent", moduleCheck.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 4 ran (2 passed, 2 failed)", moduleCheck.Output, StringComparison.Ordinal);
        Assert.Contains("Reused: 2 current (2 passed)", moduleCheck.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: 7 example(s) in 3 rule(s)", moduleCheck.Output, StringComparison.Ordinal);

        // Verify-row-only edit on ShippingFee: only edited row runs fresh; other 3 rows of ShippingFee are reused;
        // unrelated rules remain outside selection.
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath)
            .Replace("= 5001", "= 5000", StringComparison.Ordinal));
        var reverted = RunIn(dir, "check");
        Assert.True(reverted.Exit == 0, reverted.Output);

        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath)
            .Replace("(subtotalCents: 4999, discountCents: 0) == 490", "(subtotalCents: 4998, discountCents: 0) == 490", StringComparison.Ordinal));
        var rowEdit = RunIn(dir, "check", "--explain");
        Assert.Equal(0, rowEdit.Exit);
        Assert.Contains("Commerce.Shipping.ShippingFee (example edited; 1 fresh, 3 reused)", rowEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 1 ran (1 passed)", rowEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Reused: 3 current (3 passed)", rowEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: 9 example(s) in 4 rule(s)", rowEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void FocusedPass_LeavesUnrelatedFailureVisibleToFullBuild_AndPreservesFilesDocsAndBaseline()
    {
        var dir = CreateMultiModuleShippingProject();

        // Run a full build with --update-baseline to create docs/generated and mutation-baseline.json.
        var initialBuild = RunIn(dir, "compile", "--no-explore", "--update-baseline");
        Assert.True(initialBuild.Exit == 0, initialBuild.Output);

        var baselinePath = Path.Combine(dir, "mutation-baseline.json");
        var docsDir = Path.Combine(dir, "docs", "generated");
        Assert.True(File.Exists(baselinePath));
        Assert.True(Directory.Exists(docsDir));

        var baselineBefore = File.ReadAllBytes(baselinePath);
        var docsBefore = Directory.GetFiles(docsDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToDictionary(p => p, File.ReadAllBytes, StringComparer.Ordinal);

        // Break unrelated Tax.trulic.
        var taxPath = Path.Combine(dir, "Tax.trulic");
        var brokenTax = File.ReadAllText(taxPath).Replace("return 25", "return 99", StringComparison.Ordinal);
        File.WriteAllText(taxPath, brokenTax);

        var sourcesBefore = Directory.GetFiles(dir, "*.trulic")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToDictionary(p => p, File.ReadAllBytes, StringComparer.Ordinal);

        // Focused check on ShippingFee passes (exits 0) while leaving TaxPercent outside selection.
        var focused = RunIn(dir, "check", "Commerce.Shipping.ShippingFee");
        Assert.Equal(0, focused.Exit);
        Assert.Contains("Check passed", focused.Output, StringComparison.Ordinal);
        Assert.Contains("Outside selection: 9 example(s) in 4 rule(s)", focused.Output, StringComparison.Ordinal);

        // Sources, generated guides, and mutation-baseline.json are byte-for-byte unchanged.
        Assert.Equal(baselineBefore, File.ReadAllBytes(baselinePath));
        var docsAfter = Directory.GetFiles(docsDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToDictionary(p => p, File.ReadAllBytes, StringComparer.Ordinal);
        Assert.Equal(docsBefore.Keys, docsAfter.Keys);
        foreach (var (path, content) in docsBefore)
            Assert.Equal(content, docsAfter[path]);
        foreach (var (path, content) in sourcesBefore)
            Assert.Equal(content, File.ReadAllBytes(path));

        // Full build still catches the unrelated failure in TaxPercent.
        var fullAfter = RunIn(dir, "compile", "--no-explore");
        Assert.Equal(1, fullAfter.Exit);
        Assert.Contains("TaxPercent", fullAfter.Output, StringComparison.Ordinal);

        // Bare `trulic check` (affected mode) ALSO still sees the broken TaxPercent edit.
        var affectedAfter = RunIn(dir, "check");
        Assert.Equal(1, affectedAfter.Exit);
        Assert.Contains("TaxPercent", affectedAfter.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void CompileSeedsWarmSnapshot_SoFirstEditCheckIsImmediatelyWarm()
    {
        var dir = CreateMultiModuleShippingProject();

        // Full compile seeds .trulic/check-cache/snapshot.json.
        var compile = RunIn(dir, "compile", "--no-explore");
        Assert.True(compile.Exit == 0, compile.Output);
        Assert.True(File.Exists(CheckSnapshotStore.SnapshotPath(dir)));

        // Edit FreeShippingFrom immediately after compile — first `trulic check` must be warm (not widened!).
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("= 5000", "= 5001", StringComparison.Ordinal));

        var check = RunIn(dir, "check");
        Assert.Equal(1, check.Exit);
        Assert.DoesNotContain("widened:", check.Output, StringComparison.Ordinal);
        Assert.Contains("Scope: affected (2 rule(s), 6 example(s))", check.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Shipping.FreeShippingFrom -> Commerce.Shipping.ShippingFee", check.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void UncertaintyWidensRun_WithExplicitReason()
    {
        var dir = CreateMultiModuleShippingProject();
        var first = RunIn(dir, "check");
        Assert.True(first.Exit == 0, first.Output);

        var snapshotPath = CheckSnapshotStore.SnapshotPath(dir);

        // 1. Corrupt snapshot widens, whichever part of it changed.
        var written = File.ReadAllText(snapshotPath);
        var parts = System.Text.Json.Nodes.JsonNode.Parse(written)!.AsObject().Select(part => part.Key)
            .Where(part => part is not ("Version" or "ToolchainKey")).ToList();
        Assert.Contains("ModuleLinks", parts);
        foreach (var damaged in parts.Select(part =>
                 {
                     var snapshot = System.Text.Json.Nodes.JsonNode.Parse(written)!.AsObject();
                     snapshot[part] = snapshot[part] switch
                     {
                         System.Text.Json.Nodes.JsonObject map => new System.Text.Json.Nodes.JsonObject(
                             map.Select(pair => KeyValuePair.Create(pair.Key + "~", pair.Value?.DeepClone())).Append(new("~", null))),
                         System.Text.Json.Nodes.JsonValue flag when flag.TryGetValue(out bool set) => !set,
                         var text => $"{text}~",
                     };
                     return snapshot.ToJsonString();
                 }).Append("{not valid json"))
        {
            File.WriteAllText(snapshotPath, damaged);
            var corrupt = RunIn(dir, "check");
            Assert.True(corrupt.Exit == 0, corrupt.Output);
            Assert.Contains("widened: prior check snapshot could not be read", corrupt.Output, StringComparison.Ordinal);
            Assert.Contains("Fresh: 13 ran (13 passed)", corrupt.Output, StringComparison.Ordinal);
        }

        // 2. Config change widens.
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"verify":{"failOn":["failed","unverified","refused"]}}""");
        var configChanged = RunIn(dir, "check");
        Assert.Equal(0, configChanged.Exit);
        Assert.Contains("widened: project configuration changed since last snapshot", configChanged.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 13 ran (13 passed)", configChanged.Output, StringComparison.Ordinal);

        // 3. Toolchain version mismatch widens.
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(snapshotPath))!.AsObject();
        doc["ToolchainKey"] = "0.0.0-old";
        File.WriteAllText(snapshotPath, doc.ToJsonString());
        var toolchainChanged = RunIn(dir, "check");
        Assert.Equal(0, toolchainChanged.Exit);
        Assert.Contains("widened: toolchain version changed since last snapshot", toolchainChanged.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 13 ran (13 passed)", toolchainChanged.Output, StringComparison.Ordinal);

        // 4. Cold partial named run widens on subsequent bare `trulic check`.
        File.Delete(snapshotPath);
        Assert.Equal(0, RunIn(dir, "check", "Commerce.Tax.TaxPercent").Exit);
        var afterPartial = RunIn(dir, "check");
        Assert.Equal(0, afterPartial.Exit);
        Assert.Contains("widened: prior snapshot only covered a partial selection", afterPartial.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 13 ran (13 passed)", afterPartial.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsUnknownAmbiguousAndEmptySelections_AndSupportsCallersExampleAndLineFilters()
    {
        var dir = CreateMultiModuleShippingProject();

        // Unknown declaration rejected.
        var unknown = RunIn(dir, "check", "Commerce.Shipping.DoesNotExist");
        Assert.Equal(1, unknown.Exit);
        Assert.Contains("Unknown declaration or module 'Commerce.Shipping.DoesNotExist'", unknown.Output, StringComparison.Ordinal);

        // Valid constant with zero own examples rejected with --callers hint.
        var emptyConst = RunIn(dir, "check", "Commerce.Shipping.FreeShippingFrom");
        Assert.Equal(1, emptyConst.Exit);
        Assert.Contains("No examples matched", emptyConst.Output, StringComparison.Ordinal);
        Assert.Contains("--callers", emptyConst.Output, StringComparison.Ordinal);

        // With --callers, runs ShippingFee and InvoiceTotal with dependency paths.
        var withCallers = RunIn(dir, "check", "Commerce.Shipping.FreeShippingFrom", "--callers");
        Assert.Equal(0, withCallers.Exit);
        Assert.Contains("Commerce.Shipping.FreeShippingFrom -> Commerce.Shipping.ShippingFee", withCallers.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Shipping.FreeShippingFrom -> Commerce.Shipping.ShippingFee -> Commerce.Invoicing.InvoiceTotal", withCallers.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 6 ran (6 passed)", withCallers.Output, StringComparison.Ordinal);

        // --example and --line narrow cleanly; non-matching filter rejects as empty selection.
        var byExample = RunIn(dir, "check", "ShippingFee", "--example", "shipping threshold");
        Assert.Equal(0, byExample.Exit);
        Assert.Contains("Reused: 4 current (4 passed)", byExample.Output, StringComparison.Ordinal);

        var shippingLines = File.ReadAllLines(Path.Combine(dir, "Shipping.trulic"));
        var row2Line = Array.FindIndex(shippingLines, l => l.Contains("subtotalCents: 5000", StringComparison.Ordinal)) + 1;
        var byLine = RunIn(dir, "check", "ShippingFee", "--line", row2Line.ToString(System.Globalization.CultureInfo.InvariantCulture), "--fresh");
        Assert.Equal(0, byLine.Exit);
        Assert.Contains("Fresh: 1 ran (1 passed)", byLine.Output, StringComparison.Ordinal);

        var emptyFilter = RunIn(dir, "check", "ShippingFee", "--example", "nonexistent block");
        Assert.Equal(1, emptyFilter.Exit);
        Assert.Contains("No examples matched selection", emptyFilter.Output, StringComparison.Ordinal);

        // Ambiguous short name lists candidates.
        File.WriteAllText(Path.Combine(dir, "Extra.trulic"), """
            module Commerce.Extra
            pure HandlingFee(x: Integer): Integer {
              return x
              verify "id" { (1) == 1 }
            }
            """);
        var ambiguous = RunIn(dir, "check", "HandlingFee");
        Assert.Equal(1, ambiguous.Exit);
        Assert.Contains("Ambiguous declaration 'HandlingFee'", ambiguous.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Extra.HandlingFee", ambiguous.Output, StringComparison.Ordinal);
        Assert.Contains("Commerce.Shipping.HandlingFee", ambiguous.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorsOnly_ReportsSourceErrorsQuickly_AndRejectsConflictingFlags()
    {
        var dir = CreateMultiModuleShippingProject();

        var clean = RunIn(dir, "check", "--errors-only");
        Assert.Equal(0, clean.Exit);
        Assert.Contains("Scope: source errors only", clean.Output, StringComparison.Ordinal);
        Assert.Contains("Omitted checks: examples,", clean.Output, StringComparison.Ordinal);

        // Invalid option combinations.
        Assert.Equal(1, RunIn(dir, "check", "--errors-only", "--all").Exit);
        Assert.Equal(1, RunIn(dir, "check", "--errors-only", "ShippingFee").Exit);
        Assert.Equal(1, RunIn(dir, "check", "--callers").Exit);
        Assert.Equal(1, RunIn(dir, "check", "--line", "0").Exit);
        Assert.Equal(1, RunIn(dir, "check", "ShippingFee", "--all").Exit);

        // Introduce a semantic type error.
        var taxPath = Path.Combine(dir, "Tax.trulic");
        File.WriteAllText(taxPath, File.ReadAllText(taxPath).Replace("return 25", "return \"bad\"", StringComparison.Ordinal));
        var broken = RunIn(dir, "check", "--errors-only");
        Assert.Equal(1, broken.Exit);
        Assert.Contains("ERR TRULIC", broken.Output, StringComparison.Ordinal);
        Assert.Contains("first failure:", broken.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceWithReferences_FindsAffectedCallersAcrossProjects_AndLeavesUnrelatedMemberOutsideSelection()
    {
        var ws = Path.Combine(_root, "ws-" + Guid.NewGuid().ToString("N"));
        var core = Path.Combine(ws, "core");
        var app = Path.Combine(ws, "app");
        var billing = Path.Combine(ws, "billing");
        Directory.CreateDirectory(core);
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(billing);

        File.WriteAllText(Path.Combine(ws, "trulic.json"), """{"projects":["core","app","billing"]}""");
        File.WriteAllText(Path.Combine(core, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(app, "trulic.json"), """{"references":["../core"]}""");
        File.WriteAllText(Path.Combine(billing, "trulic.json"), "{}");

        File.WriteAllText(Path.Combine(core, "Rates.trulic"), """
            module Core.Rates
            pure BaseFee(cents: Integer): Integer {
              if (cents >= 5000) { return 0 }
              return 490
              verify "base" {
                (4999) == 490
                (5000) == 0
              }
            }
            """);

        File.WriteAllText(Path.Combine(app, "Checkout.trulic"), """
            module App.Checkout
            import Core.Rates
            pure CheckoutTotal(cents: Integer): Integer {
              return cents + BaseFee(cents)
              verify "checkout" {
                (5000) == 5000
                (4000) == 4490
              }
            }
            """);

        File.WriteAllText(Path.Combine(billing, "Ledger.trulic"), """
            module Billing.Ledger
            pure DoubleAmount(n: Integer): Integer {
              return n * 2
              verify "double" { (3) == 6 }
            }
            """);

        // Cold workspace check succeeds.
        var cold = RunIn(ws, "check");
        Assert.Equal(0, cold.Exit);
        Assert.Contains("Workspace check passed", cold.Output, StringComparison.Ordinal);

        // Edit BaseFee threshold in referenced `core` project: affects `core` and downstream `app`, not `billing`.
        var ratesPath = Path.Combine(core, "Rates.trulic");
        File.WriteAllText(ratesPath, File.ReadAllText(ratesPath).Replace("5000", "5001", StringComparison.Ordinal));

        var afterEdit = RunIn(ws, "check", "--explain");
        Assert.Equal(1, afterEdit.Exit);
        Assert.Contains("Core.Rates.BaseFee (edited; 2 fresh)", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Core.Rates.BaseFee -> App.Checkout.CheckoutTotal (2 fresh)", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Member billing: outside selection", afterEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Workspace check failed.", afterEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ExternImplChange_WidensAndRunsViaCompiledFallback()
    {
        var dir = Path.Combine(_root, "extern-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"layout":"in-host"}""");

        var implPath = Path.Combine(dir, "HostMath.impl.cs");
        File.WriteAllText(implPath, """
            namespace Demo.Math;
            public static partial class MathFunctions
            {
                private static partial long AddOne__Impl(long x) => x + 1;
            }
            """);

        File.WriteAllText(Path.Combine(dir, "HostMath.trulic"), """
            extern module Demo.Math impl "HostMath.impl.cs"

            public extern AddOne(x: Integer): Integer
              because "deterministic host math"
              verify "adds one" {
                (1) == 2
              }
            """);

        var first = RunIn(dir, "check");
        Assert.True(first.Exit == 0, first.Output);

        // Edit the host C# implementation so it breaks the rule.
        File.WriteAllText(implPath, File.ReadAllText(implPath).Replace("x + 1", "x + 2", StringComparison.Ordinal));
        var afterImplEdit = RunIn(dir, "check");
        Assert.Equal(1, afterImplEdit.Exit);
        Assert.Contains("widened: host extern implementation changed since last snapshot", afterImplEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 1 ran (0 passed, 1 failed)", afterImplEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void SecretRule_RedactsOutputAndSnapshot()
    {
        var dir = Path.Combine(_root, "secret-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");

        File.WriteAllText(Path.Combine(dir, "SecretRule.trulic"), """
            module Demo.Security

            tag Secret propagates redacts

            @Secret
            pure Score(pin: Integer): Integer {
              return pin + 1
              verify "pin check" {
                (987654) == 123456
              }
            }
            """);

        var run = RunIn(dir, "check");
        Assert.Equal(1, run.Exit);
        Assert.DoesNotContain("987654", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("123456", run.Output, StringComparison.Ordinal);

        var snapshotPath = CheckSnapshotStore.SnapshotPath(dir);
        Assert.True(File.Exists(snapshotPath));
        var snapshotJson = File.ReadAllText(snapshotPath);
        Assert.DoesNotContain("987654", snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("123456", snapshotJson, StringComparison.Ordinal);
    }

    [Fact]
    public void FilteredRun_DoesNotHideUnselectedFailureInEditedComponent()
    {
        var dir = Path.Combine(_root, "r1-filtered-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");

        for (var i = 1; i <= 4; i++)
        {
            File.WriteAllText(Path.Combine(dir, $"M{i}.trulic"), $$"""
                module Demo.M{{i}}
                pure F{{i}}(x: Integer): Integer {
                  return x
                  verify "first" { (1) == 1 }
                  verify "second" { (2) == 2 }
                }
                """);
        }

        Assert.Equal(0, RunIn(dir, "check").Exit);

        // Edit both examples in M1, making the second fail, then run filtered on the first only.
        var m1 = Path.Combine(dir, "M1.trulic");
        File.WriteAllText(m1, """
            module Demo.M1
            pure F1(x: Integer): Integer {
              return x
              verify "first" { (10) == 10 }
              verify "second" { (2) == 99 }
            }
            """);

        var filtered = RunIn(dir, "check", "--example", "first");
        Assert.Equal(0, filtered.Exit);

        // Subsequent bare `check` must still catch the failing second example.
        var bare = RunIn(dir, "check");
        Assert.Equal(1, bare.Exit);
        Assert.Contains("F1", bare.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void CompileSeed_UsesExactCompiledInputHashes_NotPostEditDiskBytes()
    {
        var dir = Path.Combine(_root, "r2-seed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        var filePath = Path.Combine(dir, "Calc.trulic");
        var initialText = """
            module Demo.Calc
            pure Id(x: Integer): Integer {
              return x
              verify "id" { (1) == 1 }
            }
            """;
        File.WriteAllText(filePath, initialText);

        var initialBytes = File.ReadAllBytes(filePath);
        var initialHashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Trulic.Compiler.Config.ProjectFolders.Canonical(filePath)] =
                Trulic.Verification.Mutation.HostSourceStamps.HashBytes(initialBytes),
        };
        var parsed = new[] { ParsedSource.Parse(filePath, initialText) };
        var run = VerifyRunner.RunParsed(parsed, cacheRoot: null, Trulic.Compiler.Config.TrulicProjectConfig.Empty, dir, null, default);
        Assert.False(run.HasFailures);

        // Simulate a broken edit saved to disk before SeedFromCompile runs.
        File.WriteAllText(filePath, initialText.Replace("(1) == 1", "(1) == 99", StringComparison.Ordinal));
        CheckSnapshotStore.SeedFromCompile(dir, run, initialHashes);

        var afterCheck = RunIn(dir, "check");
        Assert.Equal(1, afterCheck.Exit);
        Assert.Contains("FAIL", afterCheck.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferencedProjectModuleNamesChange_InvalidatesWarmErrorsOnlyAndCheck()
    {
        var ws = Path.Combine(_root, "r3-refconfig-" + Guid.NewGuid().ToString("N"));
        var core = Path.Combine(ws, "core");
        var app = Path.Combine(ws, "app");
        Directory.CreateDirectory(core);
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(core, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(app, "trulic.json"), """{"references":["../core"]}""");
        File.WriteAllText(Path.Combine(core, "Core.trulic"), """
            module Demo.Core
            pure Helper(x: Integer): Integer {
              return x + 1
              verify "h" { (1) == 2 }
            }
            """);
        File.WriteAllText(Path.Combine(app, "App.trulic"), """
            module Demo.App
            import Demo.Core
            pure Use(x: Integer): Integer {
              return Helper(x)
              verify "u" { (1) == 2 }
            }
            """);

        Assert.Equal(0, RunIn(app, "check").Exit);

        // Change referenced project's module_names so Demo.Core becomes Changed.Core.
        File.WriteAllText(Path.Combine(core, "trulic.json"), """{"module_names":{"mode":"folders","prefix":"Changed"}}""");

        var errorsOnly = RunIn(app, "check", "--errors-only");
        Assert.Equal(1, errorsOnly.Exit);
        Assert.Contains("TRULIC2009", errorsOnly.Output, StringComparison.Ordinal);

        var bare = RunIn(app, "check");
        Assert.Equal(1, bare.Exit);
        Assert.Contains("TRULIC2009", bare.Output, StringComparison.Ordinal);
    }

    /// <summary>A decision links two modules that share no import (#2148).</summary>
    [Fact]
    public void DecisionInAnotherModule_IsCheckedWhenOnlyTheMarkedModuleChanges()
    {
        var dir = Path.Combine(_root, "decision-links");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        foreach (var name in new[] { "Alpha", "Beta" })
            File.WriteAllText(Path.Combine(dir, name + ".trulic"), $$"""
                module {{name}}
                pure Same(n: Integer): Integer {
                  return n
                  verify "same" { (1) == 1 }
                }
                """);
        File.WriteAllText(Path.Combine(dir, "Policy.trulic"), """
            module Policy
            [#Rate]: "Fee?" {
              date "2024-02-29"
              decision "Keep it."
              because "Contract"
            }
            """);
        var orders = Path.Combine(dir, "Orders.trulic");
        File.WriteAllText(orders, """
            module Orders
            pure Fee(n: Integer): Integer {
              return n [#Policy.Rate]
              verify "normal" { (1) == 1 }
            }
            """);
        Assert.Equal(0, RunIn(dir, "check").Exit);

        File.WriteAllText(orders, File.ReadAllText(orders).Replace("(1) == 1", "(2) == 2"));
        var (renamedExit, renamed) = RunIn(dir, "check");
        Assert.True(renamedExit == 0, renamed);
        Assert.Contains("Fresh: 1 ran (1 passed)", renamed);
        Assert.Contains("Outside selection: 2 example(s) in 2 rule(s)", renamed);

        var marked = File.ReadAllText(orders);
        File.WriteAllText(orders, marked.Replace(" [#Policy.Rate]", ""));
        foreach (var args in new[] { new[] { "check" }, ["check"], ["check", "--fresh"] })
        {
            var (exit, output) = RunIn(dir, args);
            Assert.Equal(1, exit);
            Assert.Contains("ERR TRULIC2233 Policy.trulic(2,2)", output);
        }

        File.WriteAllText(orders, marked);
        Assert.Equal(0, RunIn(dir, "check").Exit);

        var policy = Path.Combine(dir, "Policy.trulic");
        File.WriteAllText(policy, File.ReadAllText(policy).Replace("[#Rate]", "[#Price]"));
        var (movedExit, moved) = RunIn(dir, "check");
        Assert.Equal(1, movedExit);
        Assert.Contains("ERR TRULIC2234 Orders.trulic(3,13)", moved);
    }

    /// <summary>A citation reads a file that no source hash covers (#2149).</summary>
    [Fact]
    public void CitedFileThatDisappears_FailsAWarmCheck_UntilItReturns()
    {
        var dir = Path.Combine(_root, "cited-file");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        foreach (var name in new[] { "Alpha", "Beta", "Gamma" })
            File.WriteAllText(Path.Combine(dir, name + ".trulic"), $$"""
                module {{name}}
                pure Same(n: Integer): Integer {
                  return n
                  verify "same" { (1) == 1 }
                }
                """);
        File.WriteAllText(Path.Combine(dir, "Orders.trulic"), """
            module Orders
            pure Fee(n: Integer): Integer {
              return n [#Rate]
              verify "normal" { (1) == 1 }
            }
            [#Rate]: "Fee?" {
              date "2024-02-29"
              decision "Keep it."
              because "Contract"
              reference "policy.txt"
            }
            """);
        var cited = Path.Combine(dir, "policy.txt");
        var away = Path.Combine(dir, "absent.txt");
        File.WriteAllText(cited, "Keep it");
        var alpha = Path.Combine(dir, "Alpha.trulic");
        var unedited = File.ReadAllText(alpha);

        foreach (var seed in new[] { "check", "compile" })
        {
            var (seeded, seedOutput) = RunIn(dir, seed);
            Assert.True(seeded == 0, seedOutput);
            // A narrow run of another module saves the snapshot again, and keeps the citation.
            File.WriteAllText(alpha, unedited.Replace("(1) == 1", "(2) == 2"));
            Assert.Equal(0, RunIn(dir, "check").Exit);

            File.Move(cited, away);
            foreach (var args in new[] { new[] { "check" }, ["check", "--errors-only"], ["check", "Orders.Fee"] })
            {
                var (exit, output) = RunIn(dir, args);
                Assert.True(exit == 1, $"{seed}, {string.Join(' ', args)}: {output}");
                Assert.Contains("ERR TRULIC2234 Orders.trulic(10,3)", output);
            }

            File.WriteAllText(alpha, unedited);
            Assert.Equal(1, RunIn(dir, "check").Exit);

            File.Move(away, cited);
            Assert.Equal(0, RunIn(dir, "check").Exit);
            Assert.Equal(0, RunIn(dir, "check", "--errors-only").Exit);
        }
    }

    /// <summary>A citation is a path in the project folder, so a snapshot that moves to another folder does not vouch for
    /// it.</summary>
    [Fact]
    public void CitedFileOutsideTheFolderThatTheProjectMovesTo_FailsAWarmCheck()
    {
        var dir = Path.Combine(_root, "moved-project");
        var sources = Path.Combine(dir, "src");
        Directory.CreateDirectory(sources);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "policy.txt"), "Keep it");
        File.WriteAllText(Path.Combine(sources, "Orders.trulic"), """
            module Orders
            pure Fee(n: Integer): Integer {
              return n [#Rate]
              verify "normal" { (1) == 1 }
            }
            [#Rate]: "Fee?" {
              date "2024-02-29"
              decision "Keep it."
              because "Contract"
              reference "policy.txt"
            }
            """);
        Assert.Equal(0, RunIn(dir, "check").Exit);

        File.Move(Path.Combine(dir, "trulic.json"), Path.Combine(sources, "trulic.json"));
        Directory.Move(Path.Combine(dir, ".trulic"), Path.Combine(sources, ".trulic"));

        var (exit, output) = RunIn(sources, "check");
        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC2234 Orders.trulic(10,3)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorsOnly_FailsOnWarningEscalatedToErrorByConfig()
    {
        var dir = Path.Combine(_root, "r4-escalated-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"diagnostics":{"TRULIC2102":"error"}}""");
        File.WriteAllText(Path.Combine(dir, "Partial.trulic"), """
            module Demo.Partial
            pure Pick(x: Integer): Integer {
              return match x {
                1 => 1
                2 => 2
              }
              verify "pick" { (1) == 1 }
            }
            """);

        var errorsOnly = RunIn(dir, "check", "--errors-only");
        Assert.Equal(1, errorsOnly.Exit);
        Assert.Contains("TRULIC2102", errorsOnly.Output, StringComparison.Ordinal);
        Assert.Contains("Check failed", errorsOnly.Output, StringComparison.Ordinal);
        Assert.Contains("first failure:", errorsOnly.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceRouting_RejectsDuplicateTargetAcrossIndependentMembers()
    {
        var ws = Path.Combine(_root, "r5-dup-" + Guid.NewGuid().ToString("N"));
        var m1 = Path.Combine(ws, "m1");
        var m2 = Path.Combine(ws, "m2");
        Directory.CreateDirectory(m1);
        Directory.CreateDirectory(m2);
        File.WriteAllText(Path.Combine(ws, "trulic.json"), """{"projects":["m1","m2"]}""");
        File.WriteAllText(Path.Combine(m1, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(m2, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(m1, "A.trulic"), """
            module Demo.A
            pure IdA(x: Integer): Integer {
              return x
              verify "ok" { (1) == 1 }
            }
            """);
        File.WriteAllText(Path.Combine(m2, "A.trulic"), """
            module Demo.A
            pure IdA(x: Integer): Integer {
              return x
              verify "fail" { (1) == 2 }
            }
            """);

        var byDecl = RunIn(ws, "check", "Demo.A.IdA");
        Assert.Equal(1, byDecl.Exit);
        Assert.Contains("Ambiguous declaration 'Demo.A.IdA'", byDecl.Output, StringComparison.Ordinal);
        Assert.Contains("m1", byDecl.Output, StringComparison.Ordinal);
        Assert.Contains("m2", byDecl.Output, StringComparison.Ordinal);

        var byMod = RunIn(ws, "check", "Demo.A");
        Assert.Equal(1, byMod.Exit);
        Assert.Contains("Ambiguous module 'Demo.A'", byMod.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceCallersAndExampleFilter_SucceedWhenOnlyDownstreamMemberHasExamples()
    {
        var ws = Path.Combine(_root, "r6-wscallers-" + Guid.NewGuid().ToString("N"));
        var core = Path.Combine(ws, "core");
        var app = Path.Combine(ws, "app");
        Directory.CreateDirectory(core);
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(ws, "trulic.json"), """{"projects":["core","app"]}""");
        File.WriteAllText(Path.Combine(core, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(app, "trulic.json"), """{"references":["../core"]}""");
        File.WriteAllText(Path.Combine(core, "Core.trulic"), """
            module Demo.Core
            const Limit: Integer = 100
            """);
        File.WriteAllText(Path.Combine(app, "App.trulic"), """
            module Demo.App
            import Demo.Core
            pure OverLimit(x: Integer): Boolean {
              return x > Limit
              verify "over-limit-only" {
                (100) == false
                (101) == true
              }
            }
            """);

        var callers = RunIn(ws, "check", "Demo.Core.Limit", "--callers");
        Assert.True(callers.Exit == 0, callers.Output);
        Assert.Contains("Demo.Core.Limit -> Demo.App.OverLimit", callers.Output, StringComparison.Ordinal);
        Assert.Contains("Workspace check passed", callers.Output, StringComparison.Ordinal);

        var byExample = RunIn(ws, "check", "--example", "over-limit-only");
        Assert.True(byExample.Exit == 0, byExample.Output);
        Assert.Contains("Workspace check passed", byExample.Output, StringComparison.Ordinal);

        // Bare workspace check also tolerates types-only / zero-example core member cleanly.
        var bare = RunIn(ws, "check");
        Assert.True(bare.Exit == 0, bare.Output);
    }

    [Fact]
    public void LibraryProjectWithExternImpl_PureEditDoesNotEmitFalseTrulic4024()
    {
        var dir = Path.Combine(_root, "r7-libext-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"layout":"library"}""");

        for (var i = 1; i <= 3; i++)
        {
            File.WriteAllText(Path.Combine(dir, $"Pure{i}.trulic"), $$"""
                module Demo.Pure{{i}}
                pure P{{i}}(x: Integer): Integer {
                  return x + {{i}}
                  verify "p{{i}}" { (1) == {{1 + i}} }
                }
                """);
        }
        File.WriteAllText(Path.Combine(dir, "Ext.impl.cs"), """
            namespace Demo.Ext;
            public static partial class ExtFunctions
            {
                private static partial long Double__Impl(long x) => x * 2;
            }
            """);
        File.WriteAllText(Path.Combine(dir, "Ext.trulic"), """
            extern module Demo.Ext impl "Ext.impl.cs"
            public extern Double(x: Integer): Integer
              because "host math"
              verify "dbl" { (2) == 4 }
            """);

        var warm = RunIn(dir, "check");
        Assert.True(warm.Exit == 0, warm.Output);

        var pure1 = Path.Combine(dir, "Pure1.trulic");
        File.WriteAllText(pure1, File.ReadAllText(pure1).Replace("(1) == 2", "(2) == 3", StringComparison.Ordinal));
        var afterEdit = RunIn(dir, "check");
        Assert.True(afterEdit.Exit == 0, afterEdit.Output);
        Assert.DoesNotContain("TRULIC4024", afterEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ReusedEntry_RefreshesBlockNameAfterPunctuationRename()
    {
        var dir = Path.Combine(_root, "r8-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        var path = Path.Combine(dir, "Rename.trulic");
        File.WriteAllText(path, """
            module Demo.Rename
            pure Id(x: Integer): Integer {
              return x
              verify "foo!" { (1) == 1 }
            }
            """);

        Assert.Equal(0, RunIn(dir, "check").Exit);

        File.WriteAllText(path, File.ReadAllText(path).Replace("\"foo!\"", "\"foo?\"", StringComparison.Ordinal));
        Assert.Equal(0, RunIn(dir, "check").Exit);

        var byNewName = RunIn(dir, "check", "--example", "foo?");
        Assert.True(byNewName.Exit == 0, byNewName.Output);
        Assert.Contains("Reused: 1 current (1 passed)", byNewName.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ConcreteFailedRow_AlwaysFailsEvenWhenVerifyFailOnIsEmpty()
    {
        var dir = Path.Combine(_root, "r9-failon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"verify":{"failOn":[]}}""");
        File.WriteAllText(Path.Combine(dir, "Fail.trulic"), """
            module Demo.Fail
            pure Id(x: Integer): Integer {
              return x
              verify "bad" { (2) == 3 }
            }
            """);

        var fresh = RunIn(dir, "check");
        Assert.Equal(1, fresh.Exit);
        Assert.Contains("Check failed.", fresh.Output, StringComparison.Ordinal);

        var reused = RunIn(dir, "check");
        Assert.Equal(1, reused.Exit);
        Assert.Contains("Check failed.", reused.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void PriorFailureInUnchangedRule_StaysVisibleOnBareCheckAfterUnrelatedEdit()
    {
        var dir = CreateMultiModuleShippingProject();
        Assert.Equal(0, RunIn(dir, "check").Exit);

        // Break TaxPercent and run bare check so TaxPercent is cached as Failed.
        var taxPath = Path.Combine(dir, "Tax.trulic");
        File.WriteAllText(taxPath, File.ReadAllText(taxPath).Replace("return 25", "return 99", StringComparison.Ordinal));
        Assert.Equal(1, RunIn(dir, "check").Exit);

        // Make a passing edit in HandlingFee; bare `trulic check` must NOT hide TaxPercent's failure.
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("(1) == 150", "(2) == 150", StringComparison.Ordinal));
        var afterOtherEdit = RunIn(dir, "check");
        Assert.Equal(1, afterOtherEdit.Exit);
        Assert.Contains("TaxPercent", afterOtherEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Check failed.", afterOtherEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ExternImplCallingSiblingTrulic_InvalidatesOnSiblingEdit()
    {
        var dir = Path.Combine(_root, "r2-f1-extsibling-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"layout":"in-host"}""");

        File.WriteAllText(Path.Combine(dir, "Other.trulic"), """
            module Demo.Other
            pure Id(x: Integer): Integer {
              return x
              verify "id" { (1) == 1 }
            }
            """);
        File.WriteAllText(Path.Combine(dir, "Host.impl.cs"), """
            namespace Demo.Host;
            public static partial class HostFunctions
            {
                private static partial long CallOther__Impl(long x) => Demo.Other.OtherFunctions.Id(x);
            }
            """);
        File.WriteAllText(Path.Combine(dir, "Host.trulic"), """
            extern module Demo.Host impl "Host.impl.cs"
            public extern CallOther(x: Integer): Integer
              because "calls sibling emitted function"
              verify "calls" { (2) == 2 }
            """);

        var warm = RunIn(dir, "check");
        Assert.True(warm.Exit == 0, warm.Output);

        var otherPath = Path.Combine(dir, "Other.trulic");
        File.WriteAllText(otherPath, """
            module Demo.Other
            pure Id(x: Integer): Integer {
              return x + 1
              verify "id" { (1) == 2 }
            }
            """);

        var afterEdit = RunIn(dir, "check");
        Assert.Equal(1, afterEdit.Exit);
        Assert.Contains("CallOther", afterEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void GenericArityChangeBesideSubmodule_ReportsCrossModuleTypeCollisionOnWarmCheck()
    {
        var dir = Path.Combine(_root, "r2-f2-arity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");

        var demoPath = Path.Combine(dir, "Demo.trulic");
        File.WriteAllText(demoPath, """
            module Demo
            shape Box<T> { Value: T }
            pure F(x: Integer): Integer {
              return x
              verify "f" { (1) == 1 }
            }
            """);
        File.WriteAllText(Path.Combine(dir, "DemoBox.trulic"), """
            module Demo.Box
            pure G(x: Integer): Integer {
              return x
              verify "g" { (1) == 1 }
            }
            """);
        File.WriteAllText(Path.Combine(dir, "Other1.trulic"), """
            module Demo.Other1
            pure H1(x: Integer): Integer {
              return x
              verify "h1" { (1) == 1 }
            }
            """);
        File.WriteAllText(Path.Combine(dir, "Other2.trulic"), """
            module Demo.Other2
            pure H2(x: Integer): Integer {
              return x
              verify "h2" { (1) == 1 }
            }
            """);

        var warm = RunIn(dir, "check");
        Assert.True(warm.Exit == 0, warm.Output);

        File.WriteAllText(demoPath, """
            module Demo
            shape Box { Value: Integer }
            pure F(x: Integer): Integer {
              return x
              verify "f" { (1) == 1 }
            }
            """);

        var afterEdit = RunIn(dir, "check");
        Assert.Equal(1, afterEdit.Exit);
        Assert.Contains("TRULIC2045", afterEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceExampleFilter_PreservesPromotedErrorInNonMatchingMember()
    {
        var ws = Path.Combine(_root, "r2-f3-wspromoted-" + Guid.NewGuid().ToString("N"));
        var a = Path.Combine(ws, "a");
        var b = Path.Combine(ws, "b");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        File.WriteAllText(Path.Combine(ws, "trulic.json"), """{"projects":["a","b"]}""");
        File.WriteAllText(Path.Combine(a, "trulic.json"), """{"diagnostics":{"TRULIC2102":"error"}}""");
        File.WriteAllText(Path.Combine(b, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(a, "A.trulic"), """
            module Demo.A
            pure Pick(x: Integer): Integer {
              return match x {
                1 => 1
                2 => 2
              }
              verify "a-only" { (1) == 1 }
            }
            """);
        File.WriteAllText(Path.Combine(b, "B.trulic"), """
            module Demo.B
            pure Ok(x: Integer): Integer {
              return x
              verify "b-only" { (1) == 1 }
            }
            """);

        var filtered = RunIn(ws, "check", "--example", "b-only");
        Assert.Equal(1, filtered.Exit);
        Assert.Contains("TRULIC2102", filtered.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void SnapshotMissingStateField_IsRejectedAsCorruptAndWidens()
    {
        var dir = Path.Combine(_root, "r2-f4-missingstate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "Fail.trulic"), """
            module Demo.Fail
            pure Id(x: Integer): Integer {
              return x
              verify "bad" { (2) == 3 }
            }
            """);

        Assert.Equal(1, RunIn(dir, "check").Exit);

        var snapshotPath = CheckSnapshotStore.SnapshotPath(dir);
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(snapshotPath))!.AsObject();
        var entries = root["Entries"]!.AsObject();
        foreach (var kv in entries)
            kv.Value!.AsObject().Remove("State");
        File.WriteAllText(snapshotPath, root.ToJsonString());

        var afterCorrupt = RunIn(dir, "check");
        Assert.Equal(1, afterCorrupt.Exit);
        Assert.Contains("widened: prior check snapshot could not be read", afterCorrupt.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 1 ran (0 passed, 1 failed)", afterCorrupt.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void LandingRunFailure_IsPreservedAcrossWarmChecks()
    {
        var dir = Path.Combine(_root, "r2-f6-landing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "Landing.trulic"), """
            module Demo.Landing
            error PositiveError {
              NotPositive
            }
            type Positive: Integer
              check "positive" value > 0 rejects PositiveError.NotPositive
                because "must be positive"
            pure MakeInvalid(): Integer {
              return 0
              verify "zero" { () == 0 }
            }
            pure UsePositive(p: Positive): Integer {
              return p
              verify "bad landing" {
                (MakeInvalid()) == 0
              }
            }
            """);

        var first = RunIn(dir, "check");
        Assert.Equal(1, first.Exit);
        Assert.Contains("TRULIC2173", first.Output, StringComparison.Ordinal);

        var second = RunIn(dir, "check");
        Assert.Equal(1, second.Exit);
        Assert.Contains("TRULIC2173", second.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceExternalTargets_RejectDuplicateExternalProjectsUnderCallers()
    {
        var wsRoot = Path.Combine(_root, "r2-f7-extdup-" + Guid.NewGuid().ToString("N"));
        var ext1 = Path.Combine(wsRoot, "ext1");
        var ext2 = Path.Combine(wsRoot, "ext2");
        var ws = Path.Combine(wsRoot, "ws");
        var app1 = Path.Combine(ws, "app1");
        var app2 = Path.Combine(ws, "app2");
        Directory.CreateDirectory(ext1);
        Directory.CreateDirectory(ext2);
        Directory.CreateDirectory(app1);
        Directory.CreateDirectory(app2);

        File.WriteAllText(Path.Combine(ext1, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(ext1, "Core.trulic"), "module Demo.Core\nconst Limit: Integer = 10\n");
        File.WriteAllText(Path.Combine(ext2, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(ext2, "Core.trulic"), "module Demo.Core\nconst Limit: Integer = 20\n");

        File.WriteAllText(Path.Combine(ws, "trulic.json"), """{"projects":["app1","app2"]}""");
        File.WriteAllText(Path.Combine(app1, "trulic.json"), """{"references":["../../ext1"]}""");
        File.WriteAllText(Path.Combine(app1, "App1.trulic"), """
            module Demo.App1
            import Demo.Core
            pure A1(x: Integer): Boolean { return x > Limit verify "a1" { (11) == true } }
            """);
        File.WriteAllText(Path.Combine(app2, "trulic.json"), """{"references":["../../ext2"]}""");
        File.WriteAllText(Path.Combine(app2, "App2.trulic"), """
            module Demo.App2
            import Demo.Core
            pure A2(x: Integer): Boolean { return x > Limit verify "a2" { (21) == true } }
            """);

        var callers = RunIn(ws, "check", "Demo.Core.Limit", "--callers");
        Assert.Equal(1, callers.Exit);
        Assert.Contains("Ambiguous declaration 'Demo.Core.Limit'", callers.Output, StringComparison.Ordinal);
        Assert.Contains("ext1", callers.Output, StringComparison.Ordinal);
        Assert.Contains("ext2", callers.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void SnapshotWithRemovedFailingEntry_IsRejectedAsCorruptAndWidens()
    {
        var dir = Path.Combine(_root, "r3-f1-removedentry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "Two.trulic"), """
            module Demo.Two
            pure Ok(x: Integer): Integer {
              return x
              verify "ok" { (1) == 1 }
            }
            pure Bad(x: Integer): Integer {
              return x
              verify "bad" { (1) == 2 }
            }
            """);

        Assert.Equal(1, RunIn(dir, "check").Exit);

        var snapshotPath = CheckSnapshotStore.SnapshotPath(dir);
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(snapshotPath))!.AsObject();
        var entries = root["Entries"]!.AsObject();
        var badKey = entries.Select(kv => kv.Key).Single(k => k.Contains("Bad", StringComparison.Ordinal));
        entries.Remove(badKey);
        File.WriteAllText(snapshotPath, root.ToJsonString());

        var afterTamper = RunIn(dir, "check");
        Assert.Equal(1, afterTamper.Exit);
        Assert.Contains("widened: prior check snapshot could not be read", afterTamper.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 2 ran (1 passed, 1 failed)", afterTamper.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ExternImplReadingSiblingVerifyManifest_InvalidatesOnSiblingVerifyRowAddition()
    {
        var dir = Path.Combine(_root, "r3-f2-manifest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"layout":"in-host"}""");

        var otherPath = Path.Combine(dir, "Other.trulic");
        File.WriteAllText(otherPath, """
            module Demo.Other
            pure Id(x: Integer): Integer {
              return x
              verify "id" { (1) == 1 }
            }
            """);
        File.WriteAllText(Path.Combine(dir, "Host.impl.cs"), """
            namespace Demo.Host;
            public static partial class HostFunctions
            {
                private static partial long EntryCount__Impl() => Demo.Other.Verification.__TrulicVerificationManifest.VerifyEntries.Count;
            }
            """);
        File.WriteAllText(Path.Combine(dir, "Host.trulic"), """
            extern module Demo.Host impl "Host.impl.cs"
            public extern EntryCount(): Integer
              because "reads sibling manifest"
              verify "count" { () == 1 }
            """);

        var warm = RunIn(dir, "check");
        Assert.True(warm.Exit == 0, warm.Output);

        File.WriteAllText(otherPath, """
            module Demo.Other
            pure Id(x: Integer): Integer {
              return x
              verify "id" {
                (1) == 1
                (2) == 2
              }
            }
            """);

        var afterEdit = RunIn(dir, "check");
        Assert.Equal(1, afterEdit.Exit);
        Assert.Contains("EntryCount", afterEdit.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceModuleTargetWithCallers_RejectsMemberAndExternalOverlap()
    {
        var wsRoot = Path.Combine(_root, "r3-f3-modoverlap-" + Guid.NewGuid().ToString("N"));
        var ext = Path.Combine(wsRoot, "ext");
        var ws = Path.Combine(wsRoot, "ws");
        var core = Path.Combine(ws, "core");
        var app = Path.Combine(ws, "app");
        Directory.CreateDirectory(ext);
        Directory.CreateDirectory(core);
        Directory.CreateDirectory(app);

        File.WriteAllText(Path.Combine(ext, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(ext, "Core.trulic"), "module Demo.Core\nconst Limit: Integer = 10\n");

        File.WriteAllText(Path.Combine(ws, "trulic.json"), """{"projects":["core","app"]}""");
        File.WriteAllText(Path.Combine(core, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(core, "Core.trulic"), "module Demo.Core\nconst Limit: Integer = 20\n");
        File.WriteAllText(Path.Combine(app, "trulic.json"), """{"references":["../../ext"]}""");
        File.WriteAllText(Path.Combine(app, "App.trulic"), """
            module Demo.App
            import Demo.Core
            pure Over(x: Integer): Boolean { return x > Limit verify "over" { (11) == true } }
            """);

        var callers = RunIn(ws, "check", "Demo.Core", "--callers");
        Assert.Equal(1, callers.Exit);
        Assert.Contains("Ambiguous declaration 'Demo.Core.Limit'", callers.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Explain_DistinguishesEveryInvalidationReason()
    {
        var dir = CreateMultiModuleShippingProject();

        // 1. Cold run: missing result
        var cold = RunIn(dir, "check", "--explain");
        Assert.True(cold.Exit == 0, cold.Output);
        Assert.Contains("missing result", cold.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 13 ran (13 passed)", cold.Output, StringComparison.Ordinal);

        // 2. Unchanged repeat: all reused
        var repeat = RunIn(dir, "check", "--explain");
        Assert.True(repeat.Exit == 0, repeat.Output);
        Assert.Contains("Reused (13):", repeat.Output, StringComparison.Ordinal);
        Assert.Contains("— reused", repeat.Output, StringComparison.Ordinal);
        Assert.Contains("Fresh: 0 ran (0 passed)", repeat.Output, StringComparison.Ordinal);

        // 3. Example-only edit: 1 recomputed ("edited example"), 3 sibling examples in ShippingFee reused
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        var originalShipping = File.ReadAllText(shippingPath);
        File.WriteAllText(shippingPath, originalShipping.Replace("(subtotalCents: 4999, discountCents: 0) == 490", "(subtotalCents: 4999, discountCents: 0) == 491", StringComparison.Ordinal));
        var exampleEdit = RunIn(dir, "check", "--explain");
        Assert.Equal(1, exampleEdit.Exit);
        Assert.Contains("Recomputed (1):", exampleEdit.Output, StringComparison.Ordinal);
        Assert.Contains("— edited example", exampleEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Reused (3):", exampleEdit.Output, StringComparison.Ordinal);
        Assert.Contains("— reused", exampleEdit.Output, StringComparison.Ordinal);

        var forcedFresh = RunIn(dir, "check", "--fresh", "--explain");
        Assert.Equal(1, forcedFresh.Exit);
        Assert.Contains("— forced fresh", forcedFresh.Output, StringComparison.Ordinal);

        // Restore and re-warm
        File.WriteAllText(shippingPath, originalShipping);
        Assert.Equal(0, RunIn(dir, "check").Exit);

        // 4. Dependency edit: changed Logic Hash with transitive dependency path
        var sharedPath = Path.Combine(dir, "Shared.trulic");
        var originalShared = File.ReadAllText(sharedPath);
        File.WriteAllText(sharedPath, originalShared.Replace("return 1000", "return 500", StringComparison.Ordinal));
        var depEdit = RunIn(dir, "check", "--explain");
        Assert.Equal(1, depEdit.Exit);
        Assert.Contains("changed Logic Hash (via Commerce.Shared.CapDiscount -> Commerce.Shipping.ShippingFee)", depEdit.Output, StringComparison.Ordinal);

        // Restore and re-warm
        File.WriteAllText(sharedPath, originalShared);
        Assert.Equal(0, RunIn(dir, "check").Exit);

        // 5. Configuration change: changed settings
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"verify":{"failOn":["failed","unverified","refused"]}}""");
        var cfgEdit = RunIn(dir, "check", "--explain");
        Assert.Equal(0, cfgEdit.Exit);
        Assert.Contains("changed settings (project configuration)", cfgEdit.Output, StringComparison.Ordinal);

        // 6. Toolchain version bump: new toolchain
        var snapPath = CheckSnapshotStore.SnapshotPath(dir);
        var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(snapPath))!;
        doc["ToolchainKey"] = JsonSerializer.SerializeToElement("0.4.0+0000000000000000");
        File.WriteAllText(snapPath, JsonSerializer.Serialize(doc));
        var upgrade = RunIn(dir, "check", "--explain");
        Assert.Equal(0, upgrade.Exit);
        Assert.Contains("— new toolchain", upgrade.Output, StringComparison.Ordinal);

        // 7. Corrupt snapshot: unknown reason
        File.WriteAllText(snapPath, "{not-valid-json");
        var unknown = RunIn(dir, "check", "--explain");
        Assert.Equal(0, unknown.Exit);
        Assert.Contains("unknown reason", unknown.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void CallersExplain_AttributesInvalidationToEditedDeclaration_NotUnchangedCallerRoot()
    {
        var dir = Path.Combine(_root, "callers-explain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "Helpers.trulic"), """
            module Commerce.Helpers

            pure Cap(amount: Integer): Integer {
              return amount > 1000 ? 1000 : amount
              verify "cap" { (100) == 100 }
            }
            """);
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        File.WriteAllText(shippingPath, """
            module Commerce.Shipping
            import Commerce.Helpers

            const FreeFrom: Integer = 5000

            pure Fee(subtotal: Integer, discount: Integer): Integer {
              let due = subtotal - Cap(discount)
              return due >= FreeFrom ? 0 : 490
              verify "fee" {
                (subtotal: 5000, discount: 0) == 0
              }
            }
            """);

        Assert.Equal(0, RunIn(dir, "check").Exit);

        // Edit only FreeFrom (Cap itself is unchanged).
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("= 5000", "= 5001", StringComparison.Ordinal));
        var res = RunIn(dir, "check", "Commerce.Helpers.Cap", "--callers", "--explain");
        Assert.Equal(1, res.Exit);
        Assert.Contains("changed Logic Hash (via Commerce.Shipping.FreeFrom -> Commerce.Shipping.Fee)", res.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("changed Logic Hash (via Commerce.Helpers.Cap -> Commerce.Shipping.Fee)", res.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Explain_SiblingRowsWithDistinctConstantDependencies_ReportPerRowPaths()
    {
        var dir = Path.Combine(_root, "row-deps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        var file = Path.Combine(dir, "Deps.trulic");
        File.WriteAllText(file, """
            module Demo.Deps

            const Alpha: Integer = 1
            const Beta: Integer = 2

            pure Echo(x: Integer): Integer {
              return x

              verify "rows" {
                (Alpha) == 1
                (Beta) == 2
              }
            }
            """);

        Assert.Equal(0, RunIn(dir, "check").Exit);

        File.WriteAllText(file, File.ReadAllText(file)
            .Replace("const Alpha: Integer = 1", "const Alpha: Integer = 10", StringComparison.Ordinal)
            .Replace("const Beta: Integer = 2", "const Beta: Integer = 20", StringComparison.Ordinal));

        var res = RunIn(dir, "check", "--explain");
        Assert.Equal(1, res.Exit);
        var recomputedLines = res.Output.Split('\n')
            .Where(l => l.Contains("— changed Logic Hash", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, recomputedLines.Length);
        Assert.Contains("via Demo.Deps.Alpha -> Demo.Deps.Echo", recomputedLines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Demo.Deps.Beta", recomputedLines[0], StringComparison.Ordinal);
        Assert.Contains("via Demo.Deps.Beta -> Demo.Deps.Echo", recomputedLines[1], StringComparison.Ordinal);
        Assert.DoesNotContain("Demo.Deps.Alpha", recomputedLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ProtectedRuleAndTaggedParameter_RedactLabelsAndValuesAcrossFreshReusedAndExplain()
    {
        var dir = Path.Combine(_root, "secret-unified-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        var file = Path.Combine(dir, "PinCheck.trulic");
        File.WriteAllText(file, """
            module Demo.Security

            tag Secret propagates redacts

            shape PinReq {
              @Secret
              Pin: Integer
            }

            pure CheckPin(req: PinReq): Boolean {
              return req.Pin == 987654

              verify "secret param block label" {
                (PinReq { Pin: 987654 }) == true
                (PinReq { Pin: 123456 }) == true
              }
            }

            @Secret
            pure CheckImpl(x: Integer): Boolean {
              return x == 654321

              verify "secret impl block label" {
                (654321) == true
                (111222) == true
              }
            }
            """);

        // Fresh failure run with --explain and --verbose
        var fresh = RunIn(dir, "check", "--explain", "--verbose");
        Assert.Equal(1, fresh.Exit);
        Assert.Contains("Fresh: 4 ran (2 passed, 2 failed)", fresh.Output, StringComparison.Ordinal);
        AssertRedacted(fresh.Output);

        // Reused failure run with --explain and --verbose must match fresh redaction (no verify block label or value leak)
        var reused = RunIn(dir, "check", "--explain", "--verbose");
        Assert.Equal(1, reused.Exit);
        Assert.Contains("Reused (4):", reused.Output, StringComparison.Ordinal);
        Assert.Contains("Reused: 4 current (2 passed, 2 failed)", reused.Output, StringComparison.Ordinal);
        AssertRedacted(reused.Output);

        // Snapshot JSON must not leak protected values either
        var snapshotJson = File.ReadAllText(CheckSnapshotStore.SnapshotPath(dir));
        Assert.DoesNotContain("987654", snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("123456", snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("654321", snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("111222", snapshotJson, StringComparison.Ordinal);

        static void AssertRedacted(string text)
        {
            Assert.DoesNotContain("987654", text, StringComparison.Ordinal);
            Assert.DoesNotContain("123456", text, StringComparison.Ordinal);
            Assert.DoesNotContain("654321", text, StringComparison.Ordinal);
            Assert.DoesNotContain("111222", text, StringComparison.Ordinal);
            Assert.DoesNotContain("secret param block label", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret_param_block_label", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret impl block label", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret_impl_block_label", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void MixedProtectedVerifyBlock_RedactsSiblingRowLabelAcrossFreshReusedAndFiltered()
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", "{}");
        WriteFile(dir, "SecretBlock.trulic", """
            module Demo.SecretBlock

            tag Secret propagates redacts

            @Secret
            const Pin: Integer = 987654

            pure Score(x: Integer): Integer {
              return x

              verify "Pin987654" {
                (Pin) == 987654
                (2) == 2
              }
            }
            """);

        var fresh = RunIn(dir, "check", "--explain", "--verbose");
        Assert.Equal(0, fresh.Exit);
        Assert.DoesNotContain("Pin987654", fresh.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", fresh.Output, StringComparison.Ordinal);

        var reused = RunIn(dir, "check", "--explain", "--verbose");
        Assert.Equal(0, reused.Exit);
        Assert.DoesNotContain("Pin987654", reused.Output, StringComparison.Ordinal);

        // Filtered to only the unprotected sibling row (line 13: "(2) == 2") must still redact the shared block label.
        var filtered = RunIn(dir, "check", "--line", "13", "--fresh", "--explain", "--verbose");
        Assert.Equal(0, filtered.Exit);
        Assert.DoesNotContain("Pin987654", filtered.Output, StringComparison.Ordinal);

        // Transition a cached unprotected block (with both passing and failing siblings) to protected:
        // reused siblings must be promoted to protected in output AND persisted into snapshot.json for later unchanged runs.
        var transitionDir = CreateTempDir();
        WriteFile(transitionDir, "trulic.json", "{}");
        var transitionPath = Path.Combine(transitionDir, "SecretBlock.trulic");
        File.WriteAllText(transitionPath, """
            module Demo.SecretBlock

            tag Secret propagates redacts

            @Secret
            const Pin: Integer = 987654

            pure Score(x: Integer): Integer {
              return x

              verify "Pin987654" {
                (3) == 3
                (2) == 2
                (4) == 5
              }
            }
            """);

        Assert.Equal(1, RunIn(transitionDir, "check").Exit);
        File.WriteAllText(transitionPath, File.ReadAllText(transitionPath).Replace("(3) == 3", "(Pin) == 987654"));

        var onEdit = RunIn(transitionDir, "check", "--explain", "--verbose");
        Assert.Equal(1, onEdit.Exit);
        Assert.DoesNotContain("Pin987654", onEdit.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", onEdit.Output, StringComparison.Ordinal);

        var afterUnchanged = RunIn(transitionDir, "check", "--explain", "--verbose");
        Assert.Equal(1, afterUnchanged.Exit);
        Assert.DoesNotContain("Pin987654", afterUnchanged.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", afterUnchanged.Output, StringComparison.Ordinal);

        File.WriteAllText(transitionPath, File.ReadAllText(transitionPath).Replace("(Pin) == 987654", "(3) == 3"));
        for (var i = 0; i < 2; i++)
        {
            var restored = RunIn(transitionDir, "check", "--explain", "--verbose");
            Assert.Equal(1, restored.Exit);
            Assert.Contains("Score_Pin987654_Case2 — reused", restored.Output, StringComparison.Ordinal);
            Assert.Contains("Score \"Pin987654\" row 3", restored.Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReusedUnverifiedRow_WithholdsTheDiagnosticOnlyWhileTheBlockIsProtected()
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", "{}");
        for (var i = 1; i <= 3; i++)
            WriteFile(dir, $"Other{i}.trulic", $"module Demo.Other{i}\nconst Value: Integer = {i}\n");
        const string source = """
            module Demo.Square

            tag Secret propagates redacts
            @Secret
            const Pin: Integer = 3

            pure Square(n: Integer): Integer {
              return n * n

              verify "squares" {
                (-5000000000) == 0
                (3) == 9
              }
            }
            """;
        WriteFile(dir, "Square.trulic", source);
        var warm = RunIn(dir, "check");
        Assert.Equal(1, warm.Exit);
        Assert.Contains("overflow", warm.Output, StringComparison.OrdinalIgnoreCase);

        WriteFile(dir, "Square.trulic", source.Replace("(3)", "(Pin)"));
        for (var i = 0; i < 2; i++)
        {
            var check = RunIn(dir, "check", "--explain");
            Assert.Equal(1, check.Exit);
            Assert.Contains("REUSED UNV", check.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("overflow", check.Output, StringComparison.OrdinalIgnoreCase);
            var row = Assert.Single(CheckSnapshotStore.Load(dir).Snapshot!.Entries.Values, e => e.State == VerificationState.Unverified);
            Assert.True(row.IsProtected);
            Assert.Null(row.Message);
            Assert.Null(row.Actual);
            Assert.Null(row.Expected);
            Assert.Null(row.Help);
        }

        WriteFile(dir, "Square.trulic", source);
        var restored = RunIn(dir, "check", "--explain");
        Assert.Equal(1, restored.Exit);
        Assert.Contains("overflow", restored.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Demo.Square.Square (example edited; 2 fresh)", restored.Output, StringComparison.Ordinal);
        Assert.Contains("Square_squares_Case1 — missing result (prior failure detail not cached)", restored.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangedTag_RefreshesProtectionFromPrintedFields(bool forceFresh)
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", "{}");
        const string tags = """
            module Demo.Tags
            tag Secret propagates redacts
            shape Locker {
              @Secret
              Pin: Integer
            }
            """;
        WriteFile(dir, "Tags.trulic", tags);
        WriteFile(dir, "Position.trulic", """
            module Demo.Costs
            shape Position { Pin: Integer, Code: Integer }
            pure Square(n: Integer): Position {
              return Position { Pin: n * n, Code: 1 }
              verify "display" {
                (2) == Position { Pin: 3, Code: 1 }
                (-5000000000) == Position { Pin: 0, Code: 1 }
              }
            }
            """);
        for (var i = 1; i <= 2; i++)
            WriteFile(dir, $"Other{i}.trulic", $"module Demo.Other{i}\nconst Value: Integer = {i}\n");

        void ExpectProtected()
        {
            var check = RunIn(dir, "check", "--explain");
            Assert.Equal(1, check.Exit);
            Assert.DoesNotContain("display", check.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("overflow", check.Output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Pin = ", check.Output, StringComparison.Ordinal);
        }

        ExpectProtected();
        WriteFile(dir, "Tags.trulic", tags.Replace("@Secret", ""));
        var restored = forceFresh ? RunIn(dir, "check", "--fresh") : RunIn(dir, "check");
        Assert.Equal(1, restored.Exit);
        Assert.Contains("Square \"display\" row 1", restored.Output, StringComparison.Ordinal);
        Assert.Contains("overflow", restored.Output, StringComparison.OrdinalIgnoreCase);
        WriteFile(dir, "Tags.trulic", tags);
        var filtered = RunIn(dir, "check", "--line", "7", "--explain");
        Assert.Equal(1, filtered.Exit);
        Assert.DoesNotContain("overflow", filtered.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("display", filtered.Output, StringComparison.Ordinal);
        ExpectProtected();

        (int Exit, string Output) CheckSibling(string field)
        {
            WriteFile(dir, "Tags.trulic", tags.Replace("Pin:", field + ":"));
            return forceFresh
                ? RunIn(dir, "check", "--line", "7", "--explain", "--fresh")
                : RunIn(dir, "check", "--line", "7", "--explain");
        }

        var stillProtected = CheckSibling("Code");
        Assert.Equal(1, stillProtected.Exit);
        Assert.DoesNotContain("display", stillProtected.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("overflow", stillProtected.Output, StringComparison.OrdinalIgnoreCase);
        var publicRow = CheckSibling("OtherPin");
        Assert.Equal(1, publicRow.Exit);
        Assert.Contains("Square_display_Case2", publicRow.Output, StringComparison.Ordinal);
        Assert.Contains("overflow", publicRow.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndirectTagEdit_ProtectsCachedFailureAndKeepsItCurrentAcrossComments(bool viaTrait)
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", "{}");
        const string tags = "module Demo.Tags\ntag Private propagates";
        WriteFile(dir, "Tags.trulic", viaTrait
            ? tags + " redacts\ntrait HasPin {\n  @Private\n  Pin: Integer\n}"
            : tags);
        const string locker = """
            module Demo.Locker
            import Demo.Tags { Private }
            shape Locker {
              @Private
              Pin: Integer
            }
            pure Check(n: Integer): Integer {
              return n
              verify "identity" { (1) == 1 }
            }
            """;
        WriteFile(dir, "Locker.trulic", viaTrait
            ? locker.Replace("import Demo.Tags { Private }", "").Replace("@Private", "")
            : locker);
        WriteFile(dir, "Other.trulic", "module Demo.Other\nconst Value: Integer = 1");
        WriteFile(dir, "Position.trulic", """
            module Demo.Costs
            shape Position { Pin: Integer }
            pure Square(n: Integer): Position {
              return Position { Pin: n * n }
              verify "display" { (2) == Position { Pin: 3 } }
            }
            """);
        var before = RunIn(dir, "check");
        Assert.Equal(1, before.Exit);
        Assert.Contains("actual   Position { Pin = 4 }", before.Output, StringComparison.Ordinal);

        if (viaTrait)
            WriteFile(dir, "Locker.trulic", locker.Replace("{ Private }", "{ HasPin }")
                .Replace("shape Locker {", "shape Locker : HasPin {").Replace("@Private", ""));
        else
            WriteFile(dir, "Tags.trulic", tags + " redacts");
        var hidden = RunIn(dir, "check", "--explain");
        Assert.Equal(1, hidden.Exit);
        Assert.Contains("actual   [redacted]", hidden.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("display", hidden.Output, StringComparison.Ordinal);
        Assert.Contains("result protection rechecked", hidden.Output, StringComparison.Ordinal);

        WriteFile(dir, "Other.trulic", "module Demo.Other\nconst Value: Integer = 1\n// note");
        var unchanged = RunIn(dir, "check", "--explain");
        Assert.Equal(1, unchanged.Exit);
        Assert.Contains("Fresh: 0 ran (0 passed)", unchanged.Output, StringComparison.Ordinal);
        Assert.Contains("actual   [redacted]", unchanged.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("display", unchanged.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PrintedFieldInArgument_UsesCurrentTagsOutsideTheEditedModule(bool editExample)
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", "{}");
        const string tags = """
            module Demo.Tags
            tag Secret propagates redacts
            shape Locker {
              @Secret
              Pin: Integer
            }
            """;
        const string source = """
            module Demo.Costs
            shape Position { Pin: Integer }
            pure Read(p: Position): Integer {
              return p.Pin
              verify "read" { (Position { Pin: 3 }) == 2 }
            }
            """;
        for (var i = 1; i <= 2; i++)
            WriteFile(dir, $"Other{i}.trulic", $"module Demo.Other{i}\nconst Value: Integer = {i}\n");
        WriteFile(dir, "Tags.trulic", editExample ? tags : tags.Replace("@Secret", ""));
        WriteFile(dir, "Position.trulic", editExample ? source.Replace("== 2", "== 3") : source);
        Assert.Equal(editExample ? 0 : 1, RunIn(dir, "check").Exit);

        WriteFile(dir, "Tags.trulic", tags);
        WriteFile(dir, "Position.trulic", source);
        var hidden = RunIn(dir, "check");
        Assert.Equal(1, hidden.Exit);
        Assert.Contains("Read \"read\" row 1 ([redacted])", hidden.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Pin = 3", hidden.Output, StringComparison.Ordinal);
        WriteFile(dir, "Tags.trulic", tags.Replace("@Secret", ""));
        var visible = RunIn(dir, "check");
        Assert.Equal(1, visible.Exit);
        Assert.Contains("Read \"read\" row 1 (p = Position { Pin = 3 })", visible.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void FilteredCheck_ProtectsTheResultAfterATagMovesFromAnArgument()
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", "{}");
        const string tags = """
            module Demo.Tags
            tag Secret propagates redacts
            shape Locker {
              @Secret
              Pin: Integer
            }
            """;
        WriteFile(dir, "Tags.trulic", tags);
        WriteFile(dir, "Position.trulic", """
            module Demo.Costs
            shape Position { Pin: Integer }
            shape Value { Code: Integer }
            pure Square(p: Position): Value {
              return Value { Code: p.Pin * p.Pin }
              verify "display" {
                (Position { Pin: 2 }) == Value { Code: 3 }
                (Position { Pin: -5000000000 }) == Value { Code: 0 }
              }
            }
            """);
        var before = RunIn(dir, "check");
        Assert.Equal(1, before.Exit);
        Assert.Contains("Square \"display\" row 1 ([redacted])", before.Output, StringComparison.Ordinal);
        Assert.Contains("overflow", before.Output, StringComparison.OrdinalIgnoreCase);

        WriteFile(dir, "Tags.trulic", tags.Replace("Pin:", "Code:"));
        var filtered = RunIn(dir, "check", "--line", "8", "--explain");
        Assert.Equal(1, filtered.Exit);
        Assert.Contains("Demo.Costs.Square (8,5)", filtered.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("display", filtered.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("overflow", filtered.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RuleSummary_ReportsTheChangedDependencyAcrossNewAndPartiallyCheckedRows()
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", "{}");
        const string source = """
            module Demo.Chain
            const Limit: Integer = 5
            pure Fee(x: Integer): Boolean {
              return x >= Limit
              verify "fee" {
                (10) == true
              }
            }
            """;
        WriteFile(dir, "Chain.trulic", source);
        Assert.Equal(0, RunIn(dir, "check").Exit);

        var twoRows = source.Replace("= 5", "= 6").Replace("(10) == true", "(10) == true\n    (2) == false");
        WriteFile(dir, "Chain.trulic", twoRows);
        const string headline = "Demo.Chain.Limit -> Demo.Chain.Fee (2 fresh)";
        var expanded = RunIn(dir, "check");
        Assert.Equal(0, expanded.Exit);
        Assert.Contains(headline, expanded.Output, StringComparison.Ordinal);

        var next = twoRows.Replace("= 6", "= 7");
        WriteFile(dir, "Chain.trulic", next);
        Assert.Equal(0, RunIn(dir, "check", "Fee", "--line", "6").Exit);
        WriteFile(dir, "Chain.trulic", next.Replace("(10)", "(11)"));
        var partial = RunIn(dir, "check", "--explain");
        Assert.Equal(0, partial.Exit);
        Assert.Contains(headline, partial.Output, StringComparison.Ordinal);
        Assert.Contains("Fee_fee_Case1 — edited example", partial.Output, StringComparison.Ordinal);
        Assert.Contains("Fee_fee_Case2 — changed Logic Hash (via Demo.Chain.Limit -> Demo.Chain.Fee)", partial.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildFreshCacheAndProtection_RecordsProtectionForOperationalResourceFailureWithoutCaching()
    {
        var source = Trulic.Verification.ParsedSource.Parse("Timeout.trulic", """
            module Demo.Timeout

            tag Secret propagates redacts

            shape PinReq {
              @Secret
              Pin: Integer
            }

            pure CheckPin(req: PinReq): Boolean {
              return req.Pin == 987654

              verify "secret timeout label" {
                (PinReq { Pin: 987654 }) == true
              }
            }
            """);
        Assert.NotNull(source.Module);
        var analysis = Trulic.Compiler.Analysis.SemanticAnalyzer.AnalyzeProject(
            [source.Module!], complete: true, config: null, modulePaths: ["Timeout.trulic"], configDirectory: null, projects: null);
        var boundModules = analysis.Hir;
        var graph = Trulic.Compiler.Analysis.LogicHasher.BuildBoundDeclarationGraph(boundModules);
        var descriptors = FocusedCheck.CollectOwnExamples(
            boundModules, [source.Module!], ["Timeout.trulic"],
            new HashSet<string>(StringComparer.Ordinal), graph.TargetHashes,
            out var ownExampleHashes);
        var desc = Assert.Single(descriptors);

        var operationalResult = new Trulic.Verification.VerificationResult(
            desc.EntryName, desc.SourceFile, desc.Line, desc.Column,
            Trulic.Verification.VerificationState.Unverified,
            Message: "simulated timeout",
            TargetFunction: desc.TargetFunction,
            Reason: Trulic.Verification.VerificationFailureReason.OperationalResourceFailure);
        var freshByKey = new Dictionary<string, Trulic.Verification.VerificationResult>(StringComparer.Ordinal)
        {
            [desc.EntryKey] = operationalResult,
        };
        var redaction = Trulic.Compiler.Docs.DocDiagnosticRedaction.ForBoundModules(boundModules);
        var protectedBlocks = CheckSnapshotStore.FindProtectedBlocks(descriptors, redaction, freshByKey, boundModules);

        var (freshCached, protectedFreshKeys) = FocusedCheck.BuildFreshCacheAndProtection(
            descriptors,
            freshByKey,
            new Dictionary<Trulic.Verification.VerificationResult, Trulic.Verification.FailedExample>(),
            new Dictionary<Trulic.Verification.VerificationResult, Trulic.Verification.VerificationResult>(),
            redaction,
            boundModules,
            protectedBlocks,
            graph,
            ownExampleHashes,
            new HashSet<string>(StringComparer.Ordinal));

        Assert.Contains(desc.EntryKey, protectedFreshKeys);
        Assert.DoesNotContain(desc.EntryKey, freshCached.Keys);
    }

    [Fact]
    public void ExternFailure_RedactsTaggedParameterBlockLabel()
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", """{"layout":"in-host"}""");
        WriteFile(dir, "Types.trulic", """
            module Demo.Types

            tag Secret propagates redacts

            shape PinReq {
              @Secret
              Pin: Integer
            }
            """);
        WriteFile(dir, "Timeout.trulic", """
            extern module Demo.Timeout impl "Timeout.impl.cs"
            import Demo.Types

            public extern CheckTimeout(req: PinReq): Boolean
              because "test timeout harness"
              verify "secret timeout label" {
                (PinReq { Pin: 987654 }) == true
              }
            """);
        WriteFile(dir, "Timeout.impl.cs", """
            using Demo.Types;

            namespace Demo.Timeout;

            public static partial class TimeoutFunctions
            {
                private static partial bool CheckTimeout__Impl(PinReq req) =>
                    throw new System.TimeoutException("simulated timeout");
            }
            """);

        var res = RunIn(dir, "check", "--explain", "--verbose");
        Assert.Equal(1, res.Exit);
        Assert.Contains("Fresh: 1 ran (0 passed, 1 failed)", res.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", res.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("secret timeout label", res.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret_timeout_label", res.Output, StringComparison.OrdinalIgnoreCase);

        File.AppendAllText(Path.Combine(dir, "Types.trulic"), "\n// comment\n");
        var edited = RunIn(dir, "check", "--explain");
        Assert.Equal(1, edited.Exit);
        Assert.Contains("— unknown reason (extern-dependent source changed)", edited.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatedNamedCheck_AttributesExampleEditAndSecondConstantEditAccurately()
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", "{}");
        WriteFile(dir, "Chain.trulic", """
            module Demo.Chain

            const Limit: Integer = 5
            const Alpha: Integer = 10
            const Beta: Integer = 20

            pure Middle(x: Integer): Boolean {
              return x >= Limit

              verify "middle" {
                (10) == true
              }
            }

            pure Fee(x: Integer): Integer {
              return Middle(x) ? 0 : 490

              verify "fee rows" {
                (5) == 0
                (2) == 490
              }
            }

            pure Sum(x: Integer): Integer {
              return x >= Alpha ? (x >= Beta ? 2 : 1) : 0

              verify "sum row" {
                (20) == 2
              }
            }
            """);

        // Warm full snapshot
        var warm = RunIn(dir, "check");
        Assert.True(warm.Exit == 0, warm.Output);

        // 1. Edit Limit, run narrow named check with --callers, then edit ONLY Fee's second row.
        var path = Path.Combine(dir, "Chain.trulic");
        File.WriteAllText(path, File.ReadAllText(path).Replace("const Limit: Integer = 5", "const Limit: Integer = 6"));
        var narrow1 = RunIn(dir, "check", "Limit", "--callers", "--explain");
        Assert.Equal(1, narrow1.Exit);
        Assert.Contains("changed Logic Hash (via Demo.Chain.Limit -> Demo.Chain.Middle -> Demo.Chain.Fee)", narrow1.Output, StringComparison.Ordinal);

        File.WriteAllText(path, File.ReadAllText(path).Replace("(2) == 490", "(3) == 490"));
        var rowEdit = RunIn(dir, "check", "Limit", "--callers", "--explain");
        Assert.Contains("Fee_fee_rows_Case2 — edited example", rowEdit.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Fee_fee_rows_Case2 — changed Logic Hash", rowEdit.Output, StringComparison.Ordinal);

        // Bare check after narrow run must also report edited example for Fee_fee_rows_Case1 when edited.
        File.WriteAllText(path, File.ReadAllText(path).Replace("(5) == 0", "(6) == 0"));
        var bareAfterNarrow = RunIn(dir, "check", "--explain");
        Assert.True(bareAfterNarrow.Exit == 0, bareAfterNarrow.Output);
        Assert.Contains("Scope: affected (1 rule(s), 2 example(s))", bareAfterNarrow.Output, StringComparison.Ordinal);
        Assert.Contains("Demo.Chain.Fee (example edited; 1 fresh, 1 reused)", bareAfterNarrow.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Demo.Chain.Limit ->", bareAfterNarrow.Output, StringComparison.Ordinal);
        Assert.Contains("Fee_fee_rows_Case1 — edited example", bareAfterNarrow.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Fee_fee_rows_Case1 — changed Logic Hash", bareAfterNarrow.Output, StringComparison.Ordinal);

        // 2. Edit Alpha -> narrow check Sum -> edit ONLY Beta -> narrow check Sum --explain must blame Beta, not Alpha.
        File.WriteAllText(path, File.ReadAllText(path).Replace("const Alpha: Integer = 10", "const Alpha: Integer = 11"));
        Assert.Equal(0, RunIn(dir, "check", "Sum").Exit);

        File.WriteAllText(path, File.ReadAllText(path).Replace("const Beta: Integer = 20", "const Beta: Integer = 21"));
        var secondConst = RunIn(dir, "check", "Sum", "--explain");
        Assert.Equal(1, secondConst.Exit);
        Assert.Contains("Sum_sum_row — changed Logic Hash (via Demo.Chain.Beta -> Demo.Chain.Sum)", secondConst.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("via Demo.Chain.Alpha", secondConst.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Explain_DoesNotClaimChangedLogicHash_ForReferencedExampleEarlierStepOrExternComment()
    {
        var dir = CreateTempDir();
        WriteFile(dir, "trulic.json", """{"layout":"in-host"}""");
        WriteFile(dir, "Models.trulic", """
            module Demo.Models

            shape Input {
              Amount: Integer

              example Small {
                Amount: 2
              }
            }

            pure IsSmall(i: Input): Boolean {
              return i.Amount <= 2

              verify "uses small" {
                (Input.Small) == true
              }
            }

            shape Zed {
              Amount: Integer

              example One {
                Amount: 2
              }
            }

            shape Alpha {
              Inner: Zed

              example Small {
                Inner: Zed.One
              }
            }

            pure IsAlphaSmall(a: Alpha): Boolean {
              return a.Inner.Amount <= 2

              verify "uses nested" {
                (Alpha.Small) == true
              }
            }

            pure Helper(x: Integer): Integer {
              return Fee(x)

              verify "helper" {
                (1) == 2
              }
            }

            pure Fee(x: Integer): Integer {
              return x >= 1 ? 2 : 0

              verify "via helper" {
                (Helper(1)) == 2
              }
            }

            union OrderStatus {
              Draft
              Paid
              Shipped
            }

            entity Order {
              Id: Uuid
              PaidAt: Option<Instant>
              Status: OrderStatus

              transitions on Status {
                using [Moment]

                init Draft
                Pay: Draft => Paid
                  with { PaidAt: Some(Moment) }
                Ship: Paid => Shipped

                verify "life" {
                  Pay(Order.Draft, Moment: "2026-03-01T12:00:00Z") is { Status: OrderStatus.Paid }
                  then Ship() is { Status: OrderStatus.Shipped }
                }
              }

              example Draft {
                Id: "00000000-0000-0000-0000-000000000001"
                PaidAt: None
                Status: OrderStatus.Draft
              }
            }
            """);
        WriteFile(dir, "HostMath.trulic", """
            extern module Demo.Math impl "HostMath.impl.cs"

            public extern AddOne(x: Integer): Integer
              because "test extern"
              verify "adds one" {
                (1) == 2
              }
            """);
        WriteFile(dir, "HostMath.impl.cs", """
            namespace Demo.Math;

            public static partial class MathFunctions
            {
                private static partial long AddOne__Impl(long x) => x + 1;
            }
            """);
        WriteFile(dir, "Unrelated.trulic", """
            module Demo.Unrelated

            const Unused: Integer = 1
            """);

        // Warm snapshot
        var warm = RunIn(dir, "check");
        Assert.True(warm.Exit == 0, warm.Output);

        // 1. Edit referenced example Input.Small only -> must NOT claim changed Logic Hash.
        var modelsPath = Path.Combine(dir, "Models.trulic");
        File.WriteAllText(modelsPath, File.ReadAllText(modelsPath).Replace("Amount: 2", "Amount: 3"));
        var exEdit = RunIn(dir, "check", "IsSmall", "--explain");
        Assert.Equal(1, exEdit.Exit);
        Assert.Contains("IsSmall_uses_small — edited example (referenced example Demo.Models.Input)", exEdit.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("IsSmall_uses_small — changed Logic Hash", exEdit.Output, StringComparison.Ordinal);
        File.WriteAllText(modelsPath, File.ReadAllText(modelsPath).Replace("Amount: 3", "Amount: 2"));
        Assert.Equal(0, RunIn(dir, "check").Exit);

        // 1b. Edit ONLY nested example Zed.One used inside Alpha.Small -> must blame Demo.Models.Zed, NOT Alpha.
        File.WriteAllText(modelsPath, File.ReadAllText(modelsPath).Replace("example One {\n    Amount: 2", "example One {\n    Amount: 5"));
        var nestedEdit = RunIn(dir, "check", "--explain");
        Assert.Contains("Demo.Models.Zed -> Demo.Models.IsAlphaSmall via example (1 fresh)", nestedEdit.Output, StringComparison.Ordinal);
        Assert.Equal(1, nestedEdit.Exit);
        Assert.Contains("IsAlphaSmall_uses_nested — edited example (referenced example Demo.Models.Zed)", nestedEdit.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("referenced example Demo.Models.Alpha", nestedEdit.Output, StringComparison.Ordinal);
        File.WriteAllText(modelsPath, File.ReadAllText(modelsPath).Replace("example One {\n    Amount: 5", "example One {\n    Amount: 2"));
        Assert.Equal(0, RunIn(dir, "check").Exit);

        File.WriteAllText(modelsPath, File.ReadAllText(modelsPath).Replace("000000000001", "000000000002"));
        var ownExample = RunIn(dir, "check", "--explain");
        Assert.Equal(0, ownExample.Exit);
        Assert.Contains("Demo.Models.Order (example edited;", ownExample.Output, StringComparison.Ordinal);
        Assert.Contains("edited example (referenced example Demo.Models.Order)", ownExample.Output, StringComparison.Ordinal);

        // 1c. Directly edit Fee when its verify row calls Helper (which calls Fee) -> must NOT emit self-cyclic path Fee -> Helper -> Fee.
        File.WriteAllText(modelsPath, File.ReadAllText(modelsPath).Replace("return x >= 1 ? 2 : 0", "return x >= 1 ? 3 : 0"));
        var directCycle = RunIn(dir, "check", "Fee", "--explain");
        Assert.Equal(1, directCycle.Exit);
        Assert.Contains("Fee_via_helper — changed Logic Hash", directCycle.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Fee_via_helper — changed Logic Hash (via ", directCycle.Output, StringComparison.Ordinal);
        File.WriteAllText(modelsPath, File.ReadAllText(modelsPath).Replace("return x >= 1 ? 3 : 0", "return x >= 1 ? 2 : 0"));
        Assert.Equal(0, RunIn(dir, "check").Exit);

        // 2. Edit step 1 of a chained transitions verify block -> step 2 must report edited example (earlier step), NOT changed Logic Hash.
        File.WriteAllText(modelsPath, File.ReadAllText(modelsPath).Replace("2026-03-01T12:00:00Z", "2026-03-02T12:00:00Z"));
        var stepEdit = RunIn(dir, "check", "Order", "--explain");
        Assert.Equal(0, stepEdit.Exit);
        Assert.Contains("Order_life_Case1 — edited example", stepEdit.Output, StringComparison.Ordinal);
        Assert.Contains("Order_life_Case2 — edited example (earlier step)", stepEdit.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Order_life_Case2 — changed Logic Hash", stepEdit.Output, StringComparison.Ordinal);

        // 3. Append a comment to an unrelated module -> extern row must report unknown reason, NOT changed Logic Hash.
        var unrelatedPath = Path.Combine(dir, "Unrelated.trulic");
        File.WriteAllText(unrelatedPath, File.ReadAllText(unrelatedPath) + "\n// harmless comment\n");
        var extEdit = RunIn(dir, "check", "--explain");
        Assert.Contains("Demo.Math.AddOne (rechecked; 1 fresh)", extEdit.Output, StringComparison.Ordinal);
        Assert.Equal(0, extEdit.Exit);
        Assert.Contains("AddOne_adds_one — unknown reason (extern-dependent source changed)", extEdit.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("AddOne_adds_one — changed Logic Hash", extEdit.Output, StringComparison.Ordinal);
    }

    private string CreateTempDir()
    {
        var dir = Path.Combine(_root, "check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteFile(string dir, string relativePath, string content) =>
        File.WriteAllText(Path.Combine(dir, relativePath), content);
}
