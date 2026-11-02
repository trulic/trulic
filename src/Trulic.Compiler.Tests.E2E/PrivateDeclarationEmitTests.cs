using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A private declaration (#1247) emits as <c>internal</c>: the host cannot
/// call or name it. The emitted project is compiled and loaded, and its whole
/// host surface, every exported type and every public member of the
/// module's types, is pinned, beside the accessibility of every type the
/// module declares.
/// </summary>
public class PrivateDeclarationEmitTests
{
    private const string Lib = """
        module Probe.Emit

        private type Cents: Integer
          check value >= 0 rejects "negative"

        type Dollars: Integer

        private shape Box {
          Size: Integer

          example One {
            Size: 1
          }
        }

        shape Crate {
          Size: Integer
        }

        private entity Order {
          OrderId: Uuid
        }

        private union Light {
          Red
          Green
        }

        union Signal {
          Go
          Stop
        }

        private union Boxed(Box)

        private enum Level {
          Low
          High
        }

        private error Oops {
          Bad
        }

        private trait Named {
          Name: String
        }

        private shape Tag: Named {
          Name: String
        }

        shape Label: Named {
          Name: String
        }

        private pure Helper(n: Integer): Integer
        {
          return n + 1;
        }

        private pure Risky(n: Integer): Integer
          rejects Oops
          check n > 0 rejects Oops.Bad
          verify "its own rows" {
            (1) == 1
            (0) rejects Oops.Bad
          }
        {
          return n;
        }

        pure Visible(n: Integer): Integer
          verify "through the helpers" {
            (1) == 2
          }
        {
          return Helper(n);
        }
        """;

    private static Assembly CompileAndLoad()
    {
        var module = TrulicParser.Parse(Lib)!;
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));

        var emitted = CodeGenPipeline.EmitProject([module], ["Probe.Emit.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "PrivateEmit_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "private declarations");
        return Assembly.Load(peStream.ToArray());
    }

    /// <summary>Each private declaration, its companions and its case
    /// classes are internal, or nested in an internal type; the host sees the
    /// public declarations and the one public function, and no private
    /// function on the functions class.</summary>
    private static readonly string[] Expected =
    [
        "== declared",
        "internal Box",
        "internal Boxed",
        "internal BoxedWireForm",
        "internal Cents",
        "internal INamed",
        "internal Level",
        "internal LevelBoundary",
        "internal Light",
        "internal Oops",
        "internal Order",
        "internal Tag",
        "public Crate",
        "public Dollars",
        "public EmitFunctions",
        "public Label",
        "public Light+Variants",
        "public Light+Variants+Green",
        "public Light+Variants+Red",
        "public Oops+Variants",
        "public Oops+Variants+Bad",
        "public Signal",
        "public Signal+Variants",
        "public Signal+Variants+Go",
        "public Signal+Variants+Stop",
        "== exported",
        "Probe.Emit.Crate",
        "Probe.Emit.Dollars",
        "Probe.Emit.EmitFunctions",
        "Probe.Emit.Label",
        "Probe.Emit.Signal",
        "Probe.Emit.Signal+Variants",
        "Probe.Emit.Signal+Variants+Go",
        "Probe.Emit.Signal+Variants+Stop",
        "== host functions",
        "Probe.Emit.EmitFunctions.Visible",
    ];

    /// <summary>The type's own accessibility; a nested public type of an
    /// internal type is as unreachable as its owner, which its line beside
    /// the owner's shows.</summary>
    private static string Access(Type t) =>
        t.IsPublic || t.IsNestedPublic ? "public"
        : t.IsNotPublic || t.IsNestedAssembly ? "internal"
        : "other";

    [Fact]
    public void EveryPrivateDeclaration_EmitsInternal_AndTheHostSurfaceHoldsOnlyThePublicOnes()
    {
        var assembly = CompileAndLoad();
        var declared = assembly.GetTypes()
            .Where(t => t.Namespace == "Probe.Emit"
                && !t.FullName!.Contains('<', StringComparison.Ordinal)
                && !t.Name.StartsWith("__", StringComparison.Ordinal))
            .Select(t => $"{Access(t)} {t.FullName![(t.Namespace!.Length + 1)..]}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        var exported = assembly.GetExportedTypes()
            .Select(t => t.FullName!)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        var functions = assembly.GetExportedTypes()
            .Where(t => t.Name.EndsWith("Functions", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Select(m => $"{t.FullName}.{m.Name}"))
            .Distinct()
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();

        string[] actual = [
            "== declared", .. declared,
            "== exported", .. exported,
            "== host functions", .. functions,
        ];
        Assert.Equal(Expected, actual);
    }
}
