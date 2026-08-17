using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A <c>with</c> assignment target-types its value from the field's declared
/// type, the way a constructor's already does (#756).
///
/// Without it the value emits untargeted, and two shapes do not compile:
/// an empty list literal cannot infer its element type (CS0411), and a literal
/// needing coercion infers its own (a date string lands
/// <c>TrulicList&lt;string&gt;</c> against <c>TrulicList&lt;DateTimeOffset&gt;</c>,
/// CS0029). Both pass <c>compile check</c>, so the failure only appears at emit
/// — the invariant #615 tracks.
///
/// These are compile-only assertions: the defect was that the generated C# did
/// not build, so building it is the whole test.
/// </summary>
public class WithExpressionTargetTypingE2ETests
{
    private static void CompileOrFail(string trulicSource)
    {
        var module = TrulicParser.Parse(trulicSource);
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "TrulicWithTargetTyping_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");
    }

    private static string Source(string fieldType, string exampleValue, string withValue) =>
        $$"""
        module Probe.WithTargetTyping

        shape S {
          D: List<{{fieldType}}>

          example E {
            D: {{exampleValue}}
          }
        }

        pure F(s: S): Boolean
          verify "the with-assignment must compile" {
            (S.E with { D: {{withValue}} }) == true
          }
        {
          return true;
        }
        """;

    /// <summary>
    /// An empty list literal has no element to infer from, so the field's
    /// declared type is the only source of its <c>T</c>. This is the shape a
    /// 0-or-1 list needs while <c>Option</c> consumption is unavailable, so it
    /// is the case that blocks real ports.
    /// </summary>
    [Theory]
    [InlineData("Decimal", "[1.0]")]
    [InlineData("Integer", "[1]")]
    [InlineData("String", "[\"a\"]")]
    [InlineData("Instant", "[\"2026-01-01T00:00:00Z\"]")]
    [InlineData("DateTime", "[\"2026-01-01T09:30:00\"]")]
    public void AnEmptyListLiteralInAWithFieldTakesItsElementTypeFromTheField(
        string fieldType, string exampleValue) =>
        CompileOrFail(Source(fieldType, exampleValue, "[]"));

    /// <summary>
    /// A date is written as a string literal and needs the same coercion every
    /// other boundary applies. Untargeted, the literal keeps its own type and
    /// the list lands as <c>TrulicList&lt;string&gt;</c>.
    /// </summary>
    [Fact]
    public void APopulatedDateListInAWithFieldCoercesItsElements() =>
        CompileOrFail(Source(
            "Instant",
            "[\"2026-01-01T00:00:00Z\"]",
            "[\"2026-05-01T00:00:00Z\"]"));

    /// <summary>A scalar date field has the same problem for the same reason.</summary>
    [Fact]
    public void AScalarDateInAWithFieldCoercesFromItsStringLiteral() =>
        CompileOrFail("""
            module Probe.WithTargetTyping

            shape S {
              At: Instant

              example E {
                At: "2026-01-01T00:00:00Z"
              }
            }

            pure F(s: S): Boolean
              verify "the with-assignment must compile" {
                (S.E with { At: "2026-05-01T00:00:00Z" }) == true
              }
            {
              return true;
            }
            """);

    /// <summary>
    /// A base whose type the emitter cannot name declines and keeps the
    /// untargeted emit. A populated list still infers correctly from its
    /// elements, so the common case keeps working — this pins that the partial
    /// resolution is a widening, never a regression.
    /// </summary>
    [Fact]
    public void AParameterBaseKeepsTheUntargetedEmit() =>
        CompileOrFail("""
            module Probe.WithTargetTyping

            shape S {
              D: List<Integer>

              example E {
                D: [1]
              }
            }

            pure F(s: S): S
              verify "a parameter-based with still compiles" {
                (S.E) is { D: [9] }
              }
            {
              return s with { D: [9] };
            }
            """);
}
