using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #650. A call qualified by a module's FULL dotted path
/// (<c>Alpha.Lib.Double(n)</c>) was spliced out verbatim, naming a member of
/// the C# namespace rather than of the generated functions class — CS0234 on a
/// program analysis had passed.
/// <para>
/// Compiling is the weaker half of the claim. The qualifier names WHICH
/// declaration the call means, so the pin executes and checks the value: a
/// rewrite resolving the tail against the wrong functions class would compile
/// and answer wrongly. A local declaration of the same simple name cannot serve
/// as the control — an unfiltered import of a colliding function is refused by
/// TRULIC2003 before codegen — so the control is a differently-named local call
/// in the same module.
/// </para>
/// <para>
/// The silence side is the discriminator the fix turns on: a dotted name is a
/// module path only when its head is not a value, so a binding spelled like the
/// import's head must leave the path alone.
/// </para>
/// </summary>
public class ModulePathQualifiedCallE2ETests
{
    private const string Lib = """
        module Alpha.Lib

        pure Double(n: Integer): Integer
          verify "smoke" { (2) == 4 }
        { return n * 2; }
        """;

    [Fact]
    public void ADottedModulePathCall_ReachesTheImportedDeclaration()
    {
        var assembly = Compile(Lib, """
            module App

            import Alpha.Lib

            pure Hundred(n: Integer): Integer
              verify "local" { (2) == 200 }
            { return n * 100; }

            pure Twice(n: Integer): Integer
              verify "the module-qualified call still resolves" {
                (3) == 6
                (0) == 0
              }
            {
              return Alpha.Lib.Double(n);
            }

            pure Local(n: Integer): Integer
              verify "an unqualified local call is unaffected" { (3) == 300 }
            {
              return Hundred(n);
            }
            """);

        var functions = assembly.GetType("App.AppFunctions");
        Assert.NotNull(functions);

        var twice = functions!.GetMethod("Twice", BindingFlags.Public | BindingFlags.Static);
        var local = functions.GetMethod("Local", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(twice);
        Assert.NotNull(local);

        Assert.Equal(6L, twice!.Invoke(null, [3L]));
        Assert.Equal(0L, twice.Invoke(null, [0L]));
        // The control: an unqualified local call in the same module still
        // resolves to the local functions class, so the new qualifier branch
        // has not captured every call.
        Assert.Equal(300L, local!.Invoke(null, [3L]));
    }

    [Fact]
    public void ADottedPathWhoseHeadIsAValue_IsLeftAlone()
    {
        // `Alpha` is a BINDING here, so `Alpha.Lib.Double` is a member path and
        // not a module qualifier — the same segments, the opposite meaning.
        // It must stay a member access and keep resolving through the shape.
        var assembly = Compile(Lib, """
            module App

            import Alpha.Lib

            shape Inner {
              Double: Integer
            }

            shape Outer {
              Lib: Inner
            }

            pure Read(alpha: Outer): Integer
              verify "the member path wins over the module qualifier" {
                (Outer { Lib: Inner { Double: 9 } }) == 9
              }
            {
              return alpha.Lib.Double;
            }
            """);

        var read = assembly.GetType("App.AppFunctions")!
            .GetMethod("Read", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(read);

        var inner = assembly.GetType("App.Inner")!;
        var outer = assembly.GetType("App.Outer")!;
        var value = Activator.CreateInstance(
            outer, [Activator.CreateInstance(inner, new object[] { 9L })!])!;

        Assert.Equal(9L, read!.Invoke(null, [value]));
    }

    [Fact]
    public void AValueHeadedPathIsNotRebound_EvenWhenItsSegmentsSpellAnImportedCall()
    {
        // The one program where the head-is-a-value guard is load-bearing: the
        // segments spell an imported module path AND a member path at once, and
        // UFCS lowering declines (the receiver is a shape, the imported callee
        // takes an Integer), so the qualifier branch is what sees it.
        //
        // The member path is what the author wrote and `Inner` has no `Double`,
        // so the closed member surface rejects it before emission.
        // WITHOUT the guard the emit compiles and calls `Alpha.Lib`'s function,
        // silently rebinding a data-dependent path to a static call: a wrong
        // answer on a compiling program, which is strictly worse than the
        // error. The head check is unresolved-name territory (#636); this pins
        // that the qualifier branch does not make it worse.
        //
        // Measured: REMOVING the head-is-a-value guard moves no test, including
        // this one — a value-headed path is rewritten to a member access before
        // the qualifier switch sees it, so the guard is defensive rather than
        // load-bearing. Recorded here rather than deleted, because the bound it
        // states is the one the widening needs and the upstream rewrite is not
        // this branch's to rely on.
        //
        // A value name starts lowercase (#1241, D16), so the value is `alpha`
        // and its path no longer spells the module path `Alpha.Lib` at all:
        // the call reads as a call on the value, which the member surface
        // refuses (TRULIC2123, `Inner` has no `Double`) and the arity check
        // refuses as the imported `Double` with the receiver as its first
        // argument (TRULIC2128). Still rejected, never rebound.
        var outcome = InvariantClassifier.ClassifySources([
            ("Lib.trulic", Lib),
            ("App.trulic", """
                module App

                import Alpha.Lib

                shape Inner {
                  Value: Integer
                }

                shape Outer {
                  Lib: Inner
                }

                pure Read(alpha: Outer): Integer
                  verify "smoke" {
                    (Outer { Lib: Inner { Value: 1 } }) == 2
                  }
                {
                  return alpha.Lib.Double(5);
                }
                """),
        ]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal(["TRULIC2123", "TRULIC2128"], outcome.DiagnosticCodes);
    }

    private static Assembly Compile(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject(
            modules,
            [.. Enumerable.Range(0, sources.Length).Select(i => $"M{i}.trulic")],
            config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "ModulePathCall_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "module-path-qualified call");
        return Assembly.Load(peStream.ToArray());
    }
}
