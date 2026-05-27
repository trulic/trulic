using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;
using DiagSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Closes the gap left by <see cref="CodegenSnapshotCompilationTests"/>: that
/// suite proves the xUnit code generated from <c>verify</c> blocks
/// <em>compiles</em>, but never runs it. Here the generated <c>[Fact]</c>
/// methods are compiled, loaded into the process, and actually executed — so a
/// verify block that compiles yet fails at runtime is caught. The negative
/// case below deliberately ships a false verify block and asserts its
/// generated test is observed to fail, proving this suite can detect spec
/// drift rather than only producing a green no-op.
/// </summary>
public class GeneratedTestExecutionTests
{
    private static readonly string ExamplesDir =
        Path.Combine(AppContext.BaseDirectory, "examples");

    private static readonly string StdlibDir =
        Path.Combine(AppContext.BaseDirectory, "stdlib");

    private readonly record struct GeneratedTestRun(string DisplayName, Exception? Failure)
    {
        public bool Passed => Failure is null;
    }

    // -----------------------------------------------------------------
    // Explicit happy/negative paths — the core proof that generated
    // tests are executed and their results analysed.
    // -----------------------------------------------------------------

    [Fact]
    public void GeneratedTests_FromPassingVerifyBlocks_Execute_AndPass()
    {
        var module = TrulicParser.Parse("""
            module Test.GeneratedPass

            pure Add(a: Integer, b: Integer): Integer
              verify "sums its operands" {
                (17, 25) == 42
              }
              verify "handles zero" {
                (0, 0) == 0
              }
            {
              return a + b;
            }
            """);

        var (assembly, generatedTestCount) = CompileGeneratedTests(module, []);
        Assert.Equal(2, generatedTestCount);

        var runs = RunGeneratedTests(assembly);
        Assert.Equal(2, runs.Count);
        var failures = runs.Where(r => !r.Passed).ToList();
        Assert.True(failures.Count == 0,
            "Generated tests for true verify blocks were reported as failing:\n"
            + FormatFailures(failures));
    }

    [Fact]
    public void GeneratedTests_FromFailingVerifyBlock_Execute_AndAreReportedAsFailures()
    {
        // The verify block parses, passes semantic analysis, and emits
        // compilable xUnit code — but its claim is false: Add(2, 2) is 4,
        // not 99. If the execution + analysis path works, the generated
        // test MUST be observed to fail. Without this assertion the suite
        // could pass simply because nothing is ever run.
        var module = TrulicParser.Parse("""
            module Test.GeneratedFail

            pure Add(a: Integer, b: Integer): Integer
              verify "deliberately false claim" {
                (2, 2) == 99
              }
            {
              return a + b;
            }
            """);

        var (assembly, generatedTestCount) = CompileGeneratedTests(module, []);
        Assert.Equal(1, generatedTestCount);

        var run = Assert.Single(RunGeneratedTests(assembly));
        Assert.False(run.Passed,
            "The generated test for a false verify block was reported as passing — "
            + "the execution path cannot detect spec drift.");
        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(run.Failure);
    }

    [Fact]
    public void GeneratedTest_FractionalResult_MatchingExpectation_Passes()
    {
        // Real division yields a fractional Decimal (7 / 2 = 3.5). The
        // generated equality assertion must compare with full precision.
        var module = TrulicParser.Parse("""
            module Test.GeneratedFraction

            pure Half(n: Integer): Decimal
              verify "halving yields a fractional result" {
                (7) == 3.5
              }
            {
              return n / 2;
            }
            """);

        var (assembly, generatedTestCount) = CompileGeneratedTests(module, []);
        Assert.Equal(1, generatedTestCount);

        var run = Assert.Single(RunGeneratedTests(assembly));
        Assert.True(run.Passed,
            "The generated test for a true fractional verify block was reported "
            + "as failing:\n" + FormatFailures(run.Passed ? [] : [run]));
    }

    [Fact]
    public void GeneratedTest_FractionalResult_TruncatedIntegerExpectation_IsReportedAsFailure()
    {
        // Regression guard for the EmitEqual truncation bug. Half(7) is 3.5,
        // not 3. If the generated assertion cast the Decimal result to int
        // before comparing — `(int)3.5 == (int)3` — this false verify block
        // would wrongly pass. The generated test MUST be observed to fail,
        // proving the integer expectation is not silently truncating the
        // fractional actual. A purely text-based emitter test cannot catch
        // this; only executing the generated assertion does.
        var module = TrulicParser.Parse("""
            module Test.GeneratedFractionDrift

            pure Half(n: Integer): Decimal
              verify "integer expectation must not silently truncate" {
                (7) == 3
              }
            {
              return n / 2;
            }
            """);

        var (assembly, generatedTestCount) = CompileGeneratedTests(module, []);
        Assert.Equal(1, generatedTestCount);

        var run = Assert.Single(RunGeneratedTests(assembly));
        Assert.False(run.Passed,
            "Half(7) is 3.5, not 3 — the generated test for this false verify "
            + "block was reported as passing, so the Decimal result is being "
            + "truncated to int before comparison.");
        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(run.Failure);
    }

    // -----------------------------------------------------------------
    // Transition verify blocks — a `verify` section inside a transitions
    // block generates xUnit tests that invoke the emitted state machine.
    // -----------------------------------------------------------------

    private const string TransitionVerifySpec = """
        module Test.GeneratedTransition

        union Light {
          Red
          Green
        }

        shape Signal {
          State: Light

          transitions on State {
            Go() {
              Red => Green
            }

            verify "Go advances Red to Green" {
              Go(Signal.Resting) == Signal.Resting with { State: Light.Green }
            }
            verify "Go is rejected from Green" {
              Go(Signal.Active) rejects "Invalid state transition"
            }
          }

          example Resting {
            State: Light.Red
          }

          example Active {
            State: Light.Green
          }
        }
        """;

    [Fact]
    public void GeneratedTransitionVerify_PassingCases_Execute_AndPass()
    {
        var module = TrulicParser.Parse(TransitionVerifySpec);
        var (assembly, generatedTestCount) = CompileGeneratedTests(module, []);
        Assert.Equal(2, generatedTestCount);

        var runs = RunGeneratedTests(assembly);
        var failures = runs.Where(r => !r.Passed).ToList();
        Assert.True(failures.Count == 0,
            "Generated transition verify tests were reported as failing:\n"
            + FormatFailures(failures));
    }

    [Fact]
    public void GeneratedTransitionVerify_FalseClaim_IsReportedAsFailure()
    {
        // `Go` moves Red to Green; this verify block falsely claims the
        // result stays Red. The generated transition test MUST be observed
        // to fail — proving it executes the emitted state machine rather
        // than trivially passing.
        var module = TrulicParser.Parse("""
            module Test.GeneratedTransitionDrift

            union Light {
              Red
              Green
            }

            shape Signal {
              State: Light

              transitions on State {
                Go() {
                  Red => Green
                }

                verify "deliberately false claim" {
                  Go(Signal.Resting) == Signal.Resting with { State: Light.Red }
                }
              }

              example Resting {
                State: Light.Red
              }
            }
            """);

        var (assembly, generatedTestCount) = CompileGeneratedTests(module, []);
        Assert.Equal(1, generatedTestCount);

        var run = Assert.Single(RunGeneratedTests(assembly));
        Assert.False(run.Passed,
            "The generated test for a false transition verify block was reported "
            + "as passing — the transition execution path cannot detect spec drift.");
        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(run.Failure);
    }

    // -----------------------------------------------------------------
    // Projection verify blocks — a `verify` section inside a projection
    // generates xUnit tests that fold an event list through the reducer.
    // -----------------------------------------------------------------

    private const string ProjectionVerifySpec = """
        module Test.GeneratedProjection

        union CountEvent {
          Incremented(By: Integer)
          Reset
        }

        shape Counter {
          Total: Integer
        }

        projection Counter handles CountEvent {
          init {
            Total: 0,
          }

          when Incremented(evt) {
            return state with { Total: state.Total + evt.By };
          }

          when Reset(evt) {
            return state with { Total: 0 };
          }

          verify "accumulates increments" {
            [ CountEvent.Incremented { By: 5 }, CountEvent.Incremented { By: 3 } ]
              is { Total: 8 }
          }
          verify "reset clears the running total" {
            [ CountEvent.Incremented { By: 9 }, CountEvent.Reset ]
              is { Total: 0 }
          }
        }
        """;

    [Fact]
    public void GeneratedProjectionVerify_PassingCases_Execute_AndPass()
    {
        var module = TrulicParser.Parse(ProjectionVerifySpec);
        var (assembly, generatedTestCount) = CompileGeneratedTests(module, []);
        Assert.Equal(2, generatedTestCount);

        var runs = RunGeneratedTests(assembly);
        var failures = runs.Where(r => !r.Passed).ToList();
        Assert.True(failures.Count == 0,
            "Generated projection verify tests were reported as failing:\n"
            + FormatFailures(failures));
    }

    [Fact]
    public void GeneratedProjectionVerify_FalseClaim_IsReportedAsFailure()
    {
        // Folding two increments of 5 and 3 yields 8, not 99. The generated
        // projection test MUST be observed to fail — proving it executes the
        // reducer rather than trivially passing.
        var module = TrulicParser.Parse("""
            module Test.GeneratedProjectionDrift

            union CountEvent {
              Incremented(By: Integer)
              Reset
            }

            shape Counter {
              Total: Integer
            }

            projection Counter handles CountEvent {
              init {
                Total: 0,
              }

              when Incremented(evt) {
                return state with { Total: state.Total + evt.By };
              }

              when Reset(evt) {
                return state;
              }

              verify "deliberately false claim" {
                [ CountEvent.Incremented { By: 5 }, CountEvent.Incremented { By: 3 } ]
                  is { Total: 99 }
              }
            }
            """);

        var (assembly, generatedTestCount) = CompileGeneratedTests(module, []);
        Assert.Equal(1, generatedTestCount);

        var run = Assert.Single(RunGeneratedTests(assembly));
        Assert.False(run.Passed,
            "The generated test for a false projection verify block was reported "
            + "as passing — the reducer execution path cannot detect spec drift.");
        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(run.Failure);
    }

    // -----------------------------------------------------------------
    // Breadth — verify blocks in the real examples/ and stdlib/ specs
    // are generated, executed, and required to pass.
    // -----------------------------------------------------------------

    /// <summary>
    /// Single-module example/stdlib specs with verify blocks. Their emitted
    /// C# compiles standalone, so their generated tests can be executed.
    /// </summary>
    public static IEnumerable<object[]> SelfContainedVerifyBearingSources()
    {
        yield return Row("examples/Shared.trulic");
        yield return Row("stdlib/Money.trulic");
    }

    /// <summary>
    /// Multi-module example specs with verify blocks whose emitted cross-module
    /// C# compiles, so their generated tests can be executed.
    /// </summary>
    public static IEnumerable<object[]> MultiModuleVerifyBearingSources()
    {
        yield return Row("examples/FunctionImports.trulic", "examples/Shared.trulic");
    }

    /// <summary>
    /// Multi-module example specs still blocked: their emitted C# does not
    /// compile because of codegen defects unrelated to #255 (tracked in #258).
    /// Listed here so the coverage guard accounts for them; executed by the
    /// skipped theory below, which becomes live once #258 is fixed.
    /// </summary>
    public static IEnumerable<object[]> BlockedMultiModuleVerifyBearingSources()
    {
        yield return Row("examples/Core.trulic", "examples/Shared.trulic");
        yield return Row("examples/EventsAndProjections.trulic", "examples/Shared.trulic");
        yield return Row("examples/AdvancedPatterns.trulic", "examples/Shared.trulic");
        yield return Row("examples/Governance.trulic", "examples/Shared.trulic");
    }

    private static object[] Row(string target, params string[] dependencies) =>
        [target, dependencies];

    [Theory]
    [MemberData(nameof(SelfContainedVerifyBearingSources))]
    public void GeneratedTests_FromSelfContainedExampleVerifyBlocks_AllPass(
        string targetRelativePath, string[] dependencyRelativePaths)
        => AssertGeneratedTestsPass(targetRelativePath, dependencyRelativePaths);

    [Theory]
    [MemberData(nameof(MultiModuleVerifyBearingSources))]
    public void GeneratedTests_FromMultiModuleExampleVerifyBlocks_AllPass(
        string targetRelativePath, string[] dependencyRelativePaths)
        => AssertGeneratedTestsPass(targetRelativePath, dependencyRelativePaths);

    [Theory]
    [MemberData(nameof(BlockedMultiModuleVerifyBearingSources))]
    public void GeneratedTests_FromBlockedMultiModuleExampleVerifyBlocks_AllPass(
        string targetRelativePath, string[] dependencyRelativePaths)
        => AssertGeneratedTestsPass(targetRelativePath, dependencyRelativePaths);

    private static void AssertGeneratedTestsPass(
        string targetRelativePath, string[] dependencyRelativePaths)
    {
        var target = ParseFile(targetRelativePath);
        var dependencies = dependencyRelativePaths.Select(ParseFile).ToList();

        var (assembly, generatedTestCount) = CompileGeneratedTests(target, dependencies);

        Assert.True(generatedTestCount > 0,
            $"'{targetRelativePath}' has verify blocks but produced no generated tests — "
            + "the test generator emitted nothing, which would make this a green no-op.");

        var runs = RunGeneratedTests(assembly);
        var failures = runs.Where(r => !r.Passed).ToList();
        Assert.True(failures.Count == 0,
            $"{failures.Count} of {runs.Count} generated test(s) from '{targetRelativePath}' "
            + $"failed at runtime:\n{FormatFailures(failures)}");
    }

    [Fact]
    public void VerifyBearingSources_CoverEveryExampleAndStdlibFileWithVerifyBlocks()
    {
        // Guards the theories above against silently missing a file: when a
        // new example or stdlib spec gains a verify block it must be added to
        // one of the source lists, otherwise its generated tests would never
        // be executed.
        var covered = SelfContainedVerifyBearingSources()
            .Concat(MultiModuleVerifyBearingSources())
            .Concat(BlockedMultiModuleVerifyBearingSources())
            .Select(r => ((string)r[0]).Replace('\\', '/'))
            .ToHashSet(StringComparer.Ordinal);

        var uncovered = new List<string>();
        foreach (var root in new[] { ExamplesDir, StdlibDir })
        {
            if (!Directory.Exists(root))
                continue;

            foreach (var file in Directory.EnumerateFiles(root, "*.trulic", SearchOption.AllDirectories))
            {
                var module = TrulicParser.Parse(File.ReadAllText(file));
                var hasVerify = module.Declarations
                    .OfType<FunctionDecl>()
                    .Any(f => f.VerifyBlocks.Count > 0);
                if (!hasVerify)
                    continue;

                var rel = Path.GetFileName(root) + "/"
                    + Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!covered.Contains(rel))
                    uncovered.Add(rel);
            }
        }

        Assert.True(uncovered.Count == 0,
            "These example/stdlib files have verify blocks but are not listed in "
            + "SelfContainedVerifyBearingSources or MultiModuleVerifyBearingSources:\n  "
            + string.Join("\n  ", uncovered));
    }

    // -----------------------------------------------------------------
    // Pipeline helpers
    // -----------------------------------------------------------------

    /// <summary>
    /// Runs the full pipeline — analyse, emit host C# for the target and its
    /// dependencies, emit the xUnit tests generated from the target's verify
    /// blocks — compiles them together into one in-memory assembly, and loads
    /// it. The generated tests reference the emitted functions and domain
    /// types, so they only form a valid compilation as a single unit.
    /// </summary>
    private static (Assembly Assembly, int GeneratedTestCount) CompileGeneratedTests(
        ModuleDecl target, IReadOnlyList<ModuleDecl> dependencies)
    {
        var allModules = dependencies.Append(target).ToList();

        var analysis = SemanticAnalyzer.Analyze(allModules);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == DiagSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(Environment.NewLine,
                analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = new List<(string HintName, string SourceText)>();
        foreach (var dependency in dependencies)
            emitted.AddRange(CSharpEmitter.Emit(dependency, allModules));
        emitted.AddRange(CSharpEmitter.Emit(target, allModules));
        emitted.AddRange(XUnitTestEmitter.Emit(target));

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var xunitReferences = new[]
        {
            typeof(Xunit.FactAttribute).Assembly.Location,
            typeof(Xunit.Assert).Assembly.Location,
        }.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));

        var compilation = CSharpCompilation.Create(
            "GeneratedTests_" + Guid.NewGuid().ToString("N"),
            syntaxTrees,
            RoslynReferences.Shared.Concat(xunitReferences),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        if (!emitResult.Success)
        {
            var detail = string.Join(Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}"));
            var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
                emitted.Select(e => $"// {e.HintName}\n{e.SourceText}"));
            Assert.Fail($"Generated test code failed to compile:\n{detail}\n\nSources:\n{sources}");
        }

        peStream.Seek(0, SeekOrigin.Begin);
        var assembly = Assembly.Load(peStream.ToArray());
        return (assembly, DiscoverFactMethods(assembly).Count);
    }

    /// <summary>Locates every generated xUnit <c>[Fact]</c> method.</summary>
    private static List<(Type Type, MethodInfo Method)> DiscoverFactMethods(Assembly assembly)
    {
        var found = new List<(Type, MethodInfo)>();
        foreach (var type in assembly.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract)
                continue;

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (method.GetCustomAttribute<Xunit.FactAttribute>() is not null)
                    found.Add((type, method));
            }
        }
        return found;
    }

    /// <summary>
    /// Executes every generated <c>[Fact]</c> and records the outcome. A
    /// method that returns normally passed; one whose body throws (an xUnit
    /// assertion failure is surfaced as a <see cref="TargetInvocationException"/>)
    /// failed. Failures while constructing or invoking the test are recorded
    /// too, so every discovered <c>[Fact]</c> reports an outcome.
    /// </summary>
    private static List<GeneratedTestRun> RunGeneratedTests(Assembly assembly)
    {
        var runs = new List<GeneratedTestRun>();
        foreach (var (type, method) in DiscoverFactMethods(assembly))
        {
            var displayName = $"{type.FullName}.{method.Name}";
            try
            {
                var instance = Activator.CreateInstance(type);
                method.Invoke(instance, null);
                runs.Add(new GeneratedTestRun(displayName, null));
            }
            catch (Exception ex)
            {
                // A failing test body surfaces as TargetInvocationException
                // whose InnerException is the real failure; other exceptions
                // (e.g. a missing parameterless constructor) are recorded
                // as-is rather than aborting the run.
                var failure = ex is TargetInvocationException tie
                    ? tie.InnerException ?? tie
                    : ex;
                runs.Add(new GeneratedTestRun(displayName, failure));
            }
        }
        return runs;
    }

    private static ModuleDecl ParseFile(string relativePath)
    {
        var fullPath = Path.Combine(
            AppContext.BaseDirectory,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Source file not found: {fullPath}");
        return TrulicParser.Parse(File.ReadAllText(fullPath));
    }

    private static string FormatFailures(IEnumerable<GeneratedTestRun> failures) =>
        string.Join(Environment.NewLine, failures.Select(f =>
            $"  {f.DisplayName}: {f.Failure!.GetType().Name}: {f.Failure!.Message}"));
}
