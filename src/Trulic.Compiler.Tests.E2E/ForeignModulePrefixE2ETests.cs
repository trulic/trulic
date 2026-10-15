using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A qualified pattern's module PREFIX and the OWNER it qualifies must be
/// resolved as a pair. Validating the prefix as a string and then resolving
/// the owner as a bare name lets the two answer about different modules — and
/// the consequence is not a diagnostic but a silently different program, so
/// this suite EXECUTES rather than classifying.
/// <para>
/// With <c>import Gamma.Other { Helper }</c> the string <c>Gamma.Other</c> is a
/// real import while <c>Ev</c> is not in its type list. A bare owner name
/// therefore resolves to <c>Beta.Main</c>'s own <c>Ev</c>, and an emitter
/// comparing only the owner segment to the subject union's NAME re-roots
/// <c>Gamma.Other.Ev.Started</c> onto it. Measured under that resolution:
/// analysis clean, emitted arm <c>Ev.Variants.Started</c>, Roslyn compiles it,
/// and <c>Pick(Beta.Main.Ev.Started)</c> returns <c>1</c> — the arm spelled
/// for a foreign variant fires on a local value.
/// </para>
/// <para>
/// The legal twin is the load-bearing half of this file: the same
/// prefix-qualified spelling over an owner the prefix really does bind must
/// still lower AND select the right arm, so simply not re-rooting prefixed
/// patterns fails here.
/// </para>
/// </summary>
public class ForeignModulePrefixE2ETests
{
    private const string GammaOther = """
        module Gamma.Other

        union Ev {
          Started
          Missing
        }

        pure Helper(n: Integer): Integer
          verify "smoke" {
            (1) == 1
          }
        {
          return n;
        }
        """;

    /// <summary>The offender: the prefix is imported, the OWNER is not.</summary>
    private const string BetaMain = """
        module Beta.Main

        import Gamma.Other { Helper }

        union Ev {
          Started
          Stopped
        }

        pure Pick(e: Ev): Integer
          verify "smoke" {
            (Ev.Started) == 1
            (Ev.Stopped) == 0
          }
        {
          return match e {
            Gamma.Other.Ev.Started => 1
            _ => 0
          };
        }
        """;

    private static List<(string HintName, string SourceText)> EmitClean(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths)
    {
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on a fixture that must reach codegen:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));
        return CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
    }

    [Fact]
    public void PrefixThatDoesNotBindTheOwner_IsNotReRooted_AndTheHostRefusesIt()
    {
        var modules = new[] { TrulicParser.Parse(GammaOther), TrulicParser.Parse(BetaMain) };
        var emitted = EmitClean(modules, ["Gamma.trulic", "Beta.trulic"]);

        // The pattern must be left EXACTLY as written. Asserting only that the
        // build fails would pass for a re-rooted pattern that broke for some
        // other reason, so the emitted text is checked directly.
        var functions = emitted.Single(e => e.HintName.Contains("MainFunctions", StringComparison.Ordinal));
        Assert.Contains("Gamma.Other.Ev.Started", functions.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("Ev.Variants.Started", functions.SourceText, StringComparison.Ordinal);

        // …and the host compiler is what refuses it, exactly as it already did
        // for a prefix naming a module that was never imported at all.
        var compilation = CSharpCompilation.Create(
            "ForeignPrefix_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var ids = CompilationCache.Diagnostics(compilation)
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(["CS0029"], ids);
    }

    [Fact]
    public void PrefixThatBindsTheOwner_StillLowers_AndSelectsThePerVariantArm()
    {
        // The silence twin, executed: `Gamma.Other` binds the module that
        // declares this subject's `Ev`, so the pattern is re-rooted and the arm
        // selects per variant. Without this, "never re-root a prefixed pattern"
        // would pass the test above.
        var modules = new[]
        {
            TrulicParser.Parse(GammaOther),
            TrulicParser.Parse("""
                module Beta.Main

                import Gamma.Other

                pure Pick(e: Ev): Integer
                  verify "smoke" {
                    (Ev.Started) == 1
                    (Ev.Missing) == 0
                  }
                {
                  return match e {
                    Gamma.Other.Ev.Started => 1
                    _ => 0
                  };
                }
                """),
        };
        var emitted = EmitClean(modules, ["Gamma.trulic", "Beta.trulic"]);

        var compilation = CSharpCompilation.Create(
            "ForeignPrefixOk_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var result = CompilationCache.Emit(compilation, peStream);
        Assert.True(result.Success, string.Join(
            Environment.NewLine,
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var ev = assembly.GetType("Gamma.Other.Ev")!;
        var pick = assembly.GetType("Beta.Main.MainFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, (long)pick.Invoke(null, [ev.GetField("Started")!.GetValue(null)])!);
        Assert.Equal(0L, (long)pick.Invoke(null, [ev.GetField("Missing")!.GetValue(null)])!);
    }

    [Fact]
    public void ImplicitImportAliasPrefix_Lowers_AndSelectsThePerVariantArm()
    {
        // A plain `import Probe.Lib` binds `Lib` as an implicit alias, so
        // `Lib.Ev.Started` is a legal spelling. The prefix registry knew only
        // module paths and EXPLICIT aliases, so this correct program emitted
        // its Trulic qualifier verbatim and failed with CS0103.
        var modules = new[]
        {
            TrulicParser.Parse("""
                module Probe.Lib

                union Ev {
                  Started
                  Stopped
                }
                """),
            TrulicParser.Parse("""
                module Z.Consumer

                import Probe.Lib

                pure Describe(e: Ev): Integer
                  verify "smoke" {
                    (Ev.Started) == 1
                    (Ev.Stopped) == 0
                  }
                {
                  return match e {
                    Lib.Ev.Started => 1
                    _ => 0
                  };
                }
                """),
        };
        var emitted = EmitClean(modules, ["Lib.trulic", "Consumer.trulic"]);

        var compilation = CSharpCompilation.Create(
            "ImplicitAlias_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var result = CompilationCache.Emit(compilation, peStream);
        Assert.True(result.Success, string.Join(
            Environment.NewLine,
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var ev = assembly.GetType("Probe.Lib.Ev")!;
        var describe = assembly.GetType("Z.Consumer.ConsumerFunctions")!
            .GetMethod("Describe", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, (long)describe.Invoke(null, [ev.GetField("Started")!.GetValue(null)])!);
        Assert.Equal(0L, (long)describe.Invoke(null, [ev.GetField("Stopped")!.GetValue(null)])!);
    }
}
