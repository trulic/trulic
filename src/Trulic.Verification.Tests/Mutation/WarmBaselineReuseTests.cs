using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// Warm baseline reuse, scoped target planning, and host C# content stamps for
/// live editor mutation (#1463). Every fixture is gated with
/// <see cref="SemanticAnalyzer.Analyze"/> before exercising the driver or
/// runner.
/// </summary>
public sealed class WarmBaselineReuseTests : IDisposable
{
    private readonly string _root;

    public WarmBaselineReuseTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-warm-baseline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private const string ActiveSource = """
        module Editor.Active

        pure Passes(n: Integer): Boolean
          verify "boundary" {
            (5) == false
            (20) == true
          }
        {
          return n > 12;
        }
        """;

    private const string CallerWeakSource = """
        module Editor.Caller

        import Editor.Active

        pure Calls(n: Integer): Boolean
          verify "through caller" {
            (20) == true
          }
        {
          return Passes(n);
        }
        """;

    private const string CallerStrongSource = """
        module Editor.Caller

        import Editor.Active

        pure Calls(n: Integer): Boolean
          verify "through caller" {
            (12) == false
          }
        {
          return Passes(n);
        }
        """;

    private const string UnrelatedSource = """
        module Editor.Unrelated

        pure Other(n: Integer): Integer
          verify "adds" {
            (1) == 2
          }
        {
          return n + 1;
        }
        """;

    private (string Path, ModuleDecl Module) ParseAndSave(string fileName, string source)
    {
        var path = Path.Combine(_root, fileName);
        File.WriteAllText(path, source);
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.Empty(diagnostics);
        Assert.NotNull(module);
        return (path, module);
    }

    private static void AssertAnalysisClean(IReadOnlyList<ModuleDecl> modules)
    {
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void WarmDriver_CapturesMutationBaseline_WithZeroSecondCompile_AndExactScope()
    {
        var active = ParseAndSave("Active.trulic", ActiveSource);
        var caller = ParseAndSave("Caller.trulic", CallerWeakSource);
        var unrelated = ParseAndSave("Unrelated.trulic", UnrelatedSource);
        AssertAnalysisClean([active.Module, caller.Module, unrelated.Module]);

        using var driver = IncrementalDriver.Create([active, caller, unrelated], configuredSeverities: null);

        // Warm the driver through the live verify path (one baseline compile).
        var warmRun = driver.ExecuteEntries(driver.ListEntries().Where(e => e.Kind == EntryKind.Verify));
        Assert.DoesNotContain(warmRun.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(1, driver.BaselineLoadCount);

        var runModules = new HashSet<string>(StringComparer.Ordinal) { "Editor.Active", "Editor.Caller" };
        var captured = driver.CaptureMutationBaseline(runModules, configDirectory: _root);

        // Zero second emit or compile when capturing from a warm driver.
        Assert.Equal(1, driver.BaselineLoadCount);
        Assert.Equal(1, captured.BaselineLoadCount);
        Assert.False(captured.DidCompileBaseline);
        Assert.Empty(captured.BaselineCompiledModules);
        Assert.True(captured.Baseline.IsOk, captured.Baseline.IsOk ? "" : captured.Baseline.Error.ToString());
        Assert.Equal(
            [
                "Editor.Active.Passes::Passes_boundary_Case1",
                "Editor.Active.Passes::Passes_boundary_Case2",
                "Editor.Caller.Calls::Calls_through_caller",
            ],
            captured.Baseline.Value.OracleRows
                .Select(r => $"{r.TargetFunction}::{r.EntryName}")
                .OrderBy(r => r, StringComparer.Ordinal)
                .ToArray());

        using var runner = new MutationRunner();
        var weakReport = runner.Run(
            captured.Baseline.Value,
            new MutationRunOptions
            {
                TargetFilter = t => string.Equals(t, "Editor.Active.Passes", StringComparison.Ordinal),
                IncludeProofTier = false,
                CheckEquivalence = false,
                MaxDegreeOfParallelism = 1,
            });

        var weakVariant = Assert.Single(weakReport.Variants);
        Assert.Equal("Editor.Active.Passes", weakVariant.Variant.TargetFqn);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, weakVariant.Outcome);

        // Edit the caller row without editing Editor.Active; warm driver compiles once
        // on ExecuteEntries and CaptureMutationBaseline reuses that assembly with zero extra load.
        var callerStrong = ParseAndSave("Caller.trulic", CallerStrongSource);
        AssertAnalysisClean([active.Module, callerStrong.Module, unrelated.Module]);
        driver.ApplyEdit(callerStrong.Path, callerStrong.Module);
        _ = driver.ExecuteEntries(driver.ListEntries().Where(e => e.Kind == EntryKind.Verify));
        Assert.Equal(2, driver.BaselineLoadCount);

        var strongCaptured = driver.CaptureMutationBaseline(runModules, configDirectory: _root);
        Assert.Equal(2, driver.BaselineLoadCount);
        Assert.Equal(2, strongCaptured.BaselineLoadCount);
        Assert.False(strongCaptured.DidCompileBaseline);
        Assert.True(strongCaptured.Baseline.IsOk);

        var strongReport = runner.Run(
            strongCaptured.Baseline.Value,
            new MutationRunOptions
            {
                TargetFilter = t => string.Equals(t, "Editor.Active.Passes", StringComparison.Ordinal),
                IncludeProofTier = false,
                CheckEquivalence = false,
                MaxDegreeOfParallelism = 1,
            });
        var strongVariant = Assert.Single(strongReport.Variants);
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, strongVariant.Outcome);
    }

    [Fact]
    public void Planner_ComputesExactPureScope_ExcludingUnrelatedModules()
    {
        var active = ParseAndSave("Active.trulic", ActiveSource);
        var caller = ParseAndSave("Caller.trulic", CallerWeakSource);
        var unrelated = ParseAndSave("Unrelated.trulic", UnrelatedSource);
        var analysis = SemanticAnalyzer.Analyze([active.Module, caller.Module, unrelated.Module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

        var dirty = new HashSet<string>(StringComparer.Ordinal) { "Editor.Active.Passes", "Editor.Caller.Calls" };
        var planned = LiveMutationPlanner.Plan(
            analysis.Modules,
            [active.Path, caller.Path, unrelated.Path],
            _root,
            dirty,
            editedModuleName: "Editor.Active");

        Assert.Equal(2, planned.Count);
        var activePlan = Assert.Single(planned, p => p.TargetFqn == "Editor.Active.Passes");
        Assert.True(activePlan.InEditedFile);
        Assert.False(activePlan.HasHostCode);
        Assert.Equal(["Editor.Active", "Editor.Caller"], activePlan.RunModuleNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());

        var callerPlan = Assert.Single(planned, p => p.TargetFqn == "Editor.Caller.Calls");
        Assert.False(callerPlan.InEditedFile);
        Assert.False(callerPlan.HasHostCode);
        Assert.Equal(["Editor.Active", "Editor.Caller"], callerPlan.RunModuleNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void HostSourceStamps_InvalidateWarmDriver_EvenWithinSameTimestampTick_AndResolveFileUri()
    {
        var active = ParseAndSave("Active.trulic", ActiveSource);
        var hostImplPath = Path.Combine(_root, "Host.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckThroughHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """);
        var pinnedWriteTime = File.GetLastWriteTimeUtc(hostImplPath);

        const string hostSource = """
            extern module Editor.Host impl "Host.impl.cs"

            public extern CheckThroughHost(n: Integer): Boolean
              because "delegates to pure Trulic function"
              verify "host boundary" {
                (12) == false
              }
            """;
        var host = ParseAndSave("Host.trulic", hostSource);
        AssertAnalysisClean([active.Module, host.Module]);

        // Use file:// URIs as the LSP does to confirm ResolveSourcePath works end to end.
        var activeUri = new Uri(active.Path).AbsoluteUri;
        var hostUri = new Uri(host.Path).AbsoluteUri;
        Assert.Equal(Path.GetFullPath(host.Path), VerificationPipeline.ResolveSourcePath(hostUri));

        using var driver = IncrementalDriver.Create(
            [(activeUri, active.Module), (hostUri, host.Module)],
            configuredSeverities: null);

        var run1 = driver.ExecuteEntries(driver.ListEntries().Where(e => e.Kind == EntryKind.Verify));
        Assert.DoesNotContain(run1.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(1, driver.BaselineLoadCount);

        var beforeStamps = HostSourceStamps.ComputeForPaths([hostImplPath]);

        // Overwrite host C# content while pinning LastWriteTimeUtc to the exact same tick.
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool CheckThroughHost__Impl(long n) => !Editor.Active.ActiveFunctions.Passes(n);
            }
            """);
        File.SetLastWriteTimeUtc(hostImplPath, pinnedWriteTime);

        Assert.False(HostSourceStamps.MatchesOnDisk(beforeStamps));

        // CaptureMutationBaseline must detect the content change and reload (load count -> 2).
        var captured = driver.CaptureMutationBaseline(null, configDirectory: _root);
        Assert.Equal(2, driver.BaselineLoadCount);
        Assert.True(captured.DidCompileBaseline);
        Assert.True(captured.Baseline.IsOk, captured.Baseline.IsOk ? "" : string.Join("; ", captured.Baseline.Error.Offenders));
        Assert.Contains("Editor.Host.CheckThroughHost", captured.Baseline.Value.SkippedDeclarations);

        // Planner detects Editor.Active.Passes as affected by the host impl file change even without a Trulic import.
        var affected = LiveMutationPlanner.AffectedByHostChanges(
            [active.Module, host.Module],
            [activeUri, hostUri],
            _root,
            new HashSet<string>(StringComparer.Ordinal) { hostImplPath });
        Assert.Contains("Editor.Active.Passes", affected);
        Assert.Contains("Editor.Host.CheckThroughHost", affected);
    }

    [Fact]
    public void HostCallEdges_DisabledByDefault_AndScopedToCallingImplMethod_IncludingDelegates()
    {
        var active = ParseAndSave("Active.trulic", ActiveSource);
        var hostImplPath = Path.Combine(_root, "ScopedHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            using System;

            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private sealed class DelegateHolder
                {
                    public Func<long, bool> Fn = n => n > 0;
                    public Func<long, bool> PeerFn = n => n > 0;
                    public DelegateHolder() { }
                    public DelegateHolder(DelegateHolder other) { other.PeerFn = Editor.Active.ActiveFunctions.Passes; }
                    public void Init() => Fn = Editor.Active.ActiveFunctions.Passes;
                }

                private static readonly Func<long, bool> _passesDelegate = Editor.Active.ActiveFunctions.Passes;
                private static readonly Func<long, bool> _ctorDelegate;
                private static readonly Func<long, bool> _shadowedDelegate = n => n > 0;
                private static readonly DelegateHolder _holder = CreateHolder();

                static HostFunctions()
                {
                    _ctorDelegate = Editor.Active.ActiveFunctions.Passes;
                    Func<long, bool> _shadowedDelegate;
                    _shadowedDelegate = Editor.Active.ActiveFunctions.Passes;
                    _ = _shadowedDelegate(12);
                }

                private static DelegateHolder CreateHolder()
                {
                    var h = new DelegateHolder();
                    h.Init();
                    _ = new DelegateHolder(h);
                    return h;
                }

                private static partial bool CheckViaHost__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
                private static partial bool CheckViaDelegate__Impl(long n) => _passesDelegate(n);
                private static partial bool CheckViaCtorDelegate__Impl(long n) => _ctorDelegate(n);
                private static partial bool CheckViaInitDelegate__Impl(long n) => _holder.Fn(n);
                private static partial bool CheckViaPeerDelegate__Impl(long n) => _holder.PeerFn(n);
                private static partial bool CheckViaShadowedLocal__Impl(long n) => _shadowedDelegate(n);
                private static partial bool UnrelatedHost__Impl(long n) => n > 0;
            }
            """);
        const string hostSource = """
            extern module Editor.Host impl "ScopedHost.impl.cs"

            public extern CheckViaHost(n: Integer): Boolean
              because "delegates directly to Passes"
              verify "host boundary" {
                (12) == false
              }

            public extern CheckViaDelegate(n: Integer): Boolean
              because "delegates through a static Func field to Passes"
              verify "delegate boundary" {
                (12) == false
              }

            public extern CheckViaCtorDelegate(n: Integer): Boolean
              because "delegates through a static constructor assigned Func field to Passes"
              verify "ctor delegate boundary" {
                (12) == false
              }

            public extern CheckViaInitDelegate(n: Integer): Boolean
              because "delegates through a helper-method assigned Func field to Passes"
              verify "init delegate boundary" {
                (12) == false
              }

            public extern CheckViaPeerDelegate(n: Integer): Boolean
              because "delegates through a peer parameter constructor assignment to Passes"
              verify "peer delegate boundary" {
                (12) == false
              }

            public extern CheckViaShadowedLocal(n: Integer): Boolean
              because "field is independent even when a constructor local shadows its name"
              verify "shadowed local row" {
                (1) == true
              }

            public extern UnrelatedHost(n: Integer): Boolean
              because "independent host check"
              verify "unrelated host row" {
                (1) == true
              }
            """;
        var host = ParseAndSave("ScopedHost.trulic", hostSource);
        AssertAnalysisClean([active.Module, host.Module]);

        using var driver = IncrementalDriver.Create([active, host], configuredSeverities: null);
        var captured = driver.CaptureMutationBaseline(null, configDirectory: _root);
        Assert.True(captured.Baseline.IsOk, captured.Baseline.IsOk ? "" : string.Join("; ", captured.Baseline.Error.Offenders));

        using var runner = new MutationRunner();

        // Default (build mode): IncludeHostCallEdges is false, so build semantics stay untouched.
        var buildReport = runner.Run(
            captured.Baseline.Value,
            new MutationRunOptions
            {
                TargetFilter = t => t == "Editor.Active.Passes",
                IncludeProofTier = false,
                CheckEquivalence = false,
                MaxDegreeOfParallelism = 1,
            });
        Assert.Equal(MutationVariantOutcome.Indistinguishable, Assert.Single(buildReport.Variants).Outcome);
        Assert.DoesNotContain(buildReport.ExecutedRows, r => r.StartsWith("Editor.Host.", StringComparison.Ordinal));

        // Live editor mode: IncludeHostCallEdges is true, scoped strictly to direct and unshadowed delegate callers.
        var liveReport = runner.Run(
            captured.Baseline.Value,
            new MutationRunOptions
            {
                TargetFilter = t => t == "Editor.Active.Passes",
                IncludeProofTier = false,
                CheckEquivalence = false,
                IncludeHostCallEdges = true,
                MaxDegreeOfParallelism = 1,
            });
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, Assert.Single(liveReport.Variants).Outcome);
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaHost::", StringComparison.Ordinal));
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaDelegate::", StringComparison.Ordinal));
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaCtorDelegate::", StringComparison.Ordinal));
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaInitDelegate::", StringComparison.Ordinal));
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaPeerDelegate::", StringComparison.Ordinal));
        Assert.DoesNotContain(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaShadowedLocal::", StringComparison.Ordinal));
        Assert.DoesNotContain(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.UnrelatedHost::", StringComparison.Ordinal));
    }

    [Fact]
    public void HostCallEdges_CoversConstructorsPartialFilesGuardsAndSwitchArms()
    {
        var active = ParseAndSave("Active.trulic", ActiveSource);
        var partAPath = Path.Combine(_root, "PartialHostA.impl.cs");
        var partBPath = Path.Combine(_root, "PartialHostB.impl.cs");

        File.WriteAllText(partAPath, """
            using System;

            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private sealed class Probe
                {
                    public bool Ok { get; }
                    public Probe(long n)
                    {
                        var ok = Editor.Active.ActiveFunctions.Passes(n);
                        Ok = ok;
                    }
                }

                private static readonly Func<long, bool> _partialDelegate;
                private static readonly Func<long, bool> _guardedDelegate;
                private static readonly Func<long, bool> _switchDelegate;

                private static partial bool CheckViaProbeCtor__Impl(long n) => new Probe(n).Ok;
                private static partial bool CheckViaPartialDelegate__Impl(long n) => _partialDelegate(n);
                private static partial bool CheckViaGuardedDelegate__Impl(long n) => _guardedDelegate(n);
                private static partial bool CheckViaSwitchDelegate__Impl(long n) => _switchDelegate(n);
                private static partial bool UnrelatedHost__Impl(long n) => n > 0;
            }
            """);

        File.WriteAllText(partBPath, """
            using System;

            namespace Editor.Host;

            public static partial class HostFunctions
            {
                static HostFunctions()
                {
                    _partialDelegate = Editor.Active.ActiveFunctions.Passes;

                    if (Editor.Active.ActiveFunctions.Passes(12))
                        _guardedDelegate = _ => true;
                    else
                        _guardedDelegate = _ => false;

                    _ = 0 switch { var _switchDelegate => _switchDelegate };
                    _switchDelegate = Editor.Active.ActiveFunctions.Passes;
                }
            }
            """);

        const string hostSource = """
            extern module Editor.Host impl "PartialHostA.impl.cs", "PartialHostB.impl.cs"

            public extern CheckViaProbeCtor(n: Integer): Boolean
              because "delegates through an instance constructor body"
              verify "probe ctor boundary" {
                (12) == false
              }

            public extern CheckViaPartialDelegate(n: Integer): Boolean
              because "delegates through a partial-class field assigned in another impl file"
              verify "partial delegate boundary" {
                (12) == false
              }

            public extern CheckViaGuardedDelegate(n: Integer): Boolean
              because "chooses delegate under a guard calling Passes"
              verify "guarded delegate boundary" {
                (12) == false
              }

            public extern CheckViaSwitchDelegate(n: Integer): Boolean
              because "assigns field after a switch-arm variable of the same name"
              verify "switch arm boundary" {
                (12) == false
              }

            public extern UnrelatedHost(n: Integer): Boolean
              because "independent host check"
              verify "unrelated host row" {
                (1) == true
              }
            """;

        var host = ParseAndSave("PartialHost.trulic", hostSource);
        AssertAnalysisClean([active.Module, host.Module]);

        using var driver = IncrementalDriver.Create([active, host], configuredSeverities: null);
        var captured = driver.CaptureMutationBaseline(null, configDirectory: _root);
        Assert.True(captured.Baseline.IsOk, captured.Baseline.IsOk ? "" : string.Join("; ", captured.Baseline.Error.Offenders));

        using var runner = new MutationRunner();
        var liveReport = runner.Run(
            captured.Baseline.Value,
            new MutationRunOptions
            {
                TargetFilter = t => t == "Editor.Active.Passes",
                IncludeProofTier = false,
                CheckEquivalence = false,
                IncludeHostCallEdges = true,
                MaxDegreeOfParallelism = 1,
            });
        Assert.Equal(MutationVariantOutcome.DistinguishedByRowFailure, Assert.Single(liveReport.Variants).Outcome);
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaProbeCtor::", StringComparison.Ordinal));
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaPartialDelegate::", StringComparison.Ordinal));
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaGuardedDelegate::", StringComparison.Ordinal));
        Assert.Contains(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.CheckViaSwitchDelegate::", StringComparison.Ordinal));
        Assert.DoesNotContain(liveReport.ExecutedRows, r => r.StartsWith("Editor.Host.UnrelatedHost::", StringComparison.Ordinal));
    }

    [Fact]
    public void TryAcquireWarmMutationBaselineLease_ReturnsNullWithoutCompilingWhenColdOrStale()
    {
        var active = ParseAndSave("Active.trulic", ActiveSource);
        var hostImplPath = Path.Combine(_root, "WarmLeaseHost.impl.cs");
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool Check__Impl(long n) => Editor.Active.ActiveFunctions.Passes(n);
            }
            """);
        const string hostSource = """
            extern module Editor.Host impl "WarmLeaseHost.impl.cs"

            public extern Check(n: Integer): Boolean
              because "delegates to Passes"
              verify "boundary" {
                (12) == false
              }
            """;
        var host = ParseAndSave("WarmLeaseHost.trulic", hostSource);
        AssertAnalysisClean([active.Module, host.Module]);

        using var driver = IncrementalDriver.Create([active, host], configuredSeverities: null);

        // Cold driver: TryAcquireWarmMutationBaselineLease returns null without compiling.
        Assert.Null(driver.TryAcquireWarmMutationBaselineLease(null, configDirectory: _root));
        Assert.Equal(0, driver.BaselineLoadCount);

        // Warm the driver once via ordinary row execution.
        _ = driver.ExecuteEntries(driver.ListEntries().Where(e => e.Kind == EntryKind.Verify));
        Assert.Equal(1, driver.BaselineLoadCount);

        // Warm and current: lease succeeds with zero additional compile.
        using (var warmLease = driver.TryAcquireWarmMutationBaselineLease(null, configDirectory: _root))
        {
            Assert.NotNull(warmLease);
            var baseline = warmLease.Execute();
            Assert.True(baseline.Baseline.IsOk);
            Assert.False(baseline.DidCompileBaseline);
        }
        Assert.Equal(1, driver.BaselineLoadCount);

        // Host impl edit makes the warm stage stale: TryAcquire returns null without reloading.
        File.WriteAllText(hostImplPath, """
            namespace Editor.Host;

            public static partial class HostFunctions
            {
                private static partial bool Check__Impl(long n) => !Editor.Active.ActiveFunctions.Passes(n);
            }
            """);
        Assert.Null(driver.TryAcquireWarmMutationBaselineLease(null, configDirectory: _root));
        Assert.Equal(1, driver.BaselineLoadCount);
    }
}
