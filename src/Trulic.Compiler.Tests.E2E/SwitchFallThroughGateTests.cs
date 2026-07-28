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
/// #587, emitted-code side. A <c>match</c> lowers to a C# <c>switch</c>
/// expression whose arms are the source arms plus — when the source has no
/// unguarded <c>_</c> — a synthesised
/// <c>_ =&gt; throw new InvalidOperationException("Non-exhaustive match")</c>.
/// So codegen already has a <i>defined</i> lowering for a non-total match; what
/// it does not have is any way to avoid the host exception. Reaching that arm is
/// an unhandled defect with no Trulic diagnostic, which is the whole of #587.
/// <para>
/// These tests pin the two halves that keep it unreachable: the corpus carries
/// no match a guard is left to close (TRULIC2097 would fire), and the defined
/// lowering itself does not drift into a raw <c>SwitchExpressionException</c>.
/// </para>
/// </summary>
public class SwitchFallThroughGateTests
{
    /// <summary>
    /// The exact synthesised fallback arm. Pinned as a whole line: it is the
    /// single point where a non-total match becomes a host-level throw, so a
    /// change to its form (or to a bare <c>SwitchExpressionException</c>) must be
    /// a reviewed edit, not a silent one.
    /// </summary>
    private const string SynthesisedFallback =
        "            _ => throw new InvalidOperationException(\"Non-exhaustive match\")\n";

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
