using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Trulic.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The spellings around the zone surface that the language must REFUSE (#795,
/// ADR-0029).
/// <para>
/// `in` is a reserved intrinsic member name, so the unknown-member diagnostic
/// never sees it. `Zone` is a built-in type name, so the undefined-reference
/// diagnostic never sees a member of it. Every wrong spelling below therefore
/// reaches the emitter unless an analyzer refuses it first — which is the #791
/// shape: analysis-clean, and then Roslyn.
/// </para>
/// <para>
/// Each case asserts the refusal AND that the program never reaches Roslyn, so
/// a refusal that stopped firing would show up as a compile failure rather than
/// as silence.
/// </para>
/// </summary>
public class ZoneSurfaceRefusalTests
{
    [Theory]
    // The projection takes exactly one zone.
    [InlineData("at.in()", DiagnosticCodes.ProjectionArity)]
    [InlineData("at.in(zone, zone)", DiagnosticCodes.ProjectionArity)]
    // A zoneless receiver carries no zone to project.
    [InlineData("at.in(zone).Date.in(zone)", DiagnosticCodes.ProjectionReceiverIsNotAnInstant)]
    // `Zone` offers three constructors, and nothing else.
    [InlineData("Zone.Foo(1)", DiagnosticCodes.InvalidZoneConstructor)]
    // `Named` is the runtime entry point emitted code calls. It is not part of
    // the language, and it EXISTS on the host type — so without a refusal this
    // one compiles and quietly widens the surface.
    [InlineData("Zone.Named(\"UTC\")", DiagnosticCodes.InvalidZoneConstructor)]
    [InlineData("Zone.Utc()", DiagnosticCodes.InvalidZoneConstructor)]
    [InlineData("Zone.FixedOffset(1)", DiagnosticCodes.InvalidZoneConstructor)]
    [InlineData("Zone.Of(\"Europe/Nowhere\")", DiagnosticCodes.InvalidZoneConstructor)]
    public void AWrongSpelling_IsRefusedInTrulicVocabulary(string expression, string expected)
    {
        var module = TrulicParser.Parse(
            "module Test.Refusal\n"
            + "pure Rule(at: Instant, zone: Zone): Boolean\n"
            + "{\n"
            + $"  return TrulicText.Of({expression}) == \"x\";\n"
            + "}");

        var reported = Errors(module);

        var refusal = Assert.Single(reported, d => d.Code == expected);
        Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Error, refusal.Severity);
        Assert.True(refusal.Location.Line > 0, "the line is not populated");
        Assert.True(refusal.Location.Column > 0, "the column is not populated");
    }

    /// <summary>
    /// The refusals above are the only thing between these spellings and
    /// Roslyn. This states that: with the analyzer's verdict ignored, the
    /// emitted C# does NOT compile. So each refusal is load-bearing rather
    /// than decorative.
    /// </summary>
    [Theory]
    [InlineData("at.in()")]
    [InlineData("at.in(zone, zone)")]
    [InlineData("Zone.Foo(1)")]
    public void TheSameSpelling_WouldNotCompileWithoutTheRefusal(string expression)
    {
        var module = TrulicParser.Parse(
            "module Test.Refusal\n"
            + "pure Rule(at: Instant, zone: Zone): Boolean\n"
            + "{\n"
            + $"  return TrulicText.Of({expression}) == \"x\";\n"
            + "}");

        Assert.NotEmpty(Errors(module));
        Assert.False(Compiles(module), $"'{expression}' compiled, so the refusal is not load-bearing");
    }

    /// <summary>
    /// The three legal constructors and the legal projection stay silent. A
    /// refusal that fired on these would be an over-fire on valid code, and a
    /// band-2 error cannot be suppressed.
    /// </summary>
    [Theory]
    [InlineData("at.in(zone).Date.Day")]
    [InlineData("at.in(Zone.Utc).Date.Day")]
    [InlineData("at.in(Zone.FixedOffset(5, 30)).Date.Day")]
    [InlineData("at.in(Zone.Of(\"Europe/Stockholm\")).Date.Day")]
    public void ALegalSpelling_IsNotRefused(string expression)
    {
        var module = TrulicParser.Parse(
            "module Test.Silence\n"
            + "pure Rule(at: Instant, zone: Zone): Integer\n"
            + "  verify \"a day number\" {\n"
            + "    (Instant(\"2026-06-11T12:00:00Z\"), Zone.Utc) == 11\n"
            + "  }\n"
            + "{\n"
            + $"  return {expression};\n"
            + "}");

        Assert.Empty(Errors(module));
        Assert.True(Compiles(module), $"'{expression}' is legal and must reach clean C#");
    }

    /// <summary>
    /// A module that DECLARES its own <c>Zone</c> owns the name, in EVERY
    /// declaration form and in every tier.
    /// <para>
    /// This tier gave <c>Zone</c> a scalar-ABI row, and it had none before. So
    /// a declared <c>Zone</c> had its type position mapped to the runtime type
    /// while the rest of the pipeline read the declaration — measured, CS8121
    /// for a union, CS1061 for a shape or an entity, CS0029 for an alias. Each
    /// case analysed clean and failed at Roslyn, which is a NEW instance of
    /// #653 added by the tier whose theme is closing such holes.
    /// </para>
    /// <para>
    /// The earlier version of this test asserted only that no TRULIC2110 was
    /// reported, and it passed through all of that. Building the module is what
    /// makes the claim mean something.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("""
        shape Zone {
          Label: String

          example Utc {
            Label: "UTC"
          }
        }

        pure LabelOf(): String
          verify "the module's own zone" {
            () == "UTC"
          }
        {
          return Zone.Utc.Label;
        }
        """)]
    [InlineData("""
        entity Zone {
          Id: Uuid
          Label: String

          example Utc {
            Id: "11111111-1111-1111-1111-111111111111"
            Label: "UTC"
          }
        }

        pure LabelOf(): String
          verify "the module's own zone" {
            () == "UTC"
          }
        {
          return Zone.Utc.Label;
        }
        """)]
    [InlineData("""
        union Zone {
          Utc
          Stated
        }

        pure LabelOf(z: Zone): String
          verify "the module's own zone" {
            (Zone.Utc) == "utc"
            (Zone.Stated) == "stated"
          }
        {
          return match z {
            Utc => "utc"
            Stated => "stated"
          };
        }
        """)]
    [InlineData("""
        type Zone: String

        pure LabelOf(z: Zone): String
          verify "the module's own zone" {
            ("UTC") == "UTC"
          }
        {
          return z;
        }
        """)]
    public void ADeclaredZone_OwnsItsOwnMembers(string declaration)
    {
        var module = TrulicParser.Parse("module Test.OwnZone\n\n" + declaration);

        Assert.Empty(Errors(module));
        Assert.True(Compiles(module), "a module's own `Zone` must emit against its own declaration");
    }

    /// <summary>
    /// A module that declares its OWN `DayOfWeek` owns the name, in both
    /// halves. Exhaustiveness answers from the declared union, so emission must
    /// too — a name test alone redirected the variants to the runtime type and
    /// the two disagreed about one program (#653 one name over).
    /// </summary>
    [Fact]
    public void ADeclaredDayOfWeek_EmitsAgainstTheDeclaredUnion()
    {
        var module = TrulicParser.Parse(
            """
            module Test.OwnWeekday

            union DayOfWeek {
              Workday
              Restday
            }

            pure Label(d: DayOfWeek): String
              verify "the module's own weekday" {
                (DayOfWeek.Workday) == "work"
                (DayOfWeek.Restday) == "rest"
              }
            {
              return match d {
                Workday => "work"
                Restday => "rest"
              };
            }
            """);

        Assert.Empty(Errors(module));
        Build(module);
    }

    /// <summary>
    /// The C2 case, taken to the tier neither gate can see (#791).
    /// <para>
    /// <c>Zone.Named</c> is <c>public</c> on the runtime type, because emitted
    /// code lives in another assembly and calls it. So a module writing
    /// <c>Zone.Named("Not/AZone")</c> passes analysis — <c>Zone</c> is a
    /// built-in name, so no other analyzer reports a member of it — AND passes
    /// Roslyn, because the member exists. It then THROWS.
    /// </para>
    /// <para>
    /// A test that stopped at `compile check` or at Roslyn would certify
    /// nothing here. This one compiles, emits, builds and EXECUTES: it first
    /// proves the throw is real by calling the runtime entry point directly,
    /// then proves the refusal makes it unreachable from Trulic.
    /// </para>
    /// </summary>
    [Fact]
    public void TheRuntimeEntryPoint_IsUnreachableFromTrulic()
    {
        // 1. The throw is real, and it names the release.
        var thrown = Assert.Throws<ArgumentException>(() => Zone.Named("Not/AZone"));
        Assert.Contains("Not/AZone", thrown.Message, StringComparison.Ordinal);
        Assert.Contains(
            Trulic.Runtime.Tzdb.ZoneDatabase.Version, thrown.Message, StringComparison.Ordinal);

        // 2. A Trulic module cannot reach it: the refusal fires, so the
        //    program never becomes an assembly to execute.
        var module = TrulicParser.Parse(
            "module Test.BackDoor\n"
            + "pure Rule(at: Instant): Integer\n"
            + "{\n"
            + "  return at.in(Zone.Named(\"Not/AZone\")).Date.Day;\n"
            + "}");

        var refusal = Assert.Single(
            Errors(module), d => d.Code == DiagnosticCodes.InvalidZoneConstructor);
        Assert.Contains("Zone.Named", refusal.Message, StringComparison.Ordinal);

        // 3. And the refusal is the ONLY thing stopping it. Without it the
        //    emitted C# compiles, so neither earlier gate would have fired —
        //    which is exactly why this test executes.
        Assert.True(
            Compiles(module),
            "the emitted C# no longer compiles, so this case is no longer the run-time tier "
            + "and the test above is measuring something else");
    }

    /// <summary>
    /// The run-time half of the case above, executed end to end: with the
    /// refused member replaced by the legal spelling, the same program builds
    /// and gives the right answer. So the refusal costs no legal program.
    /// </summary>
    [Fact]
    public void TheLegalSpelling_ExecutesAndGivesTheZoneItNames()
    {
        var module = TrulicParser.Parse(
            "module Test.BackDoor\n"
            + "pure Rule(at: Instant): Integer\n"
            + "  verify \"a civil day in Stockholm\" {\n"
            + "    (Instant(\"2026-06-11T23:30:00Z\")) == 12\n"
            + "  }\n"
            + "{\n"
            + "  return at.in(Zone.Of(\"Europe/Stockholm\")).Date.Day;\n"
            + "}");

        Assert.Empty(Errors(module));

        var assembly = Build(module);
        var rule = assembly.GetType("Test.BackDoor.BackDoorFunctions")!
            .GetMethod("Rule", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(
            12L,
            rule.Invoke(null, [DateTimeOffset.Parse(
                "2026-06-11T23:30:00Z", System.Globalization.CultureInfo.InvariantCulture)]));
    }

    private static Assembly Build(Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "BackDoor_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(
            result.Success,
            string.Join(
                "\n",
                result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => d.GetMessage())));
        return Assembly.Load(stream.ToArray());
    }

    private static List<Compiler.Diagnostics.Diagnostic> Errors(Ast.ModuleDecl module) =>
        SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();

    private static bool Compiles(Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Refusal_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        return compilation.Emit(stream).Success;
    }
}
