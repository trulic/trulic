using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #597 round-trip. A new non-overridable error gets no evidence from the
/// corpus — it only holds code written before the rule — so the over-fire
/// question is settled here instead, at the strongest level available:
/// emit → Roslyn → execute.
/// <list type="bullet">
///   <item>The <b>corrected</b> module (every pattern qualified with the
///   subject's own union, plus the bare spelling and a <c>table</c>) passes
///   analysis, compiles under Roslyn, and returns the right answers — so
///   TRULIC2098 does not fire on code that works.</item>
///   <item>The <b>offending</b> module — the issue's repro — is refused at
///   analysis, and the C# it would have emitted is exactly the CS8121 Roslyn
///   rejects. The diagnostic replaces a host error over generated code the
///   author never wrote.</item>
/// </list>
/// </summary>
public class ForeignVariantPatternE2ETests
{
    private const string Unions = """
        union Other {
          Bumped(Amount: Integer)
          Nix
          Bump(Level: Integer)
        }

        union Ev {
          Bumped(Amount: String)
          Reset
        }
        """;

    private const string Corrected = $$"""
        module Test.ForeignOk

        {{Unions}}

        pure Handle(evt: Ev): Integer
          verify "bumped reads its own payload" {
            (Ev.Bumped("abc")) is 3
          }
          verify "reset" {
            (Ev.Reset) is 0
          }
        {
          return match evt {
            Ev.Bumped(amount) => amount.length
            _ => 0
          };
        }

        pure Rank(a: Other, b: Ev): Integer
          verify "own-column patterns" {
            (Other.Nix, Ev.Reset) is 7
            (Other.Nix, Ev.Bumped("x")) is 1
            (Other.Bump(1), Ev.Reset) is 0
          }
        {
          return table (a, b) {
            (Other.Nix, Ev.Reset) => 7
            (Nix, Bumped(_)) => 1
            (_, _) => 0
          };
        }
        """;

    private const string Offending = $$"""
        module Test.ForeignBad

        {{Unions}}

        pure Handle(evt: Ev): Integer {
          return match evt {
            Other.Bumped(amount) => amount
            _ => 0
          };
        }
        """;

    [Fact]
    public void CorrectedModule_PassesAnalysis_Compiles_AndExecutes()
    {
        var module = TrulicParser.Parse(Corrected);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on code that must stay legal:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var assembly = Compile(module);
        var functions = assembly.GetType("Test.ForeignOk.ForeignOkFunctions");
        Assert.NotNull(functions);

        var evType = assembly.GetType("Test.ForeignOk.Ev");
        var otherType = assembly.GetType("Test.ForeignOk.Other");
        Assert.NotNull(evType);
        Assert.NotNull(otherType);

        object Ev(string name, params object[] args) => Construct(evType!, name, args);
        object Other(string name, params object[] args) => Construct(otherType!, name, args);

        var handle = functions!.GetMethod("Handle", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(handle);
        // The arm binds `Ev.Bumped`'s String payload, so the answer is its
        // length — 3 for "abc". Had the arm been typed from `Other.Bumped`
        // (an Integer) the emitted code would not compile at all.
        Assert.Equal(3L, (long)handle!.Invoke(null, [Ev("Bumped", "abc")])!);
        Assert.Equal(0L, (long)handle.Invoke(null, [Ev("Reset")])!);

        var rank = functions.GetMethod("Rank", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(rank);
        Assert.Equal(7L, (long)rank!.Invoke(null, [Other("Nix"), Ev("Reset")])!);
        Assert.Equal(1L, (long)rank.Invoke(null, [Other("Nix"), Ev("Bumped", "x")])!);
        Assert.Equal(0L, (long)rank.Invoke(null, [Other("Bump", 1L), Ev("Reset")])!);
    }

    [Fact]
    public void OffendingModule_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS8121()
    {
        var module = TrulicParser.Parse(Offending);

        // 1. Analysis refuses it, with the code and location the fix promises.
        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantPattern);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(16, diag.Location.Line);

        // 2. …and this is what the author would be shown without it: a raw
        // Roslyn pattern-type error over generated C#. Pinning it here is what
        // makes the diagnostic a REPLACEMENT rather than an addition — if
        // codegen ever started accepting this shape, the premise of the rule
        // would need revisiting.
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "ForeignBad_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = CompilationCache.Emit(compilation, peStream);
        Assert.False(result.Success);
        Assert.Contains(
            result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
            d => d.Id == "CS8121");
    }

    private static object Construct(Type unionType, string variant, object[] args)
    {
        if (args.Length == 0)
        {
            var field = unionType.GetField(variant, BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(field);
            return field!.GetValue(null)!;
        }

        var factory = unionType.GetMethod(variant, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(factory);
        return factory!.Invoke(null, args)!;
    }

    private static Assembly Compile(Trulic.Compiler.Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "ForeignOk_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = CompilationCache.Emit(compilation, peStream);
        Assert.True(result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}
