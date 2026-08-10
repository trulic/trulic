using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using TrulicSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #587, emitted-code side. A <c>match</c> lowers to a C# <c>switch</c>, and
/// whenever the source has no unguarded <c>_</c> the emitter synthesises a
/// fallback that throws
/// <c>InvalidOperationException("Non-exhaustive match")</c>. BOTH match shapes
/// do this: the expression form appends a trailing <c>_ =&gt;</c> arm, the
/// statement form a <c>default:</c> label. Neither silently falls out of the
/// block — a statement-shaped match is not the softer case.
/// <para>
/// So codegen already has a <i>defined</i> lowering for a non-total match; what
/// it does not have is any way to avoid the host exception. Reaching either
/// fallback is an unhandled defect with no Trulic diagnostic, which is the whole
/// of #587.
/// </para>
/// <para>
/// These tests pin the halves that keep it unreachable: the corpus carries no
/// match a guard is left to close (TRULIC2097 would fire), and neither defined
/// lowering drifts — in particular not into a bare
/// <c>SwitchExpressionException</c>, which is what the host would throw if the
/// synthesised fallback were ever dropped.
/// </para>
/// </summary>
public class SwitchFallThroughGateTests
{
    /// <summary>
    /// The exact synthesised fallback arm of an EXPRESSION-shaped match. Pinned
    /// as a whole line: it is one of the two points where a non-total match
    /// becomes a host-level throw, so a change to its form (or a silent drop
    /// leaving a bare <c>SwitchExpressionException</c>) must be a reviewed edit.
    /// </summary>
    private const string SynthesisedFallback =
        "            _ => throw new InvalidOperationException(\"Non-exhaustive match\")\n";

    /// <summary>
    /// The STATEMENT-shaped counterpart. Pinned separately because it is emitted
    /// by a different method (<c>EmitMatchStatement</c>) with a different form —
    /// a <c>default:</c> label, not an arm — so the expression pin above cannot
    /// catch a drift here.
    /// </summary>
    private const string SynthesisedStatementFallback =
        "default:\n                throw new InvalidOperationException(\"Non-exhaustive match\");\n";

    private static IEnumerable<string> CorpusFiles()
    {
        foreach (var dir in new[] { "examples", "stdlib", "patterns", "snapshots" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, dir);
            if (!Directory.Exists(path))
                continue;
            foreach (var file in Directory.EnumerateFiles(path, "*.trulic", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.Ordinal))
                yield return file;
        }
    }

    public static TheoryData<string> CorpusModules()
    {
        var data = new TheoryData<string>();
        foreach (var file in CorpusFiles())
            data.Add(Path.GetFileName(file));
        return data;
    }

    /// <summary>
    /// No shipped corpus module leaves a match for a guard to close. This is the
    /// standing regression gate: a future example, stdlib module, pattern
    /// library, or codegen fixture that reintroduces the #587 shape fails here
    /// with the offending file named, rather than at somebody's runtime.
    /// </summary>
    [Theory]
    [MemberData(nameof(CorpusModules))]
    public void CorpusModule_HasNoGuardedArmLeftToCloseAMatch(string fileName)
    {
        var path = CorpusFiles().First(f => Path.GetFileName(f) == fileName);
        var module = TrulicParser.Parse(File.ReadAllText(path));

        var offenders = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch)
            .Select(d => $"  {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();

        Assert.True(offenders.Count == 0,
            $"'{fileName}' has a match only a guard could close (#587):\n"
            + string.Join("\n", offenders));
    }

    /// <summary>
    /// The gate is load-bearing, both directions. Analysis refuses the #587
    /// shape with TRULIC2097 <b>before</b> the emitter runs; emitting past the
    /// refusal shows codegen's only answer is the throwing fallback. If
    /// TRULIC2097 were ever weakened, this shape would reach codegen and that
    /// throw would ship.
    /// </summary>
    [Fact]
    public void GuardedClosingArm_IsRefusedByAnalysis_AndCodegenHasOnlyAThrowForIt()
    {
        const string source = """
            module Test.Veto
            pure Pick(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                _ when p => 0
              };
            }
            """;
        var module = TrulicParser.Parse(source);

        var error = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(TrulicSeverity.Error, error.Severity);

        var functions = EmitFunctions(module);
        Assert.Contains(SynthesisedFallback, functions, StringComparison.Ordinal);
    }

    /// <summary>
    /// The statement-shaped half of the same claim. Copilot's review of #598
    /// suggested a statement-shaped match falls through rather than throwing;
    /// it does not — <c>EmitMatchStatement</c> synthesises a <c>default:</c>
    /// label throwing the same exception. Pinned so that stays true, and so the
    /// two lowerings cannot drift apart.
    /// </summary>
    [Fact]
    public void GuardedClosingArm_StatementShaped_AlsoLowersToTheDefinedThrow()
    {
        const string source = """
            module Test.Veto
            pure Route(a: Boolean, b: Boolean): String {
              match a {
                true => {
                  return "first";
                }
                _ when b => {
                  return "second";
                }
              };
            }
            """;
        var module = TrulicParser.Parse(source);

        var error = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(TrulicSeverity.Error, error.Severity);

        var functions = EmitFunctions(module);
        Assert.Contains(SynthesisedStatementFallback, functions, StringComparison.Ordinal);
        // It is the statement lowering, not the expression one.
        Assert.DoesNotContain(SynthesisedFallback, functions, StringComparison.Ordinal);
    }

    /// <summary>
    /// The fix the diagnostic asks for — an unguarded catch-all after the
    /// guarded arm — removes the throwing fallback entirely and, round-tripped
    /// through Roslyn, returns the catch-all's value for exactly the input that
    /// used to crash. Emit → compile → execute, not a substring assertion about
    /// the source text.
    /// </summary>
    [Theory]
    [InlineData(true, true, 1L)]    // first arm
    [InlineData(false, true, 0L)]   // guard holds
    [InlineData(false, false, 2L)]  // guard vetoed — this input used to throw
    public void UnguardedCatchAll_AfterGuardedArm_ExecutesInsteadOfThrowing(bool n, bool p, long expected)
    {
        const string source = """
            module Test.Veto
            pure Pick(n: Boolean, p: Boolean): Integer
              verify "guard veto lands on the catch-all" {
                (true, true) == 1
                (false, true) == 0
                (false, false) == 2
              }
            {
              return match n {
                true => 1
                _ when p => 0
                _ => 2
              };
            }
            """;
        var module = TrulicParser.Parse(source);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == TrulicSeverity.Error);

        // No fallback is synthesised: the source's own `_` closes the switch.
        Assert.DoesNotContain(SynthesisedFallback, EmitFunctions(module), StringComparison.Ordinal);

        var pick = Compile(module).GetType("Test.Veto.VetoFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(expected, pick.Invoke(null, [n, p]));
    }

    private static string EmitFunctions(ModuleDecl module) =>
        string.Concat(CSharpEmitter.Emit(module)
            .Where(e => e.HintName.Contains("Functions", StringComparison.Ordinal))
            .Select(e => e.SourceText.ReplaceLineEndings("\n")));

    /// <summary>
    /// The class of test that was missing, and the only kind that would have
    /// caught the round-2 false negative (#598 review): emit → Roslyn → EXECUTE,
    /// asserting the actual runtime behaviour rather than a diagnostic count.
    /// <para>
    /// This shape WAS the documented residual gap, and this test asserted the
    /// runtime throw with no diagnostic behind it. #603 closed it: the subject is
    /// a call whose callee declares its return type, so the binder types it and
    /// TRULIC2097 fires. The test is kept and INVERTED rather than deleted —
    /// both tiers still run, so the diagnostic is pinned to the exact runtime
    /// defect it claims (the same program still throws when emitted past the
    /// error), not merely to a count.
    /// </para>
    /// </summary>
    [Fact]
    public void CallResultSubject_NonTotalMatch_IsDiagnosed_AndWouldThrowAtRuntime()
    {
        const string source = """
            module Test.Gap
            union Status {
              Draft
              Active
              Cancelled
            }
            pure StatusOf(n: Integer): Status {
              return Status.Cancelled;
            }
            pure Describe(n: Integer, urgent: Boolean): String {
              return match StatusOf(n) {
                Draft => "d"
                Active => "a"
                Cancelled when urgent => "c"
              };
            }
            """;
        var module = TrulicParser.Parse(source);

        // Tier 1: the subject IS positively typed now, so the defect is reported
        // — with the code, the offending subject named, and the guarded arm's
        // own position.
        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(TrulicSeverity.Error, diag.Severity);
        Assert.Contains("match on 'StatusOf(n)'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("arm 3", diag.Message, StringComparison.Ordinal);
        Assert.Equal(14, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);

        // Tier 2: the runtime defect the diagnostic names is REAL. The emitted
        // code carries the throwing fallback...
        Assert.Contains(SynthesisedFallback, EmitFunctions(module), StringComparison.Ordinal);

        // ...and reaching it really does throw, with the defined message.
        var describe = Compile(module).GetType("Test.Gap.GapFunctions")!
            .GetMethod("Describe", BindingFlags.Public | BindingFlags.Static)!;

        // urgent = true selects the guarded arm and returns normally.
        Assert.Equal("c", describe.Invoke(null, [1L, true]));

        // urgent = false vetoes the only arm that could match: no arm runs.
        var thrown = Assert.Throws<TargetInvocationException>(
            () => describe.Invoke(null, [1L, false]));
        var inner = Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Equal("Non-exhaustive match", inner.Message);
    }

    /// <summary>
    /// The differential companion: the SAME call-result subject with the hole
    /// closed by an unguarded catch-all is silent, emits no synthesised
    /// fallback, and returns normally on the very input that threw above. A
    /// diagnostic that fires on both would be a rule that has stopped
    /// discriminating.
    /// </summary>
    [Fact]
    public void CallResultSubject_TotalMatch_IsSilent_AndReturnsNormally()
    {
        const string source = """
            module Test.Gap
            union Status {
              Draft
              Active
              Cancelled
            }
            pure StatusOf(n: Integer): Status {
              return Status.Cancelled;
            }
            pure Describe(n: Integer, urgent: Boolean): String {
              return match StatusOf(n) {
                Draft => "d"
                Active => "a"
                Cancelled when urgent => "c"
                _ => "x"
              };
            }
            """;
        var module = TrulicParser.Parse(source);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.DoesNotContain(SynthesisedFallback, EmitFunctions(module), StringComparison.Ordinal);

        var describe = Compile(module).GetType("Test.Gap.GapFunctions")!
            .GetMethod("Describe", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal("c", describe.Invoke(null, [1L, true]));
        Assert.Equal("x", describe.Invoke(null, [1L, false]));
    }

    private static Assembly Compile(ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "FallThroughGate_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Emit failed");
        return Assembly.Load(pe.ToArray());
    }
}
