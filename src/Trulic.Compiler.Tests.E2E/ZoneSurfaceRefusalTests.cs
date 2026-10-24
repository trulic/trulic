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
/// Each case asserts the refusal AND that the program never reaches Roslyn. A
/// refusal that stopped firing then shows up as a compile failure rather than
/// as silence.
/// </para>
/// </summary>
public class ZoneSurfaceRefusalTests
{
    [Theory]
    // The projection takes exactly one zone.
    [InlineData("at.in()", DiagnosticCodes.TemporalMemberArity)]
    [InlineData("at.in(zone, zone)", DiagnosticCodes.TemporalMemberArity)]
    // A zoneless receiver carries no zone to project.
    [InlineData("at.in(zone).Date.in(zone)", DiagnosticCodes.TemporalMemberReceiver)]
    // `Zone` offers three constructors, and nothing else.
    [InlineData("Zone.Foo(1)", DiagnosticCodes.InvalidBuiltInConstructor)]
    // `Named` is the runtime entry point emitted code calls. It is not part of
    // the language, and it EXISTS on the host type. Without a refusal this one
    // compiles and quietly widens the surface.
    [InlineData("Zone.Named(\"UTC\")", DiagnosticCodes.InvalidBuiltInConstructor)]
    [InlineData("Zone.Utc()", DiagnosticCodes.InvalidBuiltInConstructor)]
    [InlineData("Zone.FixedOffset(1)", DiagnosticCodes.InvalidBuiltInConstructor)]
    [InlineData("Zone.Of(\"Europe/Nowhere\")", DiagnosticCodes.InvalidBuiltInConstructor)]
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
    /// <c>.text</c> renders a zone, and §3.12 gives it to every value. It is
    /// the one member name a <c>Zone.</c> path accepts, and the reference
    /// table states it. The last row writes a <c>Zone</c>-typed VALUE
    /// receiver, which that gate never sees.
    /// <para>
    /// EXECUTED rather than compiled. A refusal that stopped firing shows as a
    /// compile failure. A rendering that changed does not. So this asserts the
    /// text each spelling produces.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Zone.Utc.text", "UTC")]
    [InlineData("Zone.Of(\"Europe/Stockholm\").text", "Europe/Stockholm")]
    [InlineData("Zone.FixedOffset(5, 30).text", "+05:30")]
    [InlineData("zone.text", "UTC")]
    public void TheRenderingOfAZone_IsLegalAndExecutes(string expression, string expected)
    {
        var module = TrulicParser.Parse(
            "module Test.Rendered\n"
            + "pure Rule(zone: Zone): String\n"
            + $"  verify \"a zone renders\" {{\n"
            + $"    (Zone.Utc) == \"{expected}\"\n"
            + "  }\n"
            + "{\n"
            + $"  return {expression};\n"
            + "}");

        Assert.Empty(Errors(module));

        var rule = Build(module).GetType("Test.Rendered.RenderedFunctions")!
            .GetMethod("Rule", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(expected, rule.Invoke(null, [Zone.Utc]));
    }

    /// <summary>
    /// The tail rule reaches the <c>Zone.&lt;value&gt;</c> PATH spelling alone.
    /// A constructor CALL keeps its receiver, so the rendering's own members
    /// lower over the rendered text.
    /// <para>
    /// EXECUTED. A refusal that started firing here would cost a legal program
    /// a non-overridable error. A rendering that changed shows in no compile
    /// failure.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Zone.Of(\"UTC\").text.length", 3L)]
    [InlineData("Zone.FixedOffset(5, 30).text.length", 6L)]
    public void TheTailPastTheRendering_IsLegalOnTheCallSpelling(string expression, long expected)
    {
        var module = TrulicParser.Parse(
            "module Test.Tail\n"
            + "pure Rule(): Integer\n"
            + $"  verify \"the rendered zone has {expected} characters\" {{\n"
            + $"    () == {expected}\n"
            + "  }\n"
            + "{\n"
            + $"  return {expression};\n"
            + "}");

        Assert.Empty(Errors(module));

        var rule = Build(module).GetType("Test.Tail.TailFunctions")!
            .GetMethod("Rule", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(expected, rule.Invoke(null, []));
    }

    /// <summary>
    /// The same tail on the PATH spelling lowers and runs, as the call
    /// spelling does (#809). The emitter lowers every segment of a qualified
    /// name, so <c>.text</c> is the rendering and <c>.length</c> counts it.
    /// </summary>
    [Fact]
    public void TheTailPastTheRendering_LowersOnThePathSpelling()
    {
        var module = TrulicParser.Parse(
            "module Test.Tail\n"
            + "pure Rule(): Integer\n"
            + "  verify \"the rendered zone has 3 characters\" {\n"
            + "    () == 3\n"
            + "  }\n"
            + "{\n"
            + "  return Zone.Utc.text.length;\n"
            + "}");

        Assert.Empty(Errors(module));

        var rule = Build(module).GetType("Test.Tail.TailFunctions")!
            .GetMethod("Rule", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(3L, rule.Invoke(null, []));
    }

    /// <summary>
    /// The WHOLE intrinsic vocabulary, crossed against both zone spellings and
    /// carried to Roslyn.
    /// <para>
    /// The exemption reads
    /// <see cref="IntrinsicMemberCalls.UniversalProjectionNames"/>, which
    /// answers "does this name lower without reading the receiver's type".
    /// The wider intrinsic set answers a DIFFERENT question. It says yes for
    /// more names, and
    /// <see cref="TheUniversalProjections_AreFewerThanTheIntrinsics"/> holds
    /// that gap open. <c>Zone.Utc.length</c> then emits
    /// <c>TrulicString.Length</c> over a zone, and <c>Zone.Utc.in</c> emits a
    /// C# keyword. Both pass analysis, which is the #791 shape this tier exists
    /// to close.
    /// </para>
    /// <para>
    /// EMIT and Roslyn are the oracle, so the axis cannot be satisfied by
    /// agreeing with the set it is testing. A universal name must reach clean
    /// C#. Every other name must be refused. The emitted C# for a refused name
    /// must NOT compile, which is what makes the refusal load-bearing.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryIntrinsicOnAZone))]
    public void EveryIntrinsicOnAZone_IsSilentOrRefused(string expression, bool universal)
    {
        var module = TrulicParser.Parse(
            "module Test.Vocabulary\n"
            + "pure Rule(): String\n"
            + "{\n"
            + $"  return TrulicText.Of({expression});\n"
            + "}");

        var refusals = Errors(module)
            .Where(d => d.Code == DiagnosticCodes.InvalidBuiltInConstructor)
            .ToList();

        if (universal)
        {
            Assert.Empty(refusals);
            Assert.True(
                Compiles(module),
                $"'{expression}' is silent, so its emitted C# must reach the host clean");
            return;
        }

        Assert.NotEmpty(refusals);
        Assert.False(
            Compiles(module),
            $"'{expression}' compiles, so the refusal on it is not load-bearing");
    }

    /// <summary>
    /// Every intrinsic name against both zone spellings, with the verdict the
    /// universal set claims. A new intrinsic crosses this with no edit here.
    /// </summary>
    public static TheoryData<string, bool> EveryIntrinsicOnAZone()
    {
        var universal = IntrinsicMemberCalls.UniversalProjectionNames;
        var data = new TheoryData<string, bool>();
        foreach (var name in IntrinsicMemberCalls.All)
        {
            data.Add($"Zone.Utc.{name}", universal.Contains(name));
            data.Add($"Zone.Of(\"UTC\").{name}", universal.Contains(name));
        }
        return data;
    }

    /// <summary>
    /// The universal set is a strict subset of the intrinsic vocabulary. Equal
    /// sets would make the sweep above pass on the defect it records.
    /// </summary>
    [Fact]
    public void TheUniversalProjections_AreFewerThanTheIntrinsics()
    {
        Assert.NotEmpty(IntrinsicMemberCalls.UniversalProjectionNames);
        Assert.Empty(IntrinsicMemberCalls.UniversalProjectionNames.Except(IntrinsicMemberCalls.All));
        Assert.NotEmpty(IntrinsicMemberCalls.All.Except(IntrinsicMemberCalls.UniversalProjectionNames));
    }

    /// <summary>
    /// A FUNCTION named <c>Zone</c> does not own the name. It declares no type,
    /// so nothing in the emitted C# answers to <c>Zone</c>. The emitter maps
    /// this module's <c>Zone</c> path to the runtime type.
    /// <para>
    /// The claim is asserted against the EMITTED TEXT as well as the refusal.
    /// Analyzer silence alone certifies nothing here: without the refusal this
    /// spelling emits <c>Trulic.Runtime.Zone.Utc.Id</c>, builds, and answers.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Zone.Utc.Id")]
    [InlineData("Zone.Named(\"Not/AZone\")")]
    public void AFunctionNamedZone_DoesNotOwnTheName(string expression)
    {
        var module = TrulicParser.Parse(
            "module Test.FnZone\n"
            + "pure Zone(label: String): String { return label; }\n"
            + "pure Rule(): String\n"
            + "{\n"
            + $"  return TrulicText.Of({expression});\n"
            + "}");

        var refusal = Assert.Single(
            Errors(module), d => d.Code == DiagnosticCodes.InvalidBuiltInConstructor);
        Assert.True(refusal.Location.Line > 0, "the line is not populated");

        // The refusal is the only gate. The emitter binds the head to the
        // runtime type, so the program builds and runs without it.
        Assert.Contains(
            "Trulic.Runtime.Zone",
            string.Join("\n", CSharpEmitter.Emit(module).Select(e => e.SourceText)),
            StringComparison.Ordinal);
        Assert.True(Compiles(module), "the emitter no longer binds the built-in, so this "
            + "test measures something else");
    }

    /// <summary>
    /// A VALUE named <c>Zone</c> owns the emitted head. The analyzer still
    /// refuses the built-in-looking member in the vocabulary of the collision.
    /// Without that refusal, an actual member compiles on the value while
    /// <c>Zone.Named</c> fails at Roslyn rather than reaching the runtime type.
    /// </summary>
    [Theory]
    [InlineData("Zone.Label", true)]
    [InlineData("Zone.Named(\"Not/AZone\").Id", false)]
    public void AValueNamedZone_IsRefusedAsACollision(string expression, bool wouldBuild)
    {
        var module = TrulicParser.Parse(
            "module Test.BoundZone\n"
            + "shape Holder {\n"
            + "  Label: String\n"
            + "}\n"
            + "pure Rule(Zone: Holder): String\n"
            + "{\n"
            + $"  return TrulicText.Of({expression});\n"
            + "}");

        var refusal = Assert.Single(
            Errors(module), d => d.Code == DiagnosticCodes.InvalidBuiltInConstructor);
        Assert.Contains("built-in type name", refusal.Message, StringComparison.Ordinal);

        // Both halves are stated because one is a real value member and the
        // other is an invalid member on that value.
        Assert.Equal(wouldBuild, Compiles(module));
    }

    /// <summary>
    /// A binder in a SIBLING match arm does not shadow this arm, so the
    /// constructor here is legal. Executed, because a refusal that fires again
    /// shows as an analysis error and a rendering that changed does not.
    /// <para>
    /// "Is the name bound anywhere under this root" is wider than the verdict
    /// can carry. That question refuses this program, and its message names a
    /// binding in another arm.
    /// </para>
    /// <para>
    /// A binder starts lowercase (#1241, D16): <c>Ready(Zone)</c> is now a
    /// case the payload does not declare, so the sibling binder is the type's
    /// spelling less its case.
    /// </para>
    /// </summary>
    [Fact]
    public void ABinderInASiblingArm_DoesNotRefuseTheConstructor()
    {
        var module = TrulicParser.Parse(
            """
            module Test.SiblingArm

            union Status {
              Ready(Label: String)
              Idle
            }

            pure Pick(s: Status, at: Instant): Integer
              verify "the idle arm reads a zone" {
                (Status.Idle, Instant("2026-06-11T23:30:00Z")) == 1
              }
            {
              return match s {
                Ready(zone) => 0
                Idle => at.in(Zone.Of("Europe/Stockholm")).Time.Hour
              };
            }
            """);

        Assert.Empty(Errors(module));

        var assembly = Build(module);
        var pick = assembly.GetType("Test.SiblingArm.SiblingArmFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;
        var idle = assembly.GetType("Test.SiblingArm.Status")!
            .GetMember("Idle", BindingFlags.Public | BindingFlags.Static)[0];
        var value = idle is FieldInfo field
            ? field.GetValue(null)
            : ((PropertyInfo)idle).GetValue(null);

        Assert.Equal(
            1L,
            pick.Invoke(null, [value, DateTimeOffset.Parse(
                "2026-06-11T23:30:00Z", System.Globalization.CultureInfo.InvariantCulture)]));
    }

    /// <summary>
    /// The same binding used as a BARE name is untouched, and it executes. So
    /// the refusal above keys on the path rather than on the name. A value
    /// name starts lowercase (D16), so the value is <c>zone</c>.
    /// </summary>
    [Fact]
    public void ABareValueNamedZone_IsUntouchedAndExecutes()
    {
        var module = TrulicParser.Parse(
            "module Test.BareZone\n"
            + "pure Rule(zone: String): String\n"
            + "  verify \"the value is read\" {\n"
            + "    (\"kept\") == \"kept\"\n"
            + "  }\n"
            + "{\n"
            + "  return zone;\n"
            + "}");

        Assert.Empty(Errors(module));

        var rule = Build(module).GetType("Test.BareZone.BareZoneFunctions")!
            .GetMethod("Rule", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal("kept", rule.Invoke(null, ["kept"]));
    }

    /// <summary>
    /// A module that DECLARES its own <c>Zone</c> owns the name, in EVERY
    /// declaration form and in every tier.
    /// <para>
    /// This tier gave <c>Zone</c> a scalar-ABI row, and it had none before. So
    /// a declared <c>Zone</c> had its type position mapped to the runtime type.
    /// The rest of the pipeline read the declaration. Each case analysed clean
    /// and failed at Roslyn. That is a NEW instance of #653, added by the tier
    /// whose theme is closing such holes.
    /// </para>
    /// <para>
    /// BUILDING the module is what makes the claim mean something. An assertion
    /// that no TRULIC2110 was reported passes through all of it.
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
    public void ADeclaredZone_IsReserved(string declaration)
    {
        var module = TrulicParser.Parse("module Test.OwnZone\n\n" + declaration);

        var error = Assert.Single(Errors(module), d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("Zone", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// One declaration of every kind the parser accepts. The axis below is READ
    /// from the switch that decides which kinds bind a type name.
    /// </summary>
    private const string EveryDeclarationKind = """
        module Test.Kinds

        shape AShape {
          Label: String
        }

        entity AnEntity {
          Id: Uuid
          Label: String
        }

        union AUnion {
          One
          Two
        }

        error AnError {
          Bad
        }

        trait ATrait {
          Label: String
        }

        type AnAlias: String

        tag ATag
        """;

    private static readonly string[] DeclarationsOfTheName =
    [
        "shape Zone {\n  Label: String\n}",
        "entity Zone {\n  Id: Uuid\n  Label: String\n}",
        "union Zone {\n  Utc\n  Local\n}",
        "error Zone {\n  Bad\n}",
        "trait Zone {\n  Label: String\n}",
        "type Zone: String",
        "tag Zone",
    ];

    public static TheoryData<string> EveryDeclarationOfTheName()
    {
        var data = new TheoryData<string>();
        foreach (var declaration in DeclarationsOfTheName) data.Add(declaration);
        return data;
    }

    /// <summary>
    /// The axis above covers every kind
    /// <c>VariantDomains.DeclaredTypeName</c> recognises. A kind with no row
    /// here reaches the run-time entry point unwatched.
    /// </summary>
    [Fact]
    public void TheDeclarationAxis_ReadsTheSwitchThatBindsATypeName()
    {
        var recognized = TrulicParser.Parse(EveryDeclarationKind).Declarations
            .Where(d => VariantDomains.DeclaredTypeName(d) is not null)
            .Select(d => d.GetType().Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // A derivation that returned nothing would make the sweep vacuous.
        Assert.NotEmpty(recognized);

        var covered = DeclarationsOfTheName
            .SelectMany(d => TrulicParser.Parse("module Test.Axis\n" + d).Declarations)
            .Select(d => d.GetType().Name);

        Assert.Empty(recognized.Except(covered, StringComparer.Ordinal));
    }

    /// <summary>
    /// No declaration of the name lets <c>Zone.Named</c> pass analysis AND
    /// Roslyn. That pair is the run-time tier. The member exists on the runtime
    /// type, so nothing else stands between the module and a throw.
    /// <para>
    /// <c>trait Zone</c> and <c>tag Zone</c> land in C# as <c>IZone</c> and
    /// <c>ZoneAttribute</c>. The emitted <c>Zone</c> still reads the runtime
    /// type there, so the declared name must not silence the analyzer.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryDeclarationOfTheName))]
    public void EveryDeclarationOfZone_IsReserved(string declaration)
    {
        var module = TrulicParser.Parse(
            "module Test.OwnZone\n"
            + declaration + "\n"
            + "pure Rule(at: Instant): Integer\n"
            + "  verify \"a back door\" {\n"
            + "    (Instant(\"2026-01-01T00:00:00Z\")) == 0\n"
            + "  }\n"
            + "{\n"
            + "  return at.in(Zone.Named(\"Not/AZone\")).Time.Hour;\n"
            + "}");

        var error = Assert.Single(Errors(module), d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("Zone", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A module that declares its OWN `DayOfWeek` owns the name, in both
    /// halves. Exhaustiveness answers from the declared union, so emission must
    /// too — a name test alone redirected the variants to the runtime type and
    /// the two disagreed about one program (#653 one name over).
    /// </summary>
    [Fact]
    public void ADeclaredDayOfWeek_IsReserved()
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

        var error = Assert.Single(Errors(module), d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("DayOfWeek", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The declaration kinds that bind the Trulic name and land in C# under a
    /// DIFFERENT one. Derived: the axis above, minus every kind
    /// <c>VariantDomains.TakesTheCSharpName</c> admits. A new declaration kind
    /// joins this cross without an edit here.
    /// </summary>
    public static TheoryData<string> EveryDeclarationTakingAnotherCSharpName()
    {
        var data = new TheoryData<string>();
        foreach (var declaration in DeclarationsOfTheName)
        {
            var ofTheWeekday = declaration.Replace("Zone", "DayOfWeek", StringComparison.Ordinal);
            var declared = TrulicParser.Parse("module Test.Axis\n" + ofTheWeekday)
                .Declarations.Single();

            if (VariantDomains.DeclaredTypeName(declared) is not null
                && !VariantDomains.TakesTheCSharpName(declared))
            {
                data.Add(ofTheWeekday);
            }
        }

        return data;
    }

    /// <summary>
    /// A declaration of one of these kinds rebinds the TRULIC name and takes
    /// none of the C# one. The temporal member owner must still recognize
    /// <c>d.DayOfWeek</c>, and the emitters must keep the variant owner on the
    /// runtime type.
    /// <para>
    /// <c>DayOfWeek</c> is the one name in the pair that shows it.
    /// <c>Zone</c> resolves through <c>using Trulic.Runtime;</c> and
    /// <c>System</c> carries no type of that name.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryDeclarationTakingAnotherCSharpName))]
    public void ADeclarationTakingAnotherCSharpName_IsStillReserved(
        string declaration)
    {
        var module = TrulicParser.Parse(
            "module Test.OtherName\n"
            + declaration + "\n"
            + "pure IsSunday(d: Date): Boolean\n"
            + "  verify \"a Sunday\" {\n"
            + "    (Date(\"2026-02-01\")) == true\n"
            + "  }\n"
            + "{\n"
            + "  return d.DayOfWeek == DayOfWeek.Sunday;\n"
            + "}");

        var error = Assert.Single(Errors(module), d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("DayOfWeek", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same question at the OTHER emitter. A verify row lowers through
    /// <c>ManifestEmitter</c>, which registers the name set of its own. So the
    /// row above cannot fail for it.
    /// <para>
    /// <c>tag</c> only. A <c>trait</c>-typed row input emits the interface name
    /// against a runtime argument. Roslyn refuses that pair with CS1503 at the
    /// base release too. It is #698, an argument position no conformance check
    /// reads, and <c>probes/698-trait-argument-conformance</c> pins it.
    /// <c>==</c> on a trait operand is TRULIC2079, which is the language's rule
    /// rather than a defect.
    /// </para>
    /// </summary>
    [Fact]
    public void AVerifyRowCannotBypassTheReservedName()
    {
        var module = TrulicParser.Parse(
            """
            module Test.OtherName

            tag DayOfWeek

            pure Label(w: DayOfWeek): String
              verify "a Sunday label" {
                (DayOfWeek.Sunday) == "sun"
              }
            {
              return match w {
                Sunday => "sun"
                _ => "other"
              };
            }
            """);

        var error = Assert.Single(Errors(module), d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("DayOfWeek", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Emits the WHOLE project — domain types and the verification
    /// manifest — and asserts Roslyn takes it.</summary>
    private static void AssertProjectCompiles(Ast.ModuleDecl module, string why)
    {
        var emitted = CodeGenPipeline.EmitProject([module], ["Probe.trulic"], config: null);
        var compilation = CSharpCompilation.Create(
            "OtherName_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Assert.True(
            compilation.GetDiagnostics()
                .All(d => d.Severity != Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
            why + "\n" + string.Join(
                "\n",
                compilation.GetDiagnostics()
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => d.ToString())));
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
    /// A test that stopped at analysis or at Roslyn would certify
    /// nothing here. This one compiles, emits, builds and EXECUTES: it first
    /// proves the throw is real by calling the runtime entry point directly,
    /// then proves the refusal makes it unreachable from Trulic.
    /// </para>
    /// <para>
    /// The claim is over the DECLARATION CONTEXT as well as the member. A
    /// function of the name silences the gate while the emitter still binds the
    /// runtime type. An <c>extern</c> is covered by
    /// <c>BuiltInConstructorSurfaceTests.TheTwoHalves_AgreeOnWhoOwnsTheName</c>
    /// instead. Its emitted C# needs a bound implementation, so step 3 below
    /// cannot separate the refusal from that.
    /// </para>
    /// </summary>
    [Theory]
    // No declaration of the name at all.
    [InlineData("")]
    // A function of the name, which the emitter does not rebind.
    [InlineData("pure Zone(t: String): String { return t; }")]
    public void TheRuntimeEntryPoint_IsUnreachableFromTrulic(string declaration)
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
            + declaration + "\n"
            + "pure Rule(at: Instant): Integer\n"
            + "{\n"
            + "  return at.in(Zone.Named(\"Not/AZone\")).Date.Day;\n"
            + "}");

        var refusal = Assert.Single(
            Errors(module), d => d.Code == DiagnosticCodes.InvalidBuiltInConstructor);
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
    /// The same entry point behind a VALUE of the name. It is refused as a
    /// collision, so the message differs. The emitted head remains the bound
    /// value, and the host also rejects its nonexistent <c>Named</c> member.
    /// </summary>
    [Fact]
    public void TheRuntimeEntryPoint_IsUnreachableBehindABinding()
    {
        var module = TrulicParser.Parse(
            "module Test.BackDoor\n"
            + "pure Rule(at: Instant, Zone: String): Integer\n"
            + "{\n"
            + "  return at.in(Zone.Named(\"Not/AZone\")).Date.Day;\n"
            + "}");

        var refusal = Assert.Single(
            Errors(module), d => d.Code == DiagnosticCodes.InvalidBuiltInConstructor);
        Assert.Contains("built-in type name", refusal.Message, StringComparison.Ordinal);

        Assert.False(
            Compiles(module),
            "the emitted C# reinterpreted the bound value as the runtime type");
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
        // The emitter refuses to write an intrinsic as a host member (#1036
        // U2). A program it will not lower does not compile either.
        List<(string HintName, string SourceText)> emitted;
        try
        {
            emitted = CSharpEmitter.Emit(module).ToList();
        }
        catch (UnlowerableMemberException)
        {
            return false;
        }
        var compilation = CSharpCompilation.Create(
            "Refusal_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        return compilation.Emit(stream).Success;
    }
}
