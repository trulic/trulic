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
/// The #593 import-qualifier strip inside an <c>example</c> block — the widest
/// position a binder can shadow a qualifier from.
/// <para>
/// <c>ParseExampleBlock</c> parses each value with the ordinary field-assignment
/// production, so an example value is an ARBITRARY expression and may bind names
/// (a <c>match</c> arm, a <c>table</c> row, a lambda). <c>ShapeEmitter</c> and
/// <c>EntityEmitter</c> lower every one of them through the same
/// <c>ExpressionEmitter.EmitCoerced</c> as a function body. A binder root
/// enumeration that stops at executable code plus specification blocks leaves
/// an example's arm binder invisible to <c>BoundNames</c>; the emitter then
/// registers the colliding spelling as an import qualifier, and the member path
/// rooted at the binder loses its head.
/// </para>
/// <para>
/// Both polarities are pinned, because only one of them is detectable by
/// compiling. In the LOUD shape the mangled path lands on an instance member and
/// the host compiler rejects it (CS0120). In the SILENT shape it lands on a
/// static one, the file compiles clean, and the shipped example's value flips —
/// which is why every case here asserts the emitted TEXT and then RUNS the
/// emitted code and reads the example back.
/// </para>
/// <para>
/// A binder is lowercase and an import alias PascalCase (#1241, D16), so the
/// two can no longer share a spelling: <c>Box.Held(L)</c> is a case, which
/// <see cref="TheAliasesSpelling_IsACase_NotABinder"/> pins. The cells keep
/// the binder beside the alias it reads like, <c>l</c> beside <c>L</c>, and
/// still read the shipped value back.
/// </para>
/// </summary>
public class ExampleBlockQualifierShadowingE2ETests
{
    private const string LibSource = """
        module Probe.Lib

        /// A document with a level.
        shape Doc {
          Level: Integer
        }

        /// An event kind.
        union Ev {
          Tick
          Tock
        }
        """;

    /// <summary>
    /// `L` is the import's alias and `l` the arm binder. `L.Ev.Tock` read either as
    /// "the alias, then the union `Ev`, then its variant `Tock`" — which the
    /// strip would rewrite to `Ev.Tock` — or as "the arm binding, then its `Ev`
    /// field, then that shape's `Tock` field", which is what it actually is.
    /// The two lower to different values and BOTH compile: the mis-strip turns
    /// <c>Flag</c> from <c>false</c> into the tautology <c>Ev.Tock == Ev.Tock</c>.
    /// </summary>
    private const string SilentAppSource = """
        module Probe.App

        import Probe.Lib as L

        /// A slot holding an event kind.
        shape Slot {
          Tock: Ev
        }

        /// A wrapper around a slot.
        shape Wrapper {
          Ev: Slot
        }

        /// A box that may hold a wrapper.
        union Box {
          Held(W: Wrapper)
          Nil
        }

        /// A shape whose example reads through an arm binder.
        shape ShapeHolder {
          Flag: Boolean

          example Sample {
            Flag: match Box.Held(Wrapper { Ev: Slot { Tock: Ev.Tick } }) {
              Box.Held(l) => l.Ev.Tock == Ev.Tock
              _ => false
            }
          }
        }

        /// An entity whose example reads through an arm binder.
        entity EntityHolder {
          Id: Integer
          Flag: Boolean

          example Sample {
            Id: 1,
            Flag: match Box.Held(Wrapper { Ev: Slot { Tock: Ev.Tick } }) {
              Box.Held(l) => l.Ev.Tock == Ev.Tock
              _ => false
            }
          }
        }
        """;

    /// <summary>
    /// The same collision where the mangled path lands on an INSTANCE member:
    /// `Doc.Level` without a receiver is <c>CS0120</c>, so the host compiler
    /// catches it. Kept alongside the silent case so the fix is pinned at both
    /// ends of the detectability range, not only where a test had to look.
    /// </summary>
    private const string LoudAppSource = """
        module Probe.App

        import Probe.Lib as L

        /// A wrapper around a document.
        shape Wrapper {
          Doc: Doc
        }

        /// A box that may hold a wrapper.
        union Box {
          Held(W: Wrapper)
          Nil
        }

        /// A shape whose example reads a field through an arm binder.
        shape ShapeHolder {
          Level: Integer

          example Sample {
            Level: match Box.Held(Wrapper { Doc: Doc { Level: 7 } }) {
              Box.Held(l) => l.Doc.Level
              _ => 0
            }
          }
        }

        /// An entity whose example reads a field through an arm binder.
        entity EntityHolder {
          Id: Integer
          Level: Integer

          example Sample {
            Id: 1,
            Level: match Box.Held(Wrapper { Doc: Doc { Level: 7 } }) {
              Box.Held(l) => l.Doc.Level
              _ => 0
            }
          }
        }
        """;

    /// <summary>The colliding spelling itself: a PascalCase name in a payload
    /// is a case (D16), and nothing declares <c>L</c> as one, so the arm is
    /// refused at the name rather than binding a value the alias shadows.</summary>
    [Fact]
    public void TheAliasesSpelling_IsACase_NotABinder()
    {
        var app = LoudAppSource.Replace("Box.Held(l) => l.Doc.Level", "Box.Held(L) => L.Doc.Level", StringComparison.Ordinal);
        var modules = new[] { TrulicParser.Parse(LibSource), TrulicParser.Parse(app) };
        var refusals = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Code == "TRULIC2100")
            .ToList();
        Assert.Equal(2, refusals.Count);
        Assert.All(refusals, d => Assert.StartsWith("Pattern 'L' names nothing", d.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ShapeHolder.g.cs")]
    [InlineData("EntityHolder.g.cs")]
    public void ExampleArmBinder_KeepsTheWholePath_InEmittedText(string hint)
    {
        AssertEmits(EmitAll(SilentAppSource), hint, "return (global::Trulic.Runtime.TrulicEquality.AreEqual<global::Probe.Lib.Ev>(l.Ev.Tock, global::Probe.Lib.Ev.Tock));");
        AssertEmits(EmitAll(LoudAppSource), hint, "return l.Doc.Level;");
    }

    /// <summary>
    /// The silent case, caught the only way it can be: by running the emitted
    /// code. The mis-strip compiles cleanly and leaves the arm binder unused, so
    /// nothing short of reading the shipped value back distinguishes it —
    /// <c>false</c> (the slot holds <c>Tick</c>, the comparison is against
    /// <c>Tock</c>) versus the tautological <c>true</c>.
    /// </summary>
    [Theory]
    [InlineData("Probe.App.ShapeHolder")]
    [InlineData("Probe.App.EntityHolder")]
    public void ExampleArmBinder_ShippedExample_KeepsItsValue(string typeName)
    {
        var holder = CompileToAssembly(SilentAppSource).GetType(typeName);
        Assert.NotNull(holder);

        var sample = holder!.GetProperty("Sample", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        Assert.NotNull(sample);

        var flag = sample!.GetType().GetProperty("Flag", BindingFlags.Public | BindingFlags.Instance)?.GetValue(sample);
        Assert.False((bool)flag!,
            $"{typeName}.Sample.Flag must stay data-dependent; `true` means the arm binder was "
            + "mistaken for the `L` import qualifier and the member path lost its head.");
    }

    [Theory]
    [InlineData("Probe.App.ShapeHolder")]
    [InlineData("Probe.App.EntityHolder")]
    public void ExampleArmBinder_ReadingAnInstanceMember_CompilesAndEvaluates(string typeName)
    {
        var holder = CompileToAssembly(LoudAppSource).GetType(typeName);
        Assert.NotNull(holder);

        var sample = holder!.GetProperty("Sample", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        Assert.NotNull(sample);

        var level = sample!.GetType().GetProperty("Level", BindingFlags.Public | BindingFlags.Instance)?.GetValue(sample);
        Assert.Equal(7L, (long)level!);
    }

    // -----------------------------------------------------------------------

    private static void AssertEmits(
        IReadOnlyList<(string HintName, string SourceText)> emitted, string hint, string expected)
    {
        var file = emitted.FirstOrDefault(e => e.HintName == hint);
        Assert.True(file.SourceText is not null, $"No emitted file named '{hint}'.");
        Assert.True(file.SourceText.Contains(expected, StringComparison.Ordinal),
            $"Expected '{expected}' in {hint}:\n{file.SourceText}");
    }

    private static List<(string HintName, string SourceText)> EmitAll(string appSource)
    {
        IReadOnlyList<ModuleDecl> modules =
        [
            TrulicParser.Parse(LibSource),
            TrulicParser.Parse(appSource),
        ];

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on code that must stay legal:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = new List<(string HintName, string SourceText)>();
        foreach (var module in modules)
        {
            emitted.AddRange(CSharpEmitter.Emit(module, modules));
            emitted.AddRange(ManifestEmitter.Emit(module, modules));
        }
        Assert.NotEmpty(emitted);
        return emitted;
    }

    private static Assembly CompileToAssembly(string appSource)
    {
        var emitted = EmitAll(appSource);
        var compilation = CSharpCompilation.Create(
            "ExampleShadowed_" + Guid.NewGuid().ToString("N"),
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
