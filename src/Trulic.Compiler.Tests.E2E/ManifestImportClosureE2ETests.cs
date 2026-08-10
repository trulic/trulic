using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The MANIFEST path must rewrite each module against its import closure, not
/// against the module alone (#638 review G1).
/// <para>
/// <c>ManifestEmitter.Emit</c> receives <c>importedModules</c> and builds every
/// other index from it — the construct-field registry, the variant scope, the
/// import-qualifier registry, the callee-parameter registry, the emits
/// inference — but called <c>UfcsRewriter.RewriteModule(module)</c> with no
/// module set at all. That starves the rewrite's OWN indexes on the one path
/// every emitted verify row is lowered through, and the rewrite is where two
/// of this PR's core answers are computed:
/// </para>
/// <list type="bullet">
///   <item><c>SubjectIsBoolean</c> — resolved through the visible-alias index,
///   which module-locally cannot see an imported <c>type Flag: Boolean</c>. A
///   row whose expression matches such a value on <c>true</c>/<c>false</c> got
///   the wildcard fallback appended to an already-exhausted switch: CS8510,
///   the exact defect #602 exists to remove, on the one emission path the PR
///   had not covered.</item>
///   <item>variant qualification — <c>_unionVariants</c> is built from the
///   same starved scope, so a row matching an IMPORTED union emitted bare
///   <c>Draft</c> / <c>Sent</c> patterns instead of
///   <c>Status.Variants.Draft</c> (CS0103).</item>
/// </list>
/// <para>
/// Both are asserted by COMPILING the whole emitted project — the invariant
/// the corpus protects: if <c>compile check</c> passes, the emitted C#
/// compiles. The whole Roslyn id set is pinned, so a fix that trades one
/// failure for another cannot hide behind "no CS8510".
/// </para>
/// </summary>
public class ManifestImportClosureE2ETests
{
    private const string Lib = """
        module Mic.Lib

        type Flag: Boolean

        union Status {
          Draft
          Sent
        }
        """;

    [Fact]
    public void VerifyRow_MatchingAnImportedUnion_QualifiesItsPatterns()
    {
        var app = TrulicParser.Parse("""
            module Mic.App

            import Mic.Lib { Status }

            shape Box {
              Level: Integer
            }

            pure Pick(b: Box): Integer
              verify "a row matching an imported union" {
                (Box {
                  Level: match Status.Draft {
                    Draft => 1
                    Sent => 2
                  }
                }) == 1
              }
            {
              return b.Level;
            }
            """);

        AssertProjectCompiles([TrulicParser.Parse(Lib), app], ["Lib.trulic", "App.trulic"]);
    }

    [Fact]
    public void VerifyRow_MatchingAnImportedBooleanAlias_DoesNotGetTheFallback()
    {
        var app = TrulicParser.Parse("""
            module Mic.App2

            import Mic.Lib { Flag }

            shape Cfg {
              Enabled: Flag

              example On {
                Enabled: true
              }
            }

            shape Box2 {
              Level: Integer
            }

            pure Pick2(b: Box2): Integer
              verify "a row matching an imported Boolean alias" {
                (Box2 {
                  Level: match Cfg.On.Enabled {
                    true => 1
                    false => 2
                  }
                }) == 1
              }
            {
              return b.Level;
            }
            """);

        AssertProjectCompiles([TrulicParser.Parse(Lib), app], ["Lib.trulic", "App2.trulic"]);
    }

    [Fact]
    public void VerifyRow_CallingAnImportedFunction_CoercesToThatFunctionsParameters()
    {
        // #638 review G3. The callee-parameter registry the row's arguments
        // coerce through must be the module's VISIBLE scope, not the project.
        // `Mic.Aaa` is never imported by `Mic.G3App`, but it declares a
        // same-named `Take` and sorts first in canonical module order — a
        // project-wide first-wins map hands the row `Take([1, 2])` the WRONG
        // parameter type and emits `TrulicList.Of<decimal>` against the
        // `List<Int32>` the call actually resolves to. Two same-named
        // functions in modules that are never co-imported never collide, so
        // TRULIC2003 cannot save this.
        var other = TrulicParser.Parse("""
            module Mic.Aaa

            pure Take(xs: List<Decimal>): Integer
              verify "decimal take" {
                ([1]) == 1
              }
            {
              return xs.length;
            }
            """);
        var lib = TrulicParser.Parse("""
            module Mic.G3Lib

            pure Take(xs: List<Int32>): Integer
              verify "int32 take" {
                ([1]) == 1
              }
            {
              return xs.length;
            }
            """);
        var app = TrulicParser.Parse("""
            module Mic.G3App

            import Mic.G3Lib { Take }

            pure Use(n: Integer): Integer
              verify "the row calls the IMPORTED Take" {
                (1) == Take([1, 2])
              }
            {
              return n;
            }
            """);

        AssertProjectCompiles(
            [other, lib, app], ["Aaa.trulic", "G3Lib.trulic", "G3App.trulic"]);
    }

    internal static void AssertProjectCompiles(
        IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules, IReadOnlyList<string> paths)
    {
        // The claim is "a program `compile check` accepts", so pin the premise
        // before asserting anything about the emit.
        var analysis = SemanticAnalyzer.Analyze(modules);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "ManifestClosure_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var roslynErrors = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslynErrors.Count == 0,
            "Emitted project failed to compile:\n" + string.Join(
                Environment.NewLine,
                roslynErrors.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));
    }
}
