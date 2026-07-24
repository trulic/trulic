using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end pattern-matching semantics (#377, wave 1). Two guarantees the unit
/// tests cannot give on their own:
/// <list type="bullet">
///   <item>the ordered first-match contract holds at <b>runtime</b> — a false
///   guard falls through to the next arm (deliverable 1);</item>
///   <item>the statically-dead arms the analyzer warns on (TRULIC2049
///   wildcard-shadowed, TRULIC2086 variant-duplicate) still emit <b>compilable</b>
///   C# — previously they lowered to a duplicate/subsumed <c>switch</c> arm the
///   host rejects with CS8510 (deliverables 3 &amp; 4).</item>
/// </list>
/// </summary>
public class MatchGuardSemanticsE2ETests
{
    private static Assembly CompileToAssembly(string trulicSource) =>
        CompileToAssembly(TrulicParser.Parse(trulicSource));

    private static Assembly CompileToAssembly(Trulic.Compiler.Ast.ModuleDecl module)
    {
        // Warnings (TRULIC2049 / TRULIC2086) are allowed; only errors would mean
        // the pipeline should never have reached the emitter.
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Unexpected analysis errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "MatchGuardExec_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Emit failed");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }

    private static MethodInfo Function(Assembly asm, string moduleName, string functionName)
    {
        var typeName = $"{moduleName}.{moduleName.Split('.').Last()}Functions";
        var type = asm.GetType(typeName)
            ?? throw new InvalidOperationException($"Type '{typeName}' not found");
        return type.GetMethod(functionName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{functionName}' not found");
    }

    // -----------------------------------------------------------------------
    // Deliverable 1: ordered first-match — guard-false fall-through at runtime.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(20L, "big")]
    [InlineData(7L, "medium")]
    [InlineData(3L, "small")]
    public void GuardFalse_FallsThroughToNextArm(long input, string expected)
    {
        // Arms evaluate top-to-bottom; a false guard falls through to the next
        // arm rather than short-circuiting the whole match. 7 skips the `> 10`
        // arm and lands on `> 5`; 3 falls all the way to the unguarded wildcard.
        var asm = CompileToAssembly("""
            module Test.Order
            pure Classify(n: Integer): String
              verify "fall-through" {
                (20) == "big"
                (7)  == "medium"
                (3)  == "small"
              }
            {
              return match n {
                _ when n > 10 => "big"
                _ when n > 5  => "medium"
                _             => "small"
              };
            }
            """);

        var method = Function(asm, "Test.Order", "Classify");
        var result = (string)method.Invoke(null, [input])!;
        Assert.Equal(expected, result);
    }

    // -----------------------------------------------------------------------
    // Deliverables 3 & 4: dead arms still emit compilable C#.
    // -----------------------------------------------------------------------

    [Fact]
    public void DuplicateVariantArm_WarnsButEmitsCompilableCode()
    {
        // The duplicate `Active` arm warns TRULIC2086; before the fix the emitted
        // switch carried two `Status.Variants.Active` arms and Roslyn rejected the
        // second (CS8510). CompileToAssembly proves it now compiles.
        var module = TrulicParser.Parse("""
            module Test.Dup
            union Status { Draft, Active }
            pure Describe(s: Status): String
              verify "d" { (Status.Draft) == "draft" }
            {
              return match s {
                Draft  => "draft"
                Active => "active"
                Active => "again"
                _      => "other"
              };
            }
            """);
        var diags = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);

        // Emits and compiles — the regression lock for the CS8510 codegen crash.
        _ = CompileToAssembly(module);
    }

    [Fact]
    public void GuardedArmAfterUnguardedTotal_WarnsAndEmitsCompilableCode()
    {
        // The guarded `Active when cond` arm is unreachable after the unguarded
        // total `Active`. The emitter must drop it (else CS8510), and the analyzer
        // MUST warn it — a dropped-without-a-diagnostic arm would silently delete
        // the author's code. This locks the analyzer/emitter agreement.
        var module = TrulicParser.Parse("""
            module Test.GDup
            union Status { Draft, Active }
            pure Describe(s: Status, cond: Boolean): String
              verify "d" { (Status.Draft, true) == "draft" }
            {
              return match s {
                Active           => "active"
                Active when cond => "special"
                Draft            => "draft"
              };
            }
            """);
        var diags = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.RedundantVariantMatchArm);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);

        _ = CompileToAssembly(module);
    }

    [Fact]
    public void ArmAfterUnguardedWildcard_WarnsButEmitsCompilableCode()
    {
        var module = TrulicParser.Parse("""
            module Test.Post
            union Status { Draft, Active }
            pure Describe(s: Status): String
              verify "d" { (Status.Draft) == "draft" }
            {
              return match s {
                Draft => "draft"
                _     => "other"
                Active => "active"
              };
            }
            """);
        var diags = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnreachableMatchArm);

        _ = CompileToAssembly(module);
    }

    [Fact]
    public void DeadArmNonExiting_DoesNotEmitStrayUnreachableBreak()
    {
        // A statement-shaped match whose emitted (live) arms all exit, but whose
        // DROPPED dead arm does not. The switch-statement exit analysis must
        // reason over LiveArms — else it appends a `break;` after a switch that
        // always returns, producing unreachable code (CS0162) that fails under
        // TreatWarningsAsErrors. Compiled with CS0162 escalated to an error so the
        // stray break is caught even on the `<auto-generated/>` emitted file.
        var module = TrulicParser.Parse("""
            module Test.ExitDead
            union Tri { A, B, C }
            pure F(t: Tri): Integer
              verify "a" { (Tri.A) == 1 }
            {
              match t {
                A => {
                  match t {
                    _ => { return 1; }
                    B => { let x = t; }
                  };
                }
                B => { return 2; }
                C => { return 3; }
              };
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);

        var emitted = CSharpEmitter.Emit(module).ToList();
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithSpecificDiagnosticOptions(
                new Dictionary<string, ReportDiagnostic> { ["CS0162"] = ReportDiagnostic.Error });
        var compilation = CSharpCompilation.Create(
            "ExitDead_" + Guid.NewGuid().ToString("N"), trees, RoslynReferences.Shared, options);

        RoslynCompilationAssert.NoErrors(compilation, emitted,
            "Statement-shaped match with a dropped non-exiting dead arm emitted an unreachable break (CS0162)");
    }

    [Fact]
    public void ValueEqualDecimalLiterals_RefusedAtAnalysis_BeforeCodegen()
    {
        // `1.0` / `1.00` denote the same value (#373: Decimal equality is
        // value-based and scale-insignificant), so the duplicate arm is refused
        // with a located TRULIC2087 error at analysis and the pipeline never
        // emits the CS8510-producing C#.
        var module = TrulicParser.Parse("""
            module Test.Lit
            pure Classify(d: Decimal): String {
              return match d {
                1.0  => "a"
                1.00 => "b"
                _    => "c"
              };
            }
            """);
        var diags = SemanticAnalyzer.Analyze([module]).Diagnostics;

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.True(error.Location.Line > 0 && error.Location.Column > 0,
            "TRULIC2087 must carry a populated source location.");
    }

    [Fact]
    public void NegativeValueEqualDecimalLiterals_RefusedAtAnalysis_BeforeCodegen()
    {
        // Negative decimal patterns parse as UnaryExpr("-", LiteralExpr);
        // `-1.0` and `-1.00` are the same value under #373's scale-insignificant
        // equality. The duplicate-arm 2087 guard must fold the sign and refuse
        // them at analysis, before codegen (CS8510).
        var module = TrulicParser.Parse("""
            module Test.NegLit
            pure Classify(d: Decimal): String {
              return match d {
                -1.0  => "a"
                -1.00 => "b"
                _     => "c"
              };
            }
            """);
        var diags = SemanticAnalyzer.Analyze([module]).Diagnostics;
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
    }
}
