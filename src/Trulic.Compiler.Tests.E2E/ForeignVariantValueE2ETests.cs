using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #612 round-trip. A new non-overridable error gets no evidence from the
/// corpus — it only holds code written before the rule — so the over-fire
/// question is settled here at the strongest level available:
/// emit → Roslyn → execute.
/// <list type="bullet">
///   <item>The <b>corrected</b> module (a same-union variant value in every
///   covered position: return, with-update, construction field, call
///   argument, positional and named payload field) passes analysis, compiles
///   under Roslyn, and returns the right answers — so TRULIC2099 does not
///   fire on code that works. This is the targeted silence corpus for the
///   call-argument and payload positions, which the construct matrix also
///   pins as legal cells.</item>
///   <item>The <b>offending</b> module — the issue's repro — is refused at
///   analysis, and the C# it would have emitted is exactly the CS0029 Roslyn
///   rejects. The diagnostic replaces a host error over generated code the
///   author never wrote.</item>
/// </list>
/// </summary>
public class ForeignVariantValueE2ETests
{
    private const string Corrected = """
        module Test.ForeignValueOk

        union Status {
          Draft
          Active
        }

        union Wrap {
          Boxed(Inner: Status)
        }

        shape Doc {
          S: Status
        }

        pure Weight(s: Status): Integer
          verify "draft weighs one" {
            (Status.Draft) is 1
            (Status.Active) is 2
          }
        {
          return match s {
            Draft => 1
            _ => 2
          };
        }

        pure Bump(d: Doc): Doc
          verify "bumps" {
            (Doc { S: Status.Draft }) is { S: Status.Active }
          }
        {
          return d with { S: Status.Active };
        }

        pure Make(flag: Boolean): Doc
          verify "makes" {
            (true) is { S: Status.Active }
          }
        {
          return Doc { S: Status.Active };
        }

        pure Use(flag: Boolean): Integer
          verify "uses" {
            (true) is 1
          }
        {
          return Weight(Status.Draft);
        }

        pure Box(flag: Boolean): Wrap
          verify "boxes" {
            (true) is Wrap.Boxed { Inner: Status.Draft }
          }
        {
          return Wrap.Boxed(Status.Draft);
        }

        pure BoxNamed(flag: Boolean): Wrap
          verify "boxes named" {
            (true) is Wrap.Boxed { Inner: Status.Active }
          }
        {
          return Wrap.Boxed { Inner: Status.Active };
        }
        """;

    /// <summary>The issue's probe, verbatim in shape: `with` + `return`.</summary>
    private const string Offending = """
        module Test.ForeignValueBad

        union Other {
          Draft
          Active
          Nix
        }

        union Status {
          Draft
          Active
        }

        shape Doc {
          S: Status
        }

        pure Bump(d: Doc): Doc {
          return d with { S: Other.Active };
        }

        pure Make(flag: Boolean): Status {
          return Other.Draft;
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
        var functions = assembly.GetType("Test.ForeignValueOk.ForeignValueOkFunctions");
        Assert.NotNull(functions);

        var statusType = assembly.GetType("Test.ForeignValueOk.Status");
        var docType = assembly.GetType("Test.ForeignValueOk.Doc");
        Assert.NotNull(statusType);
        Assert.NotNull(docType);

        object Status(string name) => Construct(statusType!, name, []);

        // Call argument against the union-typed parameter.
        var weight = functions!.GetMethod("Weight", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(weight);
        Assert.Equal(1L, (long)weight!.Invoke(null, [Status("Draft")])!);
        Assert.Equal(2L, (long)weight.Invoke(null, [Status("Active")])!);

        // With-update writes the same-union variant.
        var bump = functions.GetMethod("Bump", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(bump);
        var doc = Activator.CreateInstance(docType!, Status("Draft"))!;
        var bumped = bump!.Invoke(null, [doc])!;
        Assert.Equal(Status("Active"), docType!.GetProperty("S")!.GetValue(bumped));

        // Construction field, call argument, and both payload spellings.
        var make = functions.GetMethod("Make", BindingFlags.Public | BindingFlags.Static);
        var use = functions.GetMethod("Use", BindingFlags.Public | BindingFlags.Static);
        var box = functions.GetMethod("Box", BindingFlags.Public | BindingFlags.Static);
        var boxNamed = functions.GetMethod("BoxNamed", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(make);
        Assert.NotNull(use);
        Assert.NotNull(box);
        Assert.NotNull(boxNamed);
        Assert.Equal(Status("Active"), docType.GetProperty("S")!.GetValue(make!.Invoke(null, [true])!));
        Assert.Equal(1L, (long)use!.Invoke(null, [true])!);
        var wrapType = assembly.GetType("Test.ForeignValueOk.Wrap");
        Assert.NotNull(wrapType);
        Assert.Equal(
            Construct(wrapType!, "Boxed", [Status("Draft")]),
            box!.Invoke(null, [true]));
        Assert.Equal(
            Construct(wrapType!, "Boxed", [Status("Active")]),
            boxNamed!.Invoke(null, [true]));
    }

    [Fact]
    public void OffendingModule_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS0029()
    {
        var module = TrulicParser.Parse(Offending);

        // 1. Analysis refuses it — one diagnostic per bad site, with the code
        // and locations the fix promises.
        var diags = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue)
            .ToList();
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal([19, 23], diags.Select(d => d.Location.Line).OrderBy(l => l).ToList());

        // 2. …and this is what the author used to be shown instead: raw Roslyn
        // conversion errors over generated C#. Pinning it here is what makes
        // the diagnostic a REPLACEMENT rather than an addition — if codegen
        // ever started accepting this shape, the premise of the rule would
        // need revisiting.
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "ForeignValueBad_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.False(result.Success);
        Assert.Contains(
            result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
            d => d.Id == "CS0029");
    }

    [Fact]
    public void OffendingTransitionUpdate_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS0029()
    {
        // PR #624 review, finding 1: the arrow's own `with { … }` update —
        // TransitionEmitter splices the value into `self with { S = … }`.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueArrow

            union Ev {
              Reset
              Bump
            }

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            shape Doc {
              State: Ev
              S: Status

              transitions on State {
                Go() {
                  Reset => Bump
                    with { S: Other.Nix }
                }
              }
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(24, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS0029");
    }

    [Fact]
    public void OffendingVerifyInput_IsRefusedAtAnalysis_AndItsManifestCSharpIsCS1503()
    {
        // PR #624 review, finding 2: a verify row's input is the subject
        // application's argument — ManifestEmitter splices it verbatim into
        // `Weight(Other.Nix)` in the generated verify manifest.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueVerify

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            pure Weight(s: Status): Integer
              verify "smoke" {
                (Other.Nix) is 1
              }
            {
              return 1;
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(14, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS1503");
    }

    /// <summary>Compiles the module's FULL emit — domain code and verify
    /// manifests — and asserts it fails with the given Roslyn error id, pinning
    /// what the author used to be shown instead of the Trulic diagnostic.</summary>
    private static void AssertEmittedCSharpFails(Trulic.Compiler.Ast.ModuleDecl module, string roslynId)
    {
        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ForeignValueLeak_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.False(result.Success);
        Assert.Contains(
            result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
            d => d.Id == roslynId);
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
            "ForeignValueOk_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}
